using System;
using System.Collections.Generic;
using System.Globalization;
using Oculus.Interaction;
using Oculus.Interaction.Surfaces;
using UnityEngine;
using CognitiveVR.Data;

namespace CognitiveVR.Tasks
{
    /// <summary>
    /// Pipes ToasterController activity into the experiment CSV. Purely a
    /// subscriber - it never drives the toaster, only reads it. Drop it on the
    /// same GameObject as the ToasterController; no Inspector wiring needed.
    ///
    /// Logged under category "task":
    ///   toaster_state  - every state transition, value = cooking elapsed.
    ///                    The Done row carries the final burn severity.
    ///   toaster_power  - power on/off
    ///   toaster_tried_to_activate - a fingertip touched the button and lifted
    ///                    off without the button registering, so the power did
    ///                    not change. value = attempt number. Only after Start.
    ///   toaster_lid    - lid opened / closed
    ///   toast_inserted - toast placed inside the toaster
    ///   toast_removed  - toast taken out (temporary removal, not finalization)
    ///
    /// Lid and toast presence are polled rather than event-driven, because the
    /// controller exposes them as UnityEvents only. Both are simple bool reads.
    ///
    /// The same events are also accumulated into a <see cref="ToasterTaskSummary"/>
    /// which ExperimentDataManager embeds in the session summary JSON, next to
    /// the backpack report. Read it via <see cref="BuildSummary"/>.
    /// </summary>
    [RequireComponent(typeof(ToasterController))]
    public class ToasterDataBridge : MonoBehaviour
    {
        [Tooltip("Name used in the 'object' column. Keep it identical to the toaster's gaze name so the rows join in the summary.")]
        [SerializeField] private string logName = "Toaster";

        [Tooltip("Log lid open/close transitions.")]
        [SerializeField] private bool trackLid = true;

        [Tooltip("Log toast inserted/removed transitions.")]
        [SerializeField] private bool trackToastPresence = true;

        [Header("Failed button presses")]
        [Tooltip("Log toaster_tried_to_activate when a fingertip touches the button but the power doesn't change.")]
        [SerializeField] private bool trackFailedPresses = true;

        [Tooltip("The toaster's power button. Empty = found under this object.")]
        [SerializeField] private PokeInteractable button;

        [Tooltip("The moving part of that button. Empty = found under this object.")]
        [SerializeField] private PokeInteractableVisual buttonVisual;

        // Metres. A touch starts within TouchMargin of the button top and ends once
        // the finger is ReleaseMargin away, so resting on the edge is one touch.
        private const float TouchMargin = 0.003f;
        private const float ReleaseMargin = 0.01f;
        // A finger first seen deeper than this came from behind, not onto the button.
        private const float MaxDepthAtContact = 0.02f;
        // Failed touches ending this close together are the same touch.
        private const float SameTouchSeconds = 0.1f;

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private ToasterController _toaster;

        private bool _lidWasOpen;
        private bool _toastWasInside;
        private bool _initialized;

        // t_logger_s of the last power-on / toast-in and of the Idle->Cooking start. -1 = never.
        private float _lastPowerOnAt = -1f;
        private float _lastToastInAt = -1f;
        private float _cookingStartedAt = -1f;

        /// <summary>One poke point of the rig and its current touch of the button.</summary>
        private sealed class Fingertip
        {
            public PokeInteractor Poke;
            public bool Touching;
            public bool Registered;
            public float TouchedAt;
            public float LowestHeight;
            public float LastHeight = float.MaxValue;
        }

        private readonly List<Fingertip> _fingertips = new List<Fingertip>();
        private float _nextFingertipSearchAt;
        private float _buttonTravel;       // metres from resting to fully pressed, 0 = not measured
        private float _lastFailedPressTime = -1f;

        private readonly ToasterTaskSummary _summary = new ToasterTaskSummary();

        private static ExperimentDataManager Manager => ExperimentDataManager.Instance;

