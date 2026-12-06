using System;
using System.Collections;
using CognitiveVR.Tasks;
using Oculus.Interaction;
using UnityEngine;

namespace CognitiveVR.Interaction
{
    /// <summary>
    /// Attention-grabbing hint on the chair (ladder): a short wiggle in place,
    /// then the chair inches toward its snap zone.
    ///
    /// Wiggle: a decaying side-to-side tilt with tiny hops, after which the
    /// object is back at its starting pose.
    ///
    /// Inch (Inch To Snap Zone): the chair then slides along the floor toward
    /// the <see cref="ChairSnapZone"/> anchor, in <see cref="_inchSteps"/> small
    /// steps with a pause between them, covering <see cref="_inchFraction"/> of
    /// the horizontal distance (0.5 = half way). Height and rotation are kept.
    /// Each step is swept against the scene first: the chair stops in front of
    /// anything in its way (walls, furniture), but ignores the floor and triggers.
    ///
    /// Place on the chair root (next to <see cref="ChairGrabState"/>,
    /// <see cref="Grabbable"/> and the Rigidbody). Driven by
    /// <see cref="DelayedGazeGlow"/>, or call <see cref="Nudge"/> directly.
    ///
    /// The Rigidbody is made kinematic while moving and its original flags are
    /// restored afterwards. Never starts while the object is held; if it gets
    /// grabbed mid-way, it stops and leaves the pose to the hand.
    /// </summary>
    [DisallowMultipleComponent]
    public class ChairNudge : MonoBehaviour
    {
        /// <summary>
        /// The inch after a wiggle ended. Args: metres moved, metres left to the
        /// snap anchor (horizontal), and why it ended early: "" (finished),
        /// "held", "blocked", "cancelled" or "no_target".
        /// </summary>
        public event Action<float, float, string> InchFinished;

        [Header("References (auto-filled from this GameObject when empty)")]
        [SerializeField] private Transform _target;
        [SerializeField] private Rigidbody _rigidbody;
        [SerializeField] private ChairGrabState _grabState;
        [SerializeField] private Grabbable _grabbable;

        [Header("Wiggle")]
        [SerializeField] private float _durationSeconds = 0.6f;

        [Tooltip("Peak side-to-side tilt, in degrees.")]
        [SerializeField] private float _tiltDegrees = 5f;

        [Tooltip("Peak hop height, in meters.")]
        [SerializeField] private float _hopHeight = 0.02f;

        [Tooltip("Number of left-right swings per wiggle.")]
        [SerializeField] private int _swings = 3;

        [Header("Inch toward the snap zone (after the wiggle)")]
        [SerializeField] private bool _inchToSnapZone = true;

        [Tooltip("Where to inch to. Empty = the ChairSnapZone's snap anchor in the scene.")]
        [SerializeField] private Transform _inchTarget;

        [Tooltip("Part of the horizontal distance to the target covered per nudge. 0.5 = half way.")]
        [SerializeField, Range(0f, 1f)] private float _inchFraction = 0.5f;

        [Tooltip("Number of small moves the distance is split into.")]
        [SerializeField, Min(1)] private int _inchSteps = 8;

        [Tooltip("Seconds each small move takes.")]
        [SerializeField, Min(0.05f)] private float _inchStepSeconds = 0.4f;

        [Tooltip("Seconds of stillness between small moves.")]
        [SerializeField, Min(0f)] private float _inchPauseSeconds = 0.3f;

        [Tooltip("Gap (m) kept in front of an obstacle when a step is cut short.")]
        [SerializeField, Min(0f)] private float _obstacleSkin = 0.02f;

        [Header("Optional")]
        [SerializeField] private AudioSource _sound;

        [Header("Debug")]
        [SerializeField] private bool _verboseLogs;

        private Coroutine _routine;
        private Vector3 _startPosition;
        private Quaternion _startRotation;
        private bool _wiggling;
        private bool _originalIsKinematic;
        private bool _rigidbodyOverridden;

        // Current inch (valid while inching).
        private bool _inching;
        private Vector3 _inchStartPosition;

        public bool IsNudging => _routine != null;

