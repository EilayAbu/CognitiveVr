using System.Collections.Generic;
using UnityEngine;
using Oculus.Interaction;

namespace CognitiveVR.Data
{
    /// <summary>
    /// Drop-on-and-forget usage reporter for a single scene item.
    ///
    /// Finds every Meta ISDK interactable (IInteractableView) on this object
    /// and its children (HandGrabInteractable, GrabInteractable,
    /// PokeInteractable, RayInteractable...) and reports the AGGREGATED
    /// select / hover transitions to <see cref="ExperimentDataManager"/>.
    /// Aggregation means: an item grabbed by hand tracking AND controller
    /// interactables still logs one clean select/unselect pair, and a
    /// hand-to-hand transfer with overlap stays one continuous hold.
    /// The backpack's storage slots are skipped, so the bag's rows are only
    /// about a hand on the bag itself.
    ///
    /// Works for grabbable props and poke buttons alike. Does not modify any
    /// existing component. Do NOT also wire the same item's
    /// InteractableUnityEventWrapper to the manager, or you'll get duplicates.
    /// </summary>
    public class ItemUsageTracker : MonoBehaviour
    {
        [Tooltip("Name used in the log. Empty = InventoryItemMetaBridge.ItemName if present (keeps names identical to backpack rows), else the GameObject name.")]
        [SerializeField] private string overrideItemName;

        [Tooltip("Also log hover enter/exit (hand approaching the item). Enables the hover_to_select hesitation metric.")]
        [SerializeField] private bool trackHover = true;

        [Tooltip("Tag this item for the bag-collection measurement. Purely descriptive - written to the item's CSV rows and JSON summary, does not change what gets logged.")]
        [SerializeField] private bool bagCollectionMeasurement = false;

        [Tooltip("Tag this item for the initiative measurement. Purely descriptive - written to the item's CSV rows and JSON summary, does not change what gets logged.")]
        [SerializeField] private bool initiativeMeasurement = false;

        [Header("Floor Contact")]
        [Tooltip("Log an item_dropped row when this item is let go and then falls to the floor.")]
        [SerializeField] private bool trackFloorContact = true;

        [Tooltip("Which layer(s) count as the floor. Must be set - an empty mask logs nothing.")]
        [SerializeField] private LayerMask floorLayers;

        [Tooltip("How far the item's centre must come down after it is let go to count as a drop (metres). Filters an item being put down.")]
        [SerializeField, Min(0f)] private float minFallHeight = 0.1f;

        // Moving farther than this in one physics step is a reset, not a fall.
        private const float TeleportStep = 0.5f;
        // Landed = not coming down faster than this anymore (m/s).
        private const float LandedSpeed = 0.1f;

        private readonly List<IInteractableView> _views = new List<IInteractableView>();
        private int _selectCount;
        private int _hoverCount;
        private string _itemName;
        private int _dropCount;

        private Rigidbody _body;
        private bool _watchingFall;      // let go, and hasn't landed or been grabbed again
        private float _releasedAt;
        private float _releaseHeight;
        private float _fastestFall;
        private Vector3 _lastCenter;
        private float _lastFloorContactAt = -999f;
        private string _floorName = "";

        /// <summary>How many times this item was dropped on the floor this session.</summary>
        public int DropCount => _dropCount;

        /// <summary>
        /// The name this item is logged under. Read by GazeObjectTracker so that
        /// gaze rows use exactly the same key as interaction and backpack rows.
        /// </summary>
        public string ItemName
        {
            get
            {
                if (string.IsNullOrEmpty(_itemName))
                    _itemName = ResolveItemName();

                return _itemName;
            }
        }

        /// <summary>Whether this item is tagged for the bag-collection measurement (Inspector-set, default false).</summary>
        public bool BagCollectionMeasurement => bagCollectionMeasurement;

        /// <summary>Whether this item is tagged for the initiative measurement (Inspector-set, default false).</summary>
        public bool InitiativeMeasurement => initiativeMeasurement;

        private static ExperimentDataManager Manager => ExperimentDataManager.Instance;

        private void Awake()
        {
            _itemName = ResolveItemName();

            foreach (MonoBehaviour mb in GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb is IInteractableView view && !IsInOwnSlot(mb))
                {
                    _views.Add(view);
                }
            }

            if (_views.Count == 0)
            {
                Debug.LogWarning($"[{nameof(ItemUsageTracker)}] No IInteractableView found under '{name}'. Nothing will be logged for this item.", this);
            }

            if (trackFloorContact)
            {
                if (floorLayers.value == 0)
                {
                    Debug.LogWarning($"[{nameof(ItemUsageTracker)}] '{name}': Track Floor Contact is on but Floor Layers is empty - no drops will be logged.", this);
                }

                // Collision callbacks are delivered to the Rigidbody's GameObject.
                // If the body sits on a parent, this component never hears them.
                _body = GetComponent<Rigidbody>();
                if (_body == null)
                {
                    Rigidbody parentBody = GetComponentInParent<Rigidbody>();
                    Debug.LogWarning($"[{nameof(ItemUsageTracker)}] '{name}': no Rigidbody on this GameObject"
                        + (parentBody != null ? $" (it is on '{parentBody.name}')" : "")
                        + " - floor contacts will not be detected. Move this component onto the Rigidbody object.", this);
                }
            }
        }

        /// <summary>
        /// True for the storage slots inside the backpack. An item sitting in a
        /// slot keeps that slot selected, which would log the bag as held.
        /// </summary>
        private bool IsInOwnSlot(MonoBehaviour interactable)
        {
            var slot = interactable.GetComponentInParent<CognitiveVR.Interaction.BackpackSlot>(true);
            return slot != null && slot.transform.IsChildOf(transform);
        }