        private void Awake()
        {
            _toaster = GetComponent<ToasterController>();

            if (button == null) button = GetComponentInChildren<PokeInteractable>(true);
            if (buttonVisual == null) buttonVisual = GetComponentInChildren<PokeInteractableVisual>(true);
        }

        private void Start()
        {
            if (!trackFailedPresses) return;

            // The button is at rest now, so its distance to the press surface is the full travel.
            if (button != null && buttonVisual != null && button.SurfacePatch != null)
                _buttonTravel = DistanceToPressSurface();

            if (_buttonTravel < 1e-4f)
            {
                _buttonTravel = 0f;
                Debug.LogWarning($"[{nameof(ToasterDataBridge)}] No usable power button found under '{name}'. Failed presses won't be logged.", this);
            }
        }

        private void OnEnable()
        {
            _toaster.OnStateChanged += HandleStateChanged;
            _toaster.OnPowerChanged += HandlePowerChanged;
        }

        private void OnDisable()
        {
            _toaster.OnStateChanged -= HandleStateChanged;
            _toaster.OnPowerChanged -= HandlePowerChanged;
            foreach (Fingertip finger in _fingertips) finger.Touching = false;
        }

        private void Update()
        {
            TrackButtonTouches();

            bool lidOpen = _toaster.IsLidOpen();
            bool toastInside = _toaster.ToastInside;

            // First frame just captures the baseline - no phantom rows at startup.
            if (!_initialized)
            {
                _lidWasOpen = lidOpen;
                _toastWasInside = toastInside;
                _initialized = true;
                return;
            }

            if (trackLid && lidOpen != _lidWasOpen)
            {
                _lidWasOpen = lidOpen;
                Manager?.Log("task", "toaster_lid", logName, _toaster.CookingElapsed,
                    lidOpen ? "lid=open" : "lid=closed");

                if (lidOpen)
                {
                    _summary.lidOpenCount++;

                    // A "check" = opening the lid while something is actually cooking.
                    bool cooking = _toaster.State >= ToasterState.Cooking
                                   && _toaster.State <= ToasterState.Burnt;
                    if (cooking)
                    {
                        _summary.checkCount++;
                        if (_summary.firstCheckAt < 0f)
                            _summary.firstCheckAt = LoggerNow();
                    }

                    RecordEvent("lid_opened", $"state={_toaster.State}");
                }
                else
                {
                    _summary.lidCloseCount++;
                    RecordEvent("lid_closed", $"state={_toaster.State}");
                }
            }

            if (trackToastPresence && toastInside != _toastWasInside)
            {
                _toastWasInside = toastInside;
                if (toastInside) _lastToastInAt = LoggerNow();

                Manager?.Log("task", toastInside ? "toast_inserted" : "toast_removed",
                    logName, _toaster.CookingElapsed,
                    $"state={_toaster.State}|lid={(lidOpen ? "open" : "closed")}" +
                    $"|power_on={(_toaster.IsPoweredOn ? 1 : 0)}");

                if (toastInside) _summary.toastInsertCount++;
                else _summary.toastRemoveCount++;

                RecordEvent(toastInside ? "toast_inserted" : "toast_removed",
                    $"state={_toaster.State}|lid={(lidOpen ? "open" : "closed")}");

                // Completion. The controller's Done state never fires from a
                // normal insert-cook-remove cycle (run 160758: a perfect cycle
                // still ended with doneAt=-1), so the natural end of the task is
                // defined here: taking the toast OUT after cooking has finished.
                // Outcome fields are snapshotted at this moment - the established
                // finalize pattern - so nothing the toaster does afterwards can
                // rewrite the result.
                if (!toastInside && _summary.doneAt < 0f &&
                    (_toaster.State == ToasterState.Ready ||
                     _toaster.State == ToasterState.Overcooked ||
                     _toaster.State == ToasterState.Burnt))
                {
                    _summary.doneAt = LoggerNow();
                    _summary.completedBy = "toast_removed_" + _toaster.State.ToString().ToLowerInvariant();
                    _summary.burnSeverity = _toaster.CurrentBurnSeverity.ToString();
                    _summary.totalCookSeconds = _toaster.CookingElapsed;

                    Manager?.Log("task", "toaster_done", logName, _toaster.CookingElapsed,
                        $"severity={_toaster.CurrentBurnSeverity}|state={_toaster.State}" +
                        $"|cook_s={_toaster.CookingElapsed.ToString("F2", Inv)}");
                    RecordEvent("done",
                        $"severity={_toaster.CurrentBurnSeverity}|state={_toaster.State}");
                }
            }
        }

