using System.Collections.Generic;
using Oculus.Interaction;
using UnityEngine;

namespace CognitiveVR.Tasks
{
    /// <summary>
    /// Place on the child trigger collider inside the Toaster.
    /// Forwards toast enter/exit events to the parent ToasterController.
    /// The toast GameObject must be tagged "toast".
    ///
    /// When the toast is released (Meta ISDK Unselect) while inside this zone,
    /// it is snapped to the anchor pose and frozen (all constraints, zero
    /// velocity) so it does not jitter or drift out of place. Grabbing it again
    /// unfreezes it so the player can pull it back out.
    ///
    /// The toast counts as taken out only after it has stayed out for
    /// <see cref="_exitSettleDelay"/>, so a toast shaking at the edge is not
    /// reported as taken out and put back.
    /// </summary>
    [RequireComponent(typeof(Collider))]
    public class ToasterTriggerZone : MonoBehaviour
    {
        [Tooltip("Pose the toast snaps to when released inside the zone. Defaults to this object's transform when left empty.")]
        [SerializeField] private Transform _snapAnchor;
        [Tooltip("Seconds the toast must stay outside before it counts as taken out.")]
        [SerializeField, Min(0f)] private float _exitSettleDelay = 0.2f;
        [SerializeField] private bool enableDebugLogs = true;

        private ToasterController _controller;

        private GameObject _toast;
        private Grabbable _grabbable;
        private Rigidbody _toastRigidbody;

        private RigidbodyConstraints _originalConstraints;
        private bool _isFrozen;

        private readonly HashSet<Collider> _collidersInside = new HashSet<Collider>();
        private bool _reportedInside;   // what the controller was last told
        private float _outsideTimer;

        /// <summary>True while a toast is currently tracked inside this zone.</summary>
        public bool IsTrackingToast => _toast != null && _collidersInside.Count > 0;

        /// <summary>True while this specific toast root is tracked inside the zone.</summary>
        public bool IsTracking(GameObject toast) =>
            IsTrackingToast && toast != null && _toast == toast;

        private void Awake()
        {
            _controller = GetComponentInParent<ToasterController>();
            if (enableDebugLogs && _controller == null)
                Debug.LogWarning($"[ToasterTriggerZone] No ToasterController found in parents for {name}.", this);

            if (_snapAnchor == null)
                _snapAnchor = transform;
        }

        private void OnDisable()
        {
            UnfreezeToast();
            Unsubscribe();
            _collidersInside.Clear();
            _reportedInside = false;
        }

        private void Update()
        {
            if (!_reportedInside || _collidersInside.Count > 0) return;

            _outsideTimer += Time.deltaTime;
            if (_outsideTimer < _exitSettleDelay) return;

            _reportedInside = false;
            UnfreezeToast();
            Unsubscribe();
            _controller?.NotifyToastExited();
        }

        private void OnTriggerEnter(Collider other)
        {
            if (!other.CompareTag("toast"))
                return;

            if (enableDebugLogs)
                Debug.Log($"[ToasterTriggerZone] Toast entered trigger: {other.name}", other);

            _collidersInside.Add(other);
            _outsideTimer = 0f;
            TrackToast(other);

            // Back before the exit was reported: it never counted as out.
            if (_reportedInside) return;

            _reportedInside = true;
            _controller?.NotifyToastEntered(_toast != null ? _toast : other.gameObject);
        }

        private void OnTriggerExit(Collider other)
        {
            if (!other.CompareTag("toast"))
                return;

            if (enableDebugLogs)
                Debug.Log($"[ToasterTriggerZone] Toast exited trigger: {other.name}", other);

            // Reported from Update once the toast has really stayed out.
            _collidersInside.Remove(other);
            _outsideTimer = 0f;
        }

        private void TrackToast(Collider other)
        {
            Grabbable grabbable = other.GetComponentInParent<Grabbable>();
            GameObject toastRoot = grabbable != null ? grabbable.gameObject : other.attachedRigidbody != null
                ? other.attachedRigidbody.gameObject
                : other.gameObject;

            if (_toast == toastRoot && _grabbable == grabbable)
                return;

            UnfreezeToast();
            Unsubscribe();

            _toast = toastRoot;
            _grabbable = grabbable;
            _toastRigidbody = other.GetComponentInParent<Rigidbody>();

            if (_grabbable != null)
            {
                _grabbable.WhenPointerEventRaised += HandlePointerEvent;
            }
            else if (enableDebugLogs)
            {
                Debug.LogWarning($"[ToasterTriggerZone] Toast '{other.name}' has no Oculus.Interaction.Grabbable; snap-on-release disabled.", other);
            }
        }

        private void HandlePointerEvent(PointerEvent pointerEvent)
        {
            switch (pointerEvent.Type)
            {
                case PointerEventType.Unselect:
                    SnapToastIntoPlace();
                    break;

                case PointerEventType.Select:
                    UnfreezeToast();
                    break;
            }
        }

        /// <summary>
        /// Snap the tracked toast to the anchor pose and freeze it in place.
        /// Also usable from a UnityEvent (e.g. a Grabbable pointer event or
        /// InteractableUnityEventWrapper.WhenUnselect) if wired in the Inspector.
        ///
        /// Freezes with constraints and not isKinematic: the Grabbable saves
        /// isKinematic when the toast is grabbed, before we can unfreeze it, and
        /// puts it back on release. A kinematic freeze left the toast floating.
        /// </summary>
        public void SnapToastIntoPlace()
        {
            // Let go just after leaving: the exit isn't reported yet, but it is out.
            if (!IsTrackingToast || _snapAnchor == null)
                return;

            _toast.transform.SetPositionAndRotation(_snapAnchor.position, _snapAnchor.rotation);

            if (_toastRigidbody != null)
            {
                if (!_isFrozen)
                    _originalConstraints = _toastRigidbody.constraints;

                if (!_toastRigidbody.isKinematic)
                {
                    _toastRigidbody.linearVelocity = Vector3.zero;
                    _toastRigidbody.angularVelocity = Vector3.zero;
                }

                _toastRigidbody.constraints = RigidbodyConstraints.FreezeAll;
            }

            _isFrozen = true;

            if (enableDebugLogs)
                Debug.Log($"[ToasterTriggerZone] Snapped toast '{_toast.name}' into place.", _toast);
        }

        /// <summary>
        /// Unfreezes a snapped toast so an external tool (e.g. spatula) can pick
        /// it up without waiting for a hand Select on the toast Grabbable.
        /// Does not clear tracking or notify exit - that still happens when the
        /// toast leaves the trigger.
        /// </summary>
        public void ReleaseSnapForPickup()
        {
            UnfreezeToast();
        }

        private void UnfreezeToast()
        {
            if (!_isFrozen || _toastRigidbody == null)
                return;

            _toastRigidbody.constraints = _originalConstraints;
            _toastRigidbody.WakeUp();
            _isFrozen = false;

            if (enableDebugLogs)
                Debug.Log($"[ToasterTriggerZone] Unfroze toast '{_toast?.name}'.", _toast);
        }

        private void Unsubscribe()
        {
            if (_grabbable != null)
                _grabbable.WhenPointerEventRaised -= HandlePointerEvent;

            _grabbable = null;
            _toast = null;
            _toastRigidbody = null;
            _isFrozen = false;
        }
    }
}
