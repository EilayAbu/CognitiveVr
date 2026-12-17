using Oculus.Interaction;
using UnityEngine;
using UnityEngine.Events;

namespace CognitiveVR.Tasks
{
    /// <summary>
    /// Place on the stool placement trigger (the same <c>zone</c> object as
    /// MaxStepTrigger / StoolStandZone). When the chair is released (Meta ISDK
    /// Unselect) while inside this trigger, it is snapped to
    /// <see cref="_snapAnchor"/> and frozen (kinematic, zero velocity) so it
    /// sits upright. Grabbing it again unfreezes it so the player can move it.
    ///
    /// Detects the chair via <see cref="ChairGrabState"/> / <see cref="Grabbable"/>
    /// on the collider or its parents — no tag required.
    /// </summary>
    [RequireComponent(typeof(Collider))]
    public class ChairSnapZone : MonoBehaviour
    {
        [Tooltip("Pose the chair snaps to when released inside the zone. Defaults to this object's transform when left empty.")]
        [SerializeField] private Transform _snapAnchor;

        [SerializeField] private bool enableDebugLogs;

        [Tooltip("Raised each time the chair is released inside the zone and snapped into place.")]
        [SerializeField] private UnityEvent onSnapped = new UnityEvent();

        [Tooltip("Raise onSnapped only the first time the chair snaps. Snapping and freezing still happen every time.")]
        [SerializeField] private bool raiseOnSnappedOnce;

        /// <summary>Raised each time the chair is released inside the zone and snapped into place.</summary>
        public UnityEvent OnSnapped => onSnapped;

        private GameObject _chair;
        private Grabbable _grabbable;
        private Rigidbody _chairRigidbody;
        private int _overlapCount;

        private bool _cachedRigidbodyState;
        private bool _originalUseGravity;
        private bool _originalIsKinematic;
        private RigidbodyConstraints _originalConstraints;
        private bool _isFrozen;
        private bool _raisedOnSnapped;

        /// <summary>Pose the chair snaps to (this transform when no anchor is set).</summary>
        public Transform SnapAnchor => _snapAnchor != null ? _snapAnchor : transform;

        /// <summary>True while a chair is currently tracked inside this zone.</summary>
        public bool IsTrackingChair => _chair != null;

        /// <summary>True while the chair stands snapped in place (until it is grabbed again).</summary>
        public bool IsChairInPlace => _isFrozen;

        private void Reset()
        {
            Collider col = GetComponent<Collider>();
            if (col != null)
            {
                col.isTrigger = true;
            }
        }

        private void Awake()
        {
            if (_snapAnchor == null)
            {
                _snapAnchor = transform;
            }
        }

        private void OnDisable()
        {
            UnfreezeChair();
            Unsubscribe();
        }

        private void FixedUpdate()
        {
            if (_isFrozen)
            {
                ApplyFreeze();
            }
        }

        private void LateUpdate()
        {
            if (_isFrozen)
            {
                ApplyFreeze();
            }
        }

        private void OnTriggerEnter(Collider other)
        {
            if (!TryResolveChair(other, out Grabbable grabbable, out GameObject chairRoot, out Rigidbody rigidbody))
            {
                return;
            }

            if (_chair == chairRoot)
            {
                _overlapCount++;
                return;
            }

            if (enableDebugLogs)
            {
                Debug.Log($"[ChairSnapZone] Chair entered zone: {chairRoot.name}", chairRoot);
            }

            TrackChair(grabbable, chairRoot, rigidbody);
            _overlapCount = 1;
        }

        private void OnTriggerExit(Collider other)
        {
            if (_chair == null)
            {
                return;
            }

            if (!other.transform.IsChildOf(_chair.transform) && other.transform != _chair.transform)
            {
                return;
            }

            _overlapCount--;
            if (_overlapCount > 0)
            {
                return;
            }

            _overlapCount = 0;

            // Snap/throw can shove the collider out of the trigger for a frame.
            // Stay frozen and keep listening for a grab; only drop tracking if
            // the chair left while it was still free to move.
            if (_isFrozen)
            {
                if (enableDebugLogs)
                {
                    Debug.Log($"[ChairSnapZone] Chair left trigger while snapped; keeping freeze on '{_chair.name}'.", _chair);
                }

                return;
            }

            if (enableDebugLogs)
            {
                Debug.Log($"[ChairSnapZone] Chair exited zone: {_chair.name}", _chair);
            }

            Unsubscribe();
        }

