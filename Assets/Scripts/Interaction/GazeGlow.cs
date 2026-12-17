using System;
using UnityEngine;

namespace CognitiveVR.Interaction
{
    /// <summary>
    /// Self-contained gaze glow:
    /// each instance computes the angle between the main camera forward and
    /// the direction toward this object, and toggles a QuickOutline Outline
    /// component when the player is looking at it.
    /// </summary>
    [DisallowMultipleComponent]
    public class GazeGlow : MonoBehaviour
    {
        [Header("Detection")]
        [Tooltip("Optional override. Leave empty to auto-use Camera.main transform.")]
        [SerializeField] private Transform _headTransformOverride;

        [Tooltip("Looking-at angle to turn the highlight ON (degrees from camera forward).")]
        [Range(0f, 90f)]
        [SerializeField] private float _enterAngleDegrees = 12f;

        [Tooltip("Looking-away angle to turn the highlight OFF (must be >= enter to avoid flicker).")]
        [Range(0f, 90f)]
        [SerializeField] private float _exitAngleDegrees = 18f;

        [SerializeField] private bool _useDistanceLimit = true;
        [Tooltip("Maximum distance from camera at which the highlight can engage.")]
        [SerializeField] private float _maxDistance = 5f;

        [Tooltip("Optional: point used for the gaze test. Leave empty to use this transform.")]
        [SerializeField] private Transform _gazePoint;

        [Header("Highlight")]
        [Tooltip("QuickOutline component to toggle. Drag the Outline you added to this object here. If empty, GetComponent<Outline>() is used.")]
        [SerializeField] private Outline _outline;

        [Header("Debug")]
        [SerializeField] private bool _verboseLogs;

        private Transform _cachedHead;
        private bool _isHighlighted;
        private bool _aimAtVisibleCentre;
        private Vector3 _localCentre;

        public bool IsHighlighted => _isHighlighted;

        /// <summary>While true the highlight stays on wherever the player looks.</summary>
        public bool ForceOn { get; set; }

        /// <summary>
        /// The highlight just turned on. Args: angle (degrees) between the head's
        /// forward and the aim point, and the distance (m) to it.
        /// </summary>
        public event Action<float, float> HighlightTurnedOn;

        private void Awake()
        {
            if (_outline == null)
                _outline = GetComponent<Outline>();

            if (_outline != null)
            {
                _outline.enabled = false;
            }
            else if (_verboseLogs)
            {
                Debug.LogWarning(
                    $"[{nameof(GazeGlow)}] No Outline assigned on {name}. Highlight will be inert until one is provided.",
                    this);
            }

            ResolveHead();
        }

        /// <summary>
        /// Aims the gaze test at the middle of the visible meshes instead of the
        /// pivot, which for the ladder is on the floor. Ignored when a Gaze Point
        /// is assigned; keeps the pivot when nothing is visible.
        /// </summary>
        public void AimAtVisibleCentre()
        {
            bool found = false;
            Bounds bounds = default;
            foreach (Renderer part in GetComponentsInChildren<Renderer>())
            {
                if (!part.enabled) continue;
                if (found) bounds.Encapsulate(part.bounds);
                else bounds = part.bounds;
                found = true;
            }

            _aimAtVisibleCentre = found;
            if (found) _localCentre = transform.InverseTransformPoint(bounds.center);
        }

        private Vector3 AimPoint
        {
            get
            {
                if (_gazePoint != null) return _gazePoint.position;
                return _aimAtVisibleCentre ? transform.TransformPoint(_localCentre) : transform.position;
            }
        }

        private void OnDisable()
        {
            if (_isHighlighted)
            {
                _isHighlighted = false;
                ApplyHighlightState();
            }
        }

        private void OnValidate()
        {
            if (_exitAngleDegrees < _enterAngleDegrees)
                _exitAngleDegrees = _enterAngleDegrees;

            if (_maxDistance < 0.05f)
                _maxDistance = 0.05f;
        }

        private void LateUpdate()
        {
            Transform head = ResolveHead();
            if (head == null)
                return;

            Vector3 camPos = head.position;
            Vector3 camFwd = head.forward;
            Vector3 toObject = AimPoint - camPos;

            float sqr = toObject.sqrMagnitude;

            if (ForceOn)
            {
                SetState(true, Vector3.Angle(camFwd, toObject), Mathf.Sqrt(sqr));
                return;
            }

            if (sqr < 1e-6f)
            {
                SetState(false);
                return;
            }

            if (_useDistanceLimit && sqr > _maxDistance * _maxDistance)
            {
                SetState(false);
                return;
            }

            float angle = Vector3.Angle(camFwd, toObject);

            if (!_isHighlighted)
            {
                if (angle <= _enterAngleDegrees)
                    SetState(true, angle, Mathf.Sqrt(sqr));
            }
            else
            {
                if (angle > _exitAngleDegrees)
                    SetState(false);
            }
        }

        private void SetState(bool highlighted, float angle = 0f, float distance = 0f)
        {
            if (_isHighlighted == highlighted)
                return;

            _isHighlighted = highlighted;
            ApplyHighlightState();

            if (_verboseLogs)
            {
                Debug.Log($"[{nameof(GazeGlow)}] {name} -> {(highlighted ? "ON" : "OFF")}", this);
            }

            if (highlighted) HighlightTurnedOn?.Invoke(angle, distance);
        }

        private void ApplyHighlightState()
        {
            if (_outline != null)
                _outline.enabled = _isHighlighted;
        }

        private Transform ResolveHead()
        {
            if (_headTransformOverride != null)
            {
                _cachedHead = _headTransformOverride;
                return _cachedHead;
            }

            if (_cachedHead != null)
                return _cachedHead;

            Camera mainCamera = Camera.main;
            if (mainCamera != null)
            {
                _cachedHead = mainCamera.transform;
            }

            return _cachedHead;
        }
    }
}