        /// <summary>Metres the next nudge would inch, or 0 (no target / inching off).</summary>
        public float PlannedInchMeters => _inchToSnapZone ? DistanceToTarget * _inchFraction : 0f;

        /// <summary>Horizontal distance (m) from the chair to the inch target, or 0 without a target.</summary>
        public float DistanceToTarget
        {
            get
            {
                Transform target = ResolveInchTarget();
                if (target == null || _target == null) return 0f;
                Vector3 d = target.position - _target.position;
                d.y = 0f;
                return d.magnitude;
            }
        }

        private bool IsHeld =>
            (_grabState != null && _grabState.IsHeld) ||
            (_grabbable != null && _grabbable.SelectingPointsCount > 0);

        private void Awake()
        {
            if (_target == null) _target = transform;
            if (_rigidbody == null) _rigidbody = _target.GetComponent<Rigidbody>();
            if (_grabState == null) _grabState = _target.GetComponentInParent<ChairGrabState>();
            if (_grabbable == null) _grabbable = _target.GetComponentInChildren<Grabbable>();
        }

        private void OnValidate()
        {
            if (_durationSeconds < 0.05f) _durationSeconds = 0.05f;
            if (_swings < 1) _swings = 1;
        }

        private void OnDisable()
        {
            Cancel();
        }

        /// <summary>
        /// Starts one wiggle (followed by the inch). Returns false (and does
        /// nothing) if the object is held, a nudge is already running, or this
        /// component is inactive.
        /// </summary>
        public bool Nudge()
        {
            if (!isActiveAndEnabled || _target == null || IsNudging || IsHeld)
                return false;

            _routine = StartCoroutine(NudgeRoutine());
            return true;
        }

        /// <summary>
        /// Stops a running nudge. Mid-wiggle the start pose is restored (unless
        /// held); mid-inch the chair stays where it got to.
        /// </summary>
        public void Cancel()
        {
            if (_routine == null)
                return;

            StopCoroutine(_routine);
            _routine = null;

            bool held = IsHeld;
            if (_inching) EndInch(held ? "held" : "cancelled");
            Finish(restorePose: _wiggling && !held);
        }

        private IEnumerator NudgeRoutine()
        {
            _startPosition = _target.position;
            _startRotation = _target.rotation;

            if (_rigidbody != null)
            {
                _originalIsKinematic = _rigidbody.isKinematic;
                _rigidbody.isKinematic = true;
                _rigidbodyOverridden = true;
            }

            if (_sound != null) _sound.Play();

            if (_verboseLogs)
            {
                Debug.Log($"[{nameof(ChairNudge)}] Wiggle on '{_target.name}'.", this);
            }

            // ---- Wiggle in place ----
            _wiggling = true;
            float t = 0f;
            while (t < 1f)
            {
                if (IsHeld)
                {
                    _wiggling = false;
                    _routine = null;
                    Finish(restorePose: false);
                    yield break;
                }

                t += Time.deltaTime / _durationSeconds;
                float k = Mathf.Clamp01(t);
                float envelope = 1f - k;
                float phase = k * _swings * Mathf.PI;

                float tilt = Mathf.Sin(phase * 2f) * _tiltDegrees * envelope;
                float hop = Mathf.Abs(Mathf.Sin(phase)) * _hopHeight * envelope;

                _target.SetPositionAndRotation(
                    _startPosition + Vector3.up * hop,
                    _startRotation * Quaternion.AngleAxis(tilt, Vector3.forward));

                yield return null;
            }

            _target.SetPositionAndRotation(_startPosition, _startRotation);
            _wiggling = false;

            // ---- Inch toward the snap zone ----
            if (_inchToSnapZone && _inchFraction > 0f)
            {
                Transform inchTarget = ResolveInchTarget();
                if (inchTarget == null)
                {
                    InchFinished?.Invoke(0f, 0f, "no_target");
                }
                else
                {
                    Vector3 total = inchTarget.position - _startPosition;
                    total.y = 0f;
                    Vector3 move = total * _inchFraction;
                    Vector3 step = move / _inchSteps;

                    _inching = true;
                    _inchStartPosition = _startPosition;

                    if (_verboseLogs)
                    {
                        Debug.Log($"[{nameof(ChairNudge)}] Inching '{_target.name}' {move.magnitude:F2} m toward '{inchTarget.name}' in {_inchSteps} steps.", this);
                    }

                    string stopReason = "";
                    for (int i = 0; i < _inchSteps && stopReason.Length == 0; i++)
                    {
                        if (i > 0 && _inchPauseSeconds > 0f)
                        {
                            float waited = 0f;
                            while (waited < _inchPauseSeconds)
                            {
                                if (IsHeld) { stopReason = "held"; break; }
                                waited += Time.deltaTime;
                                yield return null;
                            }
                            if (stopReason.Length > 0) break;
                        }

                        Vector3 from = _target.position;
                        Vector3 delta = step;
                        if (IsBlocked(step, out float freeDistance))
                        {
                            delta = step.normalized * freeDistance;
                            stopReason = "blocked";
                        }

                        float s = 0f;
                        while (s < 1f && delta.sqrMagnitude > 1e-8f)
                        {
                            if (IsHeld) { stopReason = "held"; break; }
                            s += Time.deltaTime / _inchStepSeconds;
                            _target.position = from + delta * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(s));
                            yield return null;
                        }
                    }

                    EndInch(stopReason);
                    if (stopReason == "held")
                    {
                        _routine = null;
                        Finish(restorePose: false);
                        yield break;
                    }
                }
            }