        private void HandleStateChanged(ToasterState state)
        {
            string details = $"state={state}|powered={(_toaster.IsPoweredOn ? 1 : 0)}";

            // The finalizing transition carries the outcome measure.
            if (state == ToasterState.Done)
            {
                details += $"|severity={_toaster.CurrentBurnSeverity}" +
                           $"|cook_s={_toaster.CookingElapsed.ToString("F2", Inv)}";
            }

            float now = LoggerNow();

            // Ready: cook_s should equal the scene's Cook Time (60 s in MainScene);
            // wall_s - cook_s = seconds the cooking was paused (toast out / power off).
            if (state == ToasterState.Ready && _cookingStartedAt >= 0f)
            {
                details += $"|cook_s={_toaster.CookingElapsed.ToString("F2", Inv)}" +
                           $"|wall_s={(now - _cookingStartedAt).ToString("F2", Inv)}";
            }

            Manager?.Log("task", "toaster_state", logName, _toaster.CookingElapsed, details);

            switch (state)
            {
                case ToasterState.Cooking:
                    if (_summary.activatedAt < 0f) _summary.activatedAt = now;
                    if (_cookingStartedAt < 0f)
                    {
                        _cookingStartedAt = now;
                        LogCookingStarted(now);
                    }
                    break;
                case ToasterState.Ready:
                    if (_summary.toastReadyAt < 0f) _summary.toastReadyAt = now;
                    break;
                case ToasterState.Done:
                    if (_summary.doneAt < 0f)
                    {
                        _summary.doneAt = now;
                        _summary.completedBy = "controller_done";
                        _summary.burnSeverity = _toaster.CurrentBurnSeverity.ToString();
                        _summary.totalCookSeconds = _toaster.CookingElapsed;
                    }
                    break;
            }

            RecordEvent($"state_{state}", details);
        }

        /// <summary>
        /// toaster_cooking_started: written once, when the toaster goes Idle -> Cooking.
        ///   order            = power_first (toaster turned on BEFORE the toast went in -
        ///                      it was running empty) | toast_first (toast in, then power on)
        ///   empty_run_s      = power_first only: seconds the toaster was on with no toast
        ///   since_power_on_s / since_toast_in_s = seconds from each to the cooking start
        /// </summary>
        private void LogCookingStarted(float now)
        {
            // The toast can enter and cooking start in the same frame, before this
            // bridge's Update has polled the insert. Treat that as "toast in now".
            if (_toaster.ToastInside && !_toastWasInside)
                _lastToastInAt = now;

            bool powerFirst = _lastPowerOnAt >= 0f && (_lastToastInAt < 0f || _lastPowerOnAt <= _lastToastInAt);
            _summary.cookingOrder = powerFirst ? "power_first" : "toast_first";

            string details = $"order={_summary.cookingOrder}";
            if (powerFirst && _lastToastInAt >= 0f)
            {
                _summary.emptyRunSeconds = _lastToastInAt - _lastPowerOnAt;
                details += $"|empty_run_s={_summary.emptyRunSeconds.ToString("F2", Inv)}";
            }
            if (_lastPowerOnAt >= 0f) details += $"|since_power_on_s={(now - _lastPowerOnAt).ToString("F2", Inv)}";
            if (_lastToastInAt >= 0f) details += $"|since_toast_in_s={(now - _lastToastInAt).ToString("F2", Inv)}";

            Manager?.Log("task", "toaster_cooking_started", logName, null, details);
        }

