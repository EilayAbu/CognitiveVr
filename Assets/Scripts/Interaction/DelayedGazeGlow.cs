using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace CognitiveVR.Interaction
{
    /// <summary>
    /// Delayed gaze relay.
    ///
    /// Watches the player's gaze on a "trigger" object (A). Once the player has
    /// continuously looked at A for <see cref="_requiredGazeSeconds"/>, schedules
    /// a one-shot timer that, after <see cref="_delaySeconds"/> seconds, enables
    /// the <see cref="GazeGlow"/> on a "target" object (B) and on every extra
    /// hint target (e.g. the umbrella).
    ///
    /// The countdown can also be started from outside with
    /// <see cref="StartCountdown"/> (e.g. a failed reach for the key). It runs
    /// once: whichever source comes first starts it, later calls are ignored.
    /// <see cref="CanStartCountdown"/> can hold it back (e.g. until the session
    /// has started); while it returns false, gaze on A is not accumulated.
    ///
    /// If a <see cref="ChairNudge"/> is assigned, after a further
    /// <see cref="_nudgeDelaySeconds"/> it wiggles the chair every
    /// <see cref="_nudgeRepeatSeconds"/> until the hints are stopped. The target
    /// keeps glowing for the whole wiggle and slide, wherever the player looks.
    ///
    /// Picking up a hinted object does not stop anything: the umbrella is also
    /// packed in the bag and the mop also cleans the puddle. The owner of the task
    /// calls <see cref="StopHints"/> once the player really uses one of them for A
    /// (see KeyTaskBridge). That turns every glow off and stops the wiggle. Only
    /// the first look at A is still reported after that, as data.
    /// </summary>
    [DisallowMultipleComponent]
    public class DelayedGazeGlow : MonoBehaviour
    {
        [Serializable]
        public class HintTarget
        {
            [Tooltip("GazeGlow on the hinted object. Disabled on Awake, enabled together with the main target.")]
            public GazeGlow glow;
        }

        [Header("Detection (Trigger - object A)")]
        [Tooltip("Optional override. Leave empty to auto-use Camera.main transform.")]
        [SerializeField] private Transform _headTransformOverride;

        [Tooltip("Object A: the player has to look at this object to start the relay.")]
        [SerializeField] private Transform _triggerObject;

        [Tooltip("Looking-at angle (degrees from camera forward) to count gaze on A.")]
        [Range(0f, 90f)]
        [SerializeField] private float _enterAngleDegrees = 12f;

        [Tooltip("Looking-away angle (must be >= enter angle) before gaze on A is dropped.")]
        [Range(0f, 90f)]
        [SerializeField] private float _exitAngleDegrees = 18f;

        [SerializeField] private bool _useTriggerDistanceLimit = true;

        [Tooltip("Maximum distance from the camera at which gaze on A counts.")]
        [SerializeField] private float _triggerMaxDistance = 5f;

        [Tooltip("Minimum continuous gaze (in seconds) on A before the delay timer starts.")]
        [SerializeField] private float _requiredGazeSeconds = 1f;

        [Header("Delay")]
        [Tooltip("Seconds to wait after A is registered before enabling B's GazeGlow.")]
        [SerializeField] private float _delaySeconds = 120f;

        [Header("Target (object B)")]
        [Tooltip("GazeGlow on object B. It will be disabled on Awake and enabled after the delay elapses.")]
        [SerializeField] private GazeGlow _targetGazeGlow;

        [Header("Extra hint targets")]
        [Tooltip("Other objects that glow at the same moment as B (e.g. the umbrella). Picking one up does not stop the hints.")]
        [SerializeField] private List<HintTarget> _extraTargets = new List<HintTarget>();

        [Header("Nudge (after the glow)")]
        [Tooltip("Optional: wiggles the chair if the glow hints didn't help.")]
        [SerializeField] private ChairNudge _nudge;

        [Tooltip("Seconds after the glows turn on before the first wiggle.")]
        [SerializeField] private float _nudgeDelaySeconds = 60f;

        [Tooltip("Seconds between wiggles.")]
        [SerializeField] private float _nudgeRepeatSeconds = 20f;

        [Tooltip("Maximum number of wiggles. 0 = unlimited.")]
        [SerializeField] private int _maxNudges;

        [Header("Debug")]
        [SerializeField] private bool _verboseLogs;

        /// <summary>The player looked at A long enough. Arg = head-to-A distance (m).</summary>
        public event Action<float> TriggerGazeRegistered;
        /// <summary>The delay elapsed and every hint glow was turned on.</summary>
        public event Action HintGlowsEnabled;
        /// <summary>
        /// A hinted object's outline became visible for the first time. Args: object
        /// name, head-to-object angle (degrees), distance (m), and whether it was
        /// lit by the slide (true) or by the player facing it (false).
        /// </summary>
        public event Action<string, float, float, bool> GlowFirstShown;
        /// <summary>The chair was wiggled. Arg = wiggle count so far.</summary>
        public event Action<int> ChairNudged;
        /// <summary>The hints were stopped. Arg = reason ("tool_at_key:&lt;tool&gt;", "ladder_in_place", "solved").</summary>
        public event Action<string> HintsStopped;
        /// <summary>A scheduled chair wiggle did not happen (Nudge() returned false, e.g. chair held/moving). Arg = wiggles so far.</summary>
        public event Action<int> ChairNudgeSkipped;

        private readonly HashSet<GazeGlow> _shownGlows = new HashSet<GazeGlow>();
        private readonly List<(GazeGlow glow, Action<float, float> handler)> _glowSubscriptions =
            new List<(GazeGlow, Action<float, float>)>();

        private Transform _cachedHead;
        private float _continuousGazeTime;
        private float _lastTriggerDistance;
        private bool _gazeRegistered;
        private bool _countdownStarted;
        private string _countdownSource = "";
        private bool _glowsEnabled;
        private bool _stopped;
        private int _nudgeCount;
        private Coroutine _hintRoutine;

        /// <summary>
        /// Optional gate. While set and returning false, gaze on A is not counted
        /// and <see cref="StartCountdown"/> does nothing. Null = always allowed.
        /// </summary>
        public Func<bool> CanStartCountdown { get; set; }

        public bool IsGazeRegistered => _gazeRegistered;
        /// <summary>True once the hint countdown has started (by gaze or from outside).</summary>
        public bool IsCountdownStarted => _countdownStarted;
        /// <summary>What started the countdown ("gaze", "reach", ...). Empty until then.</summary>
        public string CountdownSource => _countdownSource;
        public bool IsTargetEnabled => _targetGazeGlow != null && _targetGazeGlow.enabled;
        public bool AreGlowsEnabled => _glowsEnabled;
        /// <summary>True once <see cref="StopHints"/> was called. They never start again.</summary>
        public bool IsStopped => _stopped;

        /// <summary>The nudge driven by this relay, or null.</summary>
        public ChairNudge Nudger => _nudge;
        public int NudgeCount => _nudgeCount;
        /// <summary>Seconds between the first look at the key and the first hint (glow).</summary>
        public float HintDelaySeconds => _delaySeconds;
        /// <summary>Seconds between the glow hint and the first chair wiggle.</summary>
        public float NudgeDelaySeconds => _nudgeDelaySeconds;
        /// <summary>Seconds between chair wiggles.</summary>
        public float NudgeRepeatSeconds => _nudgeRepeatSeconds;

        private void Awake()
        {
            if (_targetGazeGlow != null)
            {
                _targetGazeGlow.enabled = false;
            }

            foreach (HintTarget target in _extraTargets)
            {
                if (target == null || target.glow == null)
                    continue;

                target.glow.enabled = false;
            }

            if (_targetGazeGlow == null && _verboseLogs)
            {
                Debug.LogWarning(
                    $"[{nameof(DelayedGazeGlow)}] No target GazeGlow assigned on {name}. Relay will be inert.",
                    this);
            }

            ResolveHead();
        }

        private void OnEnable()
        {
            SubscribeGlow(_targetGazeGlow);

            foreach (HintTarget target in _extraTargets)
            {
                if (target == null)
                    continue;

                SubscribeGlow(target.glow);
            }
        }

        private void OnDisable()
        {
            foreach (var subscription in _glowSubscriptions)
            {
                if (subscription.glow != null)
                    subscription.glow.HighlightTurnedOn -= subscription.handler;
            }

            _glowSubscriptions.Clear();
        }

        private void OnValidate()
        {
            if (_exitAngleDegrees < _enterAngleDegrees)
                _exitAngleDegrees = _enterAngleDegrees;

            if (_requiredGazeSeconds < 0f)
                _requiredGazeSeconds = 0f;

            if (_delaySeconds < 0f)
                _delaySeconds = 0f;

            if (_triggerMaxDistance < 0.05f)
                _triggerMaxDistance = 0.05f;

            if (_nudgeDelaySeconds < 0f)
                _nudgeDelaySeconds = 0f;

            if (_nudgeRepeatSeconds < 0.1f)
                _nudgeRepeatSeconds = 0.1f;

            if (_maxNudges < 0)
                _maxNudges = 0;
        }

        private void Update()
        {
            if (_targetGazeGlow != null)
                _targetGazeGlow.ForceOn = !_stopped && _nudge != null && _nudge.IsNudging;

            if (_gazeRegistered)
                return;

            if (!IsCountdownAllowed())
            {
                _continuousGazeTime = 0f;
                return;
            }

            UpdateTriggerGaze();
        }

        private void UpdateTriggerGaze()
        {
            Transform head = ResolveHead();
            if (head == null || _triggerObject == null)
            {
                _continuousGazeTime = 0f;
                return;
            }

            Vector3 toObject = _triggerObject.position - head.position;
            float sqr = toObject.sqrMagnitude;
            if (sqr < 1e-6f)
            {
                _continuousGazeTime = 0f;
                return;
            }

            if (_useTriggerDistanceLimit && sqr > _triggerMaxDistance * _triggerMaxDistance)
            {
                _continuousGazeTime = 0f;
                return;
            }

            float angle = Vector3.Angle(head.forward, toObject);

            // Hysteresis identical to GazeGlow: once we've started accumulating
            // gaze, allow a wider exit cone so micro-jitter doesn't reset us.
            float threshold = _continuousGazeTime > 0f ? _exitAngleDegrees : _enterAngleDegrees;
            bool looking = angle <= threshold;

            if (looking)
            {
                _continuousGazeTime += Time.deltaTime;
                _lastTriggerDistance = Mathf.Sqrt(sqr);
                if (_continuousGazeTime >= _requiredGazeSeconds)
                {
                    RegisterTriggerGaze();
                }
            }
            else
            {
                _continuousGazeTime = 0f;
            }
        }

        private void RegisterTriggerGaze()
        {
            if (_gazeRegistered)
                return;

            _gazeRegistered = true;

            Debug.Log(
                $"[{nameof(DelayedGazeGlow)}] First look at '{(_triggerObject != null ? _triggerObject.name : "<null>")}' " +
                $"at {_lastTriggerDistance:0.##}m.",
                this);

            TriggerGazeRegistered?.Invoke(_lastTriggerDistance);

            StartCountdown("gaze"); // does nothing if the hints were stopped

            if (_stopped)
                enabled = false;
        }

        /// <summary>
        /// Starts the hint countdown if it hasn't started yet. Returns true only
        /// for the call that actually started it; false if it is already running,
        /// the hints were stopped, or <see cref="CanStartCountdown"/> says no.
        /// </summary>
        public bool StartCountdown(string source)
        {
            if (_stopped || _countdownStarted || !isActiveAndEnabled || !IsCountdownAllowed())
                return false;

            _countdownStarted = true;
            _countdownSource = source ?? "";

            if (_verboseLogs)
            {
                Debug.Log($"[{nameof(DelayedGazeGlow)}] Countdown started by '{_countdownSource}'. Hints in {_delaySeconds:0.##}s.", this);
            }

            _hintRoutine = StartCoroutine(RunHintSequence());
            return true;
        }

        private bool IsCountdownAllowed()
        {
            return CanStartCountdown == null || CanStartCountdown();
        }

        private IEnumerator RunHintSequence()
        {
            if (_delaySeconds > 0f)
            {
                yield return new WaitForSeconds(_delaySeconds);
            }

            if (_stopped)
                yield break;

            if (_targetGazeGlow != null)
                _targetGazeGlow.AimAtVisibleCentre();

            SetGlows(true);
            _glowsEnabled = true;

            if (_verboseLogs)
            {
                Debug.Log($"[{nameof(DelayedGazeGlow)}] Delay elapsed -> enabled hint glows.", this);
            }

            HintGlowsEnabled?.Invoke();

            if (_nudge == null)
                yield break;

            if (_nudgeDelaySeconds > 0f)
            {
                yield return new WaitForSeconds(_nudgeDelaySeconds);
            }

            while (!_stopped && (_maxNudges <= 0 || _nudgeCount < _maxNudges))
            {
                if (_nudge.Nudge())
                {
                    _nudgeCount++;

                    if (_verboseLogs)
                    {
                        Debug.Log($"[{nameof(DelayedGazeGlow)}] Chair nudge #{_nudgeCount}.", this);
                    }

                    ChairNudged?.Invoke(_nudgeCount);
                }
                else
                {
                    ChairNudgeSkipped?.Invoke(_nudgeCount);
                }

                yield return new WaitForSeconds(_nudgeRepeatSeconds);
            }
        }

        /// <summary>
        /// Ends the hint sequence for good: turns off every glow and stops the
        /// wiggle. Safe to call more than once.
        /// </summary>
        public void StopHints(string reason)
        {
            if (_stopped)
                return;

            _stopped = true;

            if (_hintRoutine != null)
            {
                StopCoroutine(_hintRoutine);
                _hintRoutine = null;
            }

            SetGlows(false);
            if (_targetGazeGlow != null)
                _targetGazeGlow.ForceOn = false;

            if (_nudge != null)
            {
                _nudge.Cancel();
            }

            if (_verboseLogs)
            {
                Debug.Log($"[{nameof(DelayedGazeGlow)}] Hints stopped ({reason}).", this);
            }

            HintsStopped?.Invoke(reason);

            // Until then it keeps watching for the first look at A.
            if (_gazeRegistered)
                enabled = false;
        }

        private void SetGlows(bool on)
        {
            if (_targetGazeGlow != null)
                _targetGazeGlow.enabled = on;

            foreach (HintTarget target in _extraTargets)
            {
                if (target != null && target.glow != null)
                    target.glow.enabled = on;
            }
        }

        private void SubscribeGlow(GazeGlow glow)
        {
            if (glow == null)
                return;

            Action<float, float> handler = (angle, distance) =>
            {
                if (_shownGlows.Add(glow))
                    GlowFirstShown?.Invoke(glow.name, angle, distance, glow.ForceOn);
            };
            glow.HighlightTurnedOn += handler;
            _glowSubscriptions.Add((glow, handler));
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