            _routine = null;
            Finish(restorePose: false);
        }

        private void EndInch(string reason)
        {
            if (!_inching) return;
            _inching = false;

            Vector3 moved = _target != null ? _target.position - _inchStartPosition : Vector3.zero;
            moved.y = 0f;
            float left = DistanceToTarget;

            if (_verboseLogs)
            {
                Debug.Log($"[{nameof(ChairNudge)}] Inch ended: moved {moved.magnitude:F2} m, {left:F2} m left{(reason.Length > 0 ? $" ({reason})" : "")}.", this);
            }

            InchFinished?.Invoke(moved.magnitude, left, reason);
        }

        /// <summary>
        /// Sweeps the chair's colliders along <paramref name="move"/>. Floor-like
        /// hits (surface facing up) and triggers don't count.
        /// </summary>
        private bool IsBlocked(Vector3 move, out float freeDistance)
        {
            freeDistance = move.magnitude;
            if (_rigidbody == null || freeDistance < 1e-5f) return false;

            RaycastHit[] hits = _rigidbody.SweepTestAll(move / freeDistance, freeDistance + _obstacleSkin, QueryTriggerInteraction.Ignore);
            bool blocked = false;
            foreach (RaycastHit hit in hits)
            {
                if (hit.normal.y > 0.5f) continue;                          // floor / top of something we stand on
                if (hit.collider.attachedRigidbody == _rigidbody) continue;  // own colliders
                float free = Mathf.Max(0f, hit.distance - _obstacleSkin);
                if (free < freeDistance)
                {
                    freeDistance = free;
                    blocked = true;
                }
            }
            return blocked;
        }

        private Transform ResolveInchTarget()
        {
            if (_inchTarget != null) return _inchTarget;

#if UNITY_2023_1_OR_NEWER
            ChairSnapZone zone = FindFirstObjectByType<ChairSnapZone>();
#else
            ChairSnapZone zone = FindObjectOfType<ChairSnapZone>();
#endif
            if (zone != null) _inchTarget = zone.SnapAnchor;
            return _inchTarget;
        }

        private void Finish(bool restorePose)
        {
            if (restorePose && _target != null)
            {
                _target.SetPositionAndRotation(_startPosition, _startRotation);
            }

            _wiggling = false;

            if (_rigidbodyOverridden && _rigidbody != null)
            {
                // A grab may have taken over the kinematic flag; leave it alone then.
                if (!IsHeld)
                {
                    _rigidbody.isKinematic = _originalIsKinematic;
                    if (!_rigidbody.isKinematic)
                    {
                        _rigidbody.linearVelocity = Vector3.zero;
                        _rigidbody.angularVelocity = Vector3.zero;
                    }
                }
            }

            _rigidbodyOverridden = false;
        }
    }
}