        private void HandlePowerChanged(bool on)
        {
            if (on) _lastPowerOnAt = LoggerNow();

            Manager?.Log("task", "toaster_power", logName, _toaster.CookingElapsed,
                (on ? "power=on" : "power=off") +
                $"|toast_inside={(_toaster.ToastInside ? 1 : 0)}|state={_toaster.State}");

            _summary.powerToggleCount++;
            RecordEvent(on ? "power_on" : "power_off", $"state={_toaster.State}");
        }

        // ------------------------------------------------------------------ //
        // Failed button presses
        // ------------------------------------------------------------------ //

        private float DistanceToPressSurface()
        {
            Transform surface = button.SurfacePatch.Transform;
            return Mathf.Abs(Vector3.Dot(buttonVisual.transform.position - surface.position, surface.forward));
        }

        /// <summary>
        /// Follows every fingertip against the top of the button. One touch runs
        /// from contact until the finger lifts off again. A touch during which the
        /// button registered (the power changed) is a real press; any other touch is
        /// logged as a failed try. Uses the fingertip and not the button's movement,
        /// because the button stays still for a finger it doesn't accept.
        /// </summary>
        private void TrackButtonTouches()
        {
            if (_buttonTravel <= 0f || button == null) return;

            RefreshFingertips();

            bool registered = button.State == InteractableState.Select;

            foreach (Fingertip finger in _fingertips)
            {
                if (finger.Poke == null) continue;

                if (!finger.Poke.isActiveAndEnabled)
                {
                    finger.Touching = false;
                    finger.LastHeight = float.MaxValue;
                    continue;
                }

                Vector3 tip = finger.Poke.Origin;
                float height = SurfaceUtils.ComputeDistanceAbove(button.SurfacePatch, tip, finger.Poke.Radius);
                float side = SurfaceUtils.ComputeTangentDistance(button.SurfacePatch, tip, finger.Poke.Radius);
                float lastHeight = finger.LastHeight;
                finger.LastHeight = height;

                if (!finger.Touching)
                {
                    float top = _buttonTravel + TouchMargin;

                    // A quick jab can pass the button top between two frames.
                    bool atButton = side <= TouchMargin && height <= top &&
                                    (height >= -MaxDepthAtContact || (lastHeight > top && lastHeight < float.MaxValue));
                    if (!atButton) continue;

                    finger.Touching = true;
                    finger.Registered = false;
                    finger.LowestHeight = height;
                    finger.TouchedAt = Time.time;
                }

                finger.Registered |= registered;
                finger.LowestHeight = Mathf.Min(finger.LowestHeight, height);

                if (height <= _buttonTravel + ReleaseMargin && side <= ReleaseMargin) continue;

                finger.Touching = false;
                if (!finger.Registered) LogFailedPress(finger);
            }
        }