        private void OnEnable()
        {
            _selectCount = 0;
            _hoverCount = 0;
            _watchingFall = false;

            // Registered here rather than Awake: Unity does not guarantee this
            // runs after ExperimentDataManager.Awake (which sets Instance), but
            // it does run all Awakes before any OnEnable for scene objects.
            Manager?.SetItemMeasurements(_itemName, bagCollectionMeasurement, initiativeMeasurement);

            foreach (IInteractableView view in _views)
            {
                view.WhenStateChanged += HandleStateChanged;
            }
        }

        private void OnDisable()
        {
            foreach (IInteractableView view in _views)
            {
                view.WhenStateChanged -= HandleStateChanged;
            }
        }

        private void HandleStateChanged(InteractableStateChangeArgs args)
        {
            bool wasSelect = args.PreviousState == InteractableState.Select;
            bool isSelect = args.NewState == InteractableState.Select;

            if (isSelect && !wasSelect)
            {
                _selectCount++;
                if (_selectCount == 1)
                {
                    _watchingFall = false;
                    Manager?.LogSelect(_itemName);
                }
            }
            else if (wasSelect && !isSelect)
            {
                _selectCount = Mathf.Max(0, _selectCount - 1);
                if (_selectCount == 0)
                {
                    Manager?.LogUnselect(_itemName);
                    StartFallWatch();
                }
            }

            if (!trackHover) return;

            // "Hovering" = the hand is on/near the item, so Select counts too.
            // Counted across all of the item's interactables, so a hand moving
            // between two grab points on the same item logs one hover, not two.
            bool wasHovering = wasSelect || args.PreviousState == InteractableState.Hover;
            bool isHovering = isSelect || args.NewState == InteractableState.Hover;

            if (isHovering && !wasHovering)
            {
                _hoverCount++;
                if (_hoverCount == 1)
                    Manager?.LogHoverEnter(_itemName);
            }
            else if (wasHovering && !isHovering)
            {
                _hoverCount = Mathf.Max(0, _hoverCount - 1);
                if (_hoverCount == 0)
                    Manager?.LogHoverExit(_itemName);
            }
        }

        // ------------------------------------------------------------------ //
        // Drops: let go, and then really fell to the floor
        // ------------------------------------------------------------------ //

        private void StartFallWatch()
        {
            if (!trackFloorContact || floorLayers.value == 0 || _body == null) return;

            _watchingFall = true;
            _releasedAt = Time.time;
            _releaseHeight = _body.worldCenterOfMass.y;
            _lastCenter = _body.worldCenterOfMass;
            _fastestFall = 0f;
            _lastFloorContactAt = -999f;
            _floorName = "";
        }

        /// <summary>
        /// A drop = after the last hand let go, the item's centre came down at least
        /// minFallHeight and it landed on the floor. Going by height and not by the
        /// first contact also catches a tall item (mop, ladder) that already touched
        /// the floor when it was let go and then tipped over. Putting an item down
        /// barely lowers it, so that doesn't count. Once per release.
        /// </summary>
        private void FixedUpdate()
        {
            if (!_watchingFall) return;

            Vector3 center = _body.worldCenterOfMass;
            float step = Vector3.Distance(center, _lastCenter);
            _lastCenter = center;

            // Put back at its start position (e.g. after going through a wall), not a fall.
            if (step > TeleportStep)
            {
                _watchingFall = false;
                return;
            }

            float fallSpeed = -_body.linearVelocity.y;
            _fastestFall = Mathf.Max(_fastestFall, fallSpeed);

            bool onFloor = Time.fixedTime - _lastFloorContactAt <= Time.fixedDeltaTime * 2f;
            float fallen = _releaseHeight - center.y;
            if (!onFloor || fallen < minFallHeight || fallSpeed > LandedSpeed) return;

            _watchingFall = false;
            LogDrop(fallen);
        }

        private void LogDrop(float fallen)
        {
            if (Manager == null) return;

            // Packed after it was let go: the bag carried it down.
            foreach (string packed in Manager.BagContents)
                if (packed == ItemName) return;

            _dropCount++;

            System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
            Manager.LogItemDropped(ItemName, _fastestFall,
                $"surface={_floorName}"
                + $"|speed_ms={_fastestFall.ToString("F2", inv)}"
                + $"|fall_m={fallen.ToString("F2", inv)}"
                + $"|since_release_s={(Time.time - _releasedAt).ToString("F2", inv)}"
                + $"|drop_number={_dropCount}");
        }

        // Unity delivers these to the GameObject carrying the Rigidbody, which is
        // why Awake warns when that is not this object.
        private void OnCollisionEnter(Collision collision) => NoteFloorContact(collision);
        private void OnCollisionStay(Collision collision) => NoteFloorContact(collision);

        private void NoteFloorContact(Collision collision)
        {
            if (!_watchingFall) return;
            if ((floorLayers.value & (1 << collision.gameObject.layer)) == 0) return;

            _lastFloorContactAt = Time.fixedTime;
            _floorName = collision.gameObject.name;
        }

        private string ResolveItemName()
        {
            if (!string.IsNullOrWhiteSpace(overrideItemName))
            {
                return overrideItemName;
            }

            // Keep names identical to the backpack's item_in / item_out rows.
            var bridge = GetComponentInChildren<CognitiveVR.Interaction.InventoryItemMetaBridge>(true);
            if (bridge != null && !string.IsNullOrWhiteSpace(bridge.ItemName))
            {
                return bridge.ItemName;
            }

            return gameObject.name;
        }
    }
}