        private static bool TryResolveChair(
            Collider other,
            out Grabbable grabbable,
            out GameObject chairRoot,
            out Rigidbody rigidbody)
        {
            ChairGrabState grabState = other.GetComponentInParent<ChairGrabState>();
            if (grabState == null)
            {
                grabbable = null;
                chairRoot = null;
                rigidbody = null;
                return false;
            }

            grabbable = grabState.GetComponent<Grabbable>();
            rigidbody = grabState.GetComponent<Rigidbody>();
            chairRoot = grabState.gameObject;
            return true;
        }

        private void TrackChair(Grabbable grabbable, GameObject chairRoot, Rigidbody rigidbody)
        {
            Unsubscribe();

            _chair = chairRoot;
            _grabbable = grabbable;
            _chairRigidbody = rigidbody;
            _cachedRigidbodyState = false;
            _isFrozen = false;

            if (_grabbable != null)
            {
                _grabbable.WhenPointerEventRaised += HandlePointerEvent;
            }
            else if (enableDebugLogs)
            {
                Debug.LogWarning($"[ChairSnapZone] Chair '{chairRoot.name}' has no Oculus.Interaction.Grabbable; snap-on-release disabled.", chairRoot);
            }
        }

        private void HandlePointerEvent(PointerEvent pointerEvent)
        {
            switch (pointerEvent.Type)
            {
                case PointerEventType.Unselect:
                    SnapChairIntoPlace();
                    break;

                case PointerEventType.Select:
                    UnfreezeChair();
                    break;
            }
        }

        /// <summary>
        /// Snap the tracked chair to the anchor pose and freeze it in place.
        /// Also usable from a UnityEvent if wired in the Inspector.
        /// </summary>
        public void SnapChairIntoPlace()
        {
            if (_chair == null || _snapAnchor == null)
            {
                return;
            }

            CacheRigidbodyStateIfNeeded();
            ApplyFreeze();
            _isFrozen = true;

            if (enableDebugLogs)
            {
                Debug.Log($"[ChairSnapZone] Snapped chair '{_chair.name}' into place.", _chair);
            }

            if (raiseOnSnappedOnce && _raisedOnSnapped)
            {
                return;
            }

            _raisedOnSnapped = true;
            onSnapped?.Invoke();
        }

        private void ApplyFreeze()
        {
            if (_chairRigidbody != null)
            {
                _chairRigidbody.linearVelocity = Vector3.zero;
                _chairRigidbody.angularVelocity = Vector3.zero;
                _chairRigidbody.useGravity = false;
                _chairRigidbody.isKinematic = true;
                _chairRigidbody.constraints = RigidbodyConstraints.FreezeAll;
                _chairRigidbody.Sleep();
            }

            if (_chair != null && _snapAnchor != null)
            {
                _chair.transform.SetPositionAndRotation(_snapAnchor.position, _snapAnchor.rotation);
            }
        }

        private void UnfreezeChair()
        {
            if (!_isFrozen || _chairRigidbody == null)
            {
                return;
            }

            if (_cachedRigidbodyState)
            {
                _chairRigidbody.constraints = _originalConstraints;
                _chairRigidbody.isKinematic = _originalIsKinematic;
                _chairRigidbody.useGravity = _originalUseGravity;
                _chairRigidbody.WakeUp();
            }

            _isFrozen = false;

            if (enableDebugLogs)
            {
                Debug.Log($"[ChairSnapZone] Unfroze chair '{_chair?.name}'.", _chair);
            }
        }

        private void CacheRigidbodyStateIfNeeded()
        {
            if (_cachedRigidbodyState || _chairRigidbody == null)
            {
                return;
            }

            _originalUseGravity = _chairRigidbody.useGravity;
            _originalIsKinematic = _chairRigidbody.isKinematic;
            _originalConstraints = _chairRigidbody.constraints;
            _cachedRigidbodyState = true;
        }

        private void Unsubscribe()
        {
            if (_grabbable != null)
            {
                _grabbable.WhenPointerEventRaised -= HandlePointerEvent;
            }

            _grabbable = null;
            _chair = null;
            _chairRigidbody = null;
            _overlapCount = 0;
            _cachedRigidbodyState = false;
            _isFrozen = false;
        }
    }
}