        /// <summary>Finds the rig's fingertips, again if the rig was replaced. At most once a second.</summary>
        private void RefreshFingertips()
        {
            bool missing = _fingertips.Count == 0 || _fingertips.Exists(f => f.Poke == null);
            if (!missing || Time.time < _nextFingertipSearchAt) return;

            _nextFingertipSearchAt = Time.time + 1f;
            _fingertips.Clear();
            foreach (PokeInteractor poke in FindObjectsByType<PokeInteractor>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                _fingertips.Add(new Fingertip { Poke = poke });
        }

        private void LogFailedPress(Fingertip finger)
        {
            // Nothing counts before Start is pressed.
            if (Manager == null || !Manager.HasSessionStarted || Manager.IsLoggingClosed) return;

            // One hand can carry two poke points (hand and controller). Same touch.
            if (Time.time - _lastFailedPressTime < SameTouchSeconds) return;
            _lastFailedPressTime = Time.time;

            _summary.failedPressCount++;
            if (_summary.firstFailedPressAt < 0f) _summary.firstFailedPressAt = LoggerNow();

            float depth = 1f - Mathf.Clamp01(finger.LowestHeight / _buttonTravel);
            string details = $"attempt={_summary.failedPressCount}" +
                             $"|press_depth_pct={(depth * 100f).ToString("F0", Inv)}" +
                             $"|press_s={(Time.time - finger.TouchedAt).ToString("F2", Inv)}" +
                             $"|power_on={(_toaster.IsPoweredOn ? 1 : 0)}" +
                             $"|toast_inside={(_toaster.ToastInside ? 1 : 0)}|state={_toaster.State}";

            Manager.Log("task", "toaster_tried_to_activate", logName, _summary.failedPressCount, details);
            RecordEvent("tried_to_activate", details);
        }

        // ------------------------------------------------------------------ //
        // JSON summary
        // ------------------------------------------------------------------ //

        /// <summary>
        /// Snapshot of the toaster task for the session summary JSON. Counters
        /// and the timeline are accumulated live; outcome fields are filled
        /// from the controller at call time.
        /// </summary>
        public ToasterTaskSummary BuildSummary()
        {
            _summary.finalState = _toaster.State.ToString();
            _summary.finalBurnSeverity = _toaster.CurrentBurnSeverity.ToString();
            _summary.finalCookSeconds = _toaster.CookingElapsed;

            // Only fill outcome fields live if no completion snapshotted them.
            // Once done, the result at the moment of completion is the result.
            if (string.IsNullOrEmpty(_summary.completedBy))
            {
                _summary.burnSeverity = _toaster.CurrentBurnSeverity.ToString();
                _summary.totalCookSeconds = _toaster.CookingElapsed;
            }

            _summary.taskCompleted = _summary.doneAt >= 0f;
            return _summary;
        }

        private void RecordEvent(string eventName, string details)
        {
            _summary.events.Add(new ToasterEvent
            {
                eventName = eventName,
                tLoggerSeconds = LoggerNow(),
                cookingElapsedSeconds = _toaster.CookingElapsed,
                details = details ?? ""
            });
        }

        private static float LoggerNow()
        {
            return Manager != null ? Manager.LoggerElapsed : -1f;
        }

        [Serializable]
        public class ToasterEvent
        {
            public string eventName;
            public float tLoggerSeconds;
            public float cookingElapsedSeconds;
            public string details;
        }

        [Serializable]
        public class ToasterTaskSummary
        {
            // Counters.
            public int lidOpenCount;
            public int lidCloseCount;
            public int toastInsertCount;
            public int toastRemoveCount;
            public int checkCount;
            public int powerToggleCount;
            /// <summary>Times a fingertip touched the button without the power changing.</summary>
            public int failedPressCount;

            // Key timestamps (t_logger_s clock, same as the CSV). -1 = never.
            public float activatedAt = -1f;
            public float firstFailedPressAt = -1f;
            public float toastReadyAt = -1f;
            public float firstCheckAt = -1f;
            public float doneAt = -1f;

            // The toast as it was at the end. Differs from the outcome below if it
            // went back in and kept cooking after the task was done.
            public string finalBurnSeverity;
            public float finalCookSeconds;

            // Outcome, from the first time the cooked toast was taken out.
            public string finalState;
            public string burnSeverity;
            public float totalCookSeconds;
            public bool taskCompleted;
            /// <summary>"toast_removed_ready" / "toast_removed_overcooked" / "toast_removed_burnt" / "controller_done". Empty = not completed.</summary>
            public string completedBy = "";

            /// <summary>"power_first" (toaster ran empty before the toast went in) / "toast_first". Empty = never cooked.</summary>
            public string cookingOrder = "";
            /// <summary>power_first only: seconds the toaster was on with no toast. -1 = n/a.</summary>
            public float emptyRunSeconds = -1f;

            // Full timeline of everything that happened at the toaster.
            public List<ToasterEvent> events = new List<ToasterEvent>();
        }
    }
}