using System;
using System.Collections.Generic;
using System.IO;
using CognitiveVR.Core;
using CognitiveVR.Data;
using CognitiveVR.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace CognitiveVR.Monitoring
{
    /// <summary>
    /// Lets the researcher follow the run on a phone over Wi-Fi: live task status,
    /// timers, what comes next, and an export of the data files.
    ///
    /// Creates itself when the app starts and stays across scenes, so no scene
    /// needs it. To change the settings in the Inspector, add this component to its
    /// own object in the first scene (TutorialScene) and that one is used instead.
    ///
    /// It only reads. Nothing on the phone can change the run.
    ///
    /// The address and code are shown in the headset when the app starts, until a
    /// phone connects or the time below runs out, and never once a run has started.
    /// They are also in the Console. The code is the same on every headset and build.
    ///
    /// The page has a fixed name, so its address is the same on every Wi-Fi. The
    /// address with numbers is shown too, for networks that block names. With two
    /// headsets on one network, give each its own Page Name; otherwise only the
    /// first one gets the name.
    /// </summary>
    public class RunMonitor : MonoBehaviour
    {
        private const string PageResource = "RunMonitorPage";
        // Same as Output Subfolder on ExperimentDataManager. The tutorial has no
        // manager to ask, and earlier runs must be listed there too.
        private const string LogFolder = "ExperimentLogs";

        [Tooltip("The code to type on the phone. Must be exactly 6 digits.")]
        [SerializeField] private string accessCode = "274274";
        [Tooltip("Name in the address: cognitivevr gives http://cognitivevr.local:8080. Letters, digits and - only. Empty = no name.")]
        [SerializeField] private string pageName = "cognitivevr";
        [Tooltip("The port in the address. The next four are tried only if it stays taken for 15 seconds.")]
        [SerializeField] private int port = 8080;
        [Tooltip("Seconds between status updates.")]
        [SerializeField, Min(0.25f)] private float updateInterval = 1f;
        [Tooltip("Seconds between saves of the summary file during a run, while a phone is connected. Keeps a recent copy on the phone in case the headset goes to sleep.")]
        [SerializeField, Min(5f)] private float summaryInterval = 20f;
        [Tooltip("Show the address and code in the headset when the app starts.")]
        [SerializeField] private bool showAddressInHeadset = true;
        [Tooltip("Longest time the address stays up if no phone connects (seconds).")]
        [SerializeField] private float addressSeconds = 60f;

        private static RunMonitor _instance;

        private readonly LiveTaskTracker _tracker = new LiveTaskTracker();
        private readonly List<LiveTaskTracker.Upcoming> _upcoming = new List<LiveTaskTracker.Upcoming>();
        private readonly Dictionary<string, float> _plannedTimes = new Dictionary<string, float>();

        private MonitorHttpServer _server;
        private LocalNameResponder _name;
        private string _lastNameStatus;
#if UNITY_ANDROID && !UNITY_EDITOR
        private AndroidJavaObject _multicastLock;
#endif
        private string _page;
        private string _folder;
        private float _nextUpdateAt;
        private float _nextSummaryAt;
        private const float ServerRetrySeconds = 1f;
        // How long to wait for the usual port, so the address stays the same.
        private const float MainPortWaitSeconds = 15f;
        private float _nextServerTryAt;
        private float _waitForMainPortUntil = -1f;   // -1 = not waiting
        private string _bagNote;

        private SessionTimer _timer;
        private SimulationAutoEnd _autoEnd;
        private WindowPuddleTaskBridge _windowBridge;
        private ScheduledEventRescheduler[] _reschedulers = Array.Empty<ScheduledEventRescheduler>();

        private GameObject _panel;
        private TMP_Text _panelText;
        private float _panelUntil;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void CreateIfMissing()
        {
            if (_instance == null && FindFirstObjectByType<RunMonitor>() == null)
                new GameObject(nameof(RunMonitor)).AddComponent<RunMonitor>();
        }

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(this);
                return;
            }
            _instance = this;
            transform.SetParent(null);
            DontDestroyOnLoad(gameObject);

            _folder = Path.Combine(Application.persistentDataPath, LogFolder);

            var page = Resources.Load<TextAsset>(PageResource);
            _page = page != null ? page.text : "Page file missing: " + PageResource;

            SceneManager.sceneLoaded += HandleSceneLoaded;
            ExperimentDataManager.RowLogged += HandleRow;

            FindSceneObjects();
            StartServer();
            StartName();
            _panelUntil = Time.realtimeSinceStartup + addressSeconds;
        }

        private void OnDestroy()
        {
            if (_instance != this) return;
            _instance = null;
            SceneManager.sceneLoaded -= HandleSceneLoaded;
            ExperimentDataManager.RowLogged -= HandleRow;
            _server?.Dispose();
            _server = null;
            StopName();
        }

        private void OnApplicationPause(bool paused)
        {
            // The system may close the socket while the headset sleeps.
            if (paused || _instance != this) return;
            if (_server != null && !_server.IsRunning) StartServer();
            _name?.Refresh();
        }

        // ------------------------------------------------------------------ //
        // Fixed name
        // ------------------------------------------------------------------ //

        private void StartName()
        {
            if (string.IsNullOrEmpty(pageName)) return;
            if (!LocalNameResponder.IsValidName(pageName))
            {
                Debug.LogWarning($"[{nameof(RunMonitor)}] Page Name \"{pageName}\" can't be used. Letters, digits and - only.", this);
                return;
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            // Without this lock Android drops the messages phones use to ask for a name.
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var app = activity.Call<AndroidJavaObject>("getApplicationContext"))
                using (var wifi = app.Call<AndroidJavaObject>("getSystemService", "wifi"))
                {
                    _multicastLock = wifi.Call<AndroidJavaObject>("createMulticastLock", "RunMonitor");
                    _multicastLock.Call("setReferenceCounted", false);
                    _multicastLock.Call("acquire");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[{nameof(RunMonitor)}] No Wi-Fi multicast lock, the page name may not work: {e.Message}", this);
            }
#endif
            _name = new LocalNameResponder(pageName);
        }

        private void StopName()
        {
            _name?.Dispose();
            _name = null;
#if UNITY_ANDROID && !UNITY_EDITOR
            try { _multicastLock?.Call("release"); } catch (Exception) { /* Closing anyway. */ }
            _multicastLock?.Dispose();
            _multicastLock = null;
#endif
        }

        /// <summary>The address with the fixed name, or null while the name isn't working.</summary>
        private string NamedAddress() =>
            _name != null && _name.IsActive ? $"http://{_name.Host}:{_server.Port}" : null;

        private void LogNameStatus()
        {
            if (_name == null || !_server.IsRunning) return;
            string status = NamedAddress() ?? (_name.Problem == null ? null : "off, " + _name.Problem);
            if (status == null || status == _lastNameStatus) return;
            _lastNameStatus = status;
            Debug.Log($"[{nameof(RunMonitor)}] Phone page name: {status}", this);
        }

        private void StartServer()
        {
            _server?.Dispose();
            _server = new MonitorHttpServer(accessCode, _page, _folder);

            float now = Time.realtimeSinceStartup;
            if (_waitForMainPortUntil < 0f) _waitForMainPortUntil = now + MainPortWaitSeconds;
            bool mainPortOnly = now < _waitForMainPortUntil;

            if (!_server.Start(port, mainPortOnly ? 1 : 5))
            {
                if (mainPortOnly) return; // Update tries again in a second.
                Debug.LogWarning($"[{nameof(RunMonitor)}] Could not open a port from {port}. The phone page is off.", this);
                return;
            }
            _waitForMainPortUntil = -1f;
            PublishState();
            Debug.Log($"[{nameof(RunMonitor)}] Phone page: {Address() ?? "no network"}  code {accessCode}", this);
        }

        private string Address()
        {
            string ip = MonitorHttpServer.FindLocalAddress();
            return ip == null ? null : $"http://{ip}:{_server.Port}";
        }

        private void HandleSceneLoaded(Scene scene, LoadSceneMode mode) => FindSceneObjects();

        private void FindSceneObjects()
        {
            _timer = FindFirstObjectByType<SessionTimer>();
            _autoEnd = FindFirstObjectByType<SimulationAutoEnd>();
            _windowBridge = FindFirstObjectByType<WindowPuddleTaskBridge>();
            _reschedulers = FindObjectsByType<ScheduledEventRescheduler>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            _plannedTimes.Clear();
        }

        private void HandleRow(string category, string evt, string obj, float? value, string details, float t)
        {
            _tracker.HandleRow(category, evt, obj, value, details, t);

            // The run is over and its files are complete: tell the phone on the next
            // frame, so it copies them before the headset comes off.
            if (_tracker.Ended) _nextUpdateAt = 0f;
        }

        private void Update()
        {
            if (Time.realtimeSinceStartup < _nextUpdateAt) return;
            _nextUpdateAt = Time.realtimeSinceStartup + updateInterval;

            KeepServerRunning();
            LogNameStatus();
            PublishState();
            UpdatePanel();
            SaveSummaryForPhone();
        }

        /// <summary>A network error can close the server in the middle of a run. Open it again.</summary>
        private void KeepServerRunning()
        {
            if (_server == null || _server.IsRunning || Time.realtimeSinceStartup < _nextServerTryAt) return;
            _nextServerTryAt = Time.realtimeSinceStartup + ServerRetrySeconds;
            StartServer();
        }

        private void SaveSummaryForPhone()
        {
            if (!_tracker.Started || _tracker.Ended || _server == null || !_server.IsPhoneConnected) return;
            if (Time.realtimeSinceStartup < _nextSummaryAt) return;
            _nextSummaryAt = Time.realtimeSinceStartup + summaryInterval;

            ExperimentDataManager manager = ExperimentDataManager.Instance;
            if (manager != null) manager.SaveSummarySoFar();
        }

        // ------------------------------------------------------------------ //
        // Status
        // ------------------------------------------------------------------ //

        private void PublishState()
        {
            if (_server == null || !_server.IsRunning) return;

            ExperimentDataManager manager = ExperimentDataManager.Instance;
            bool inRun = manager != null;
            string phase = !inRun ? "tutorial" : _tracker.Ended ? "ended" : _tracker.Started ? "running" : "ready";

            float elapsed = _tracker.Ended ? _tracker.EndedAt
                : _tracker.Started && _timer != null ? _timer.ElapsedTime : 0f;
            float total = _autoEnd != null ? _autoEnd.AutoEndAfterSeconds
                : _timer != null ? _timer.SessionDuration : 0f;

            _upcoming.Clear();
            if (inRun && !_tracker.Ended) CollectUpcoming();

            _server.SetState(_tracker.BuildJson(phase,
                inRun ? manager.RunName : "", inRun ? manager.ParticipantId : "",
                elapsed, total, _upcoming, BagNote(manager)));
        }

        private void CollectUpcoming()
        {
            if (_timer != null)
            {
                foreach (SessionTimer.ScheduledEvent evt in _timer.ScheduledEvents)
                {
                    if (evt == null) continue;
                    if (!_plannedTimes.ContainsKey(evt.Id)) _plannedTimes[evt.Id] = evt.TriggerTime;
                    if (evt.Triggered) continue;

                    _upcoming.Add(new LiveTaskTracker.Upcoming
                    {
                        Name = EventName(evt),
                        At = evt.TriggerTime,
                        Note = EventNote(evt)
                    });
                }
            }

            // The window opens a fixed time after the rain alert, on its own timer.
            if (_tracker.RainAlertAt >= 0f && !_tracker.WindowTaskStarted &&
                _windowBridge != null && _windowBridge.WindowOpenDelay >= 0f)
            {
                _upcoming.Add(new LiveTaskTracker.Upcoming
                {
                    Name = "Window opens",
                    At = _tracker.RainAlertAt + _windowBridge.WindowOpenDelay,
                    Note = "The puddle appears shortly after"
                });
            }

            if (_tracker.KeyHintAt >= 0f)
            {
                _upcoming.Add(new LiveTaskTracker.Upcoming
                {
                    Name = "Key hint",
                    At = _tracker.KeyHintAt,
                    Note = "Only if they still need it"
                });
            }

            _upcoming.Sort((a, b) => a.At.CompareTo(b.At));
        }

        private static string EventName(SessionTimer.ScheduledEvent evt)
        {
            switch (evt.Id)
            {
                case "sms_plan_change": return "Boss's message";
                case "rain_push": return "Rain alert";
                case "neighbor_knock": return "Neighbor knocks";
                default: return string.IsNullOrEmpty(evt.DisplayName) ? evt.Id : evt.DisplayName;
            }
        }

        private string EventNote(SessionTimer.ScheduledEvent evt)
        {
            float planned = _plannedTimes[evt.Id];
            if (Mathf.Abs(planned - evt.TriggerTime) > 0.5f)
                return $"Moved, was {Clock(planned)}";

            string trigger = evt.Id == "neighbor_knock" ? "the toast is ready"
                : evt.Id == "rain_push" ? "the tablet and medicine are packed"
                : null;
            if (trigger == null) return "";

            foreach (ScheduledEventRescheduler rescheduler in _reschedulers)
            {
                if (rescheduler == null) continue;
                foreach (ScheduledEventRescheduler.Target target in rescheduler.Targets)
                {
                    if (target != null && target.EventId == evt.Id &&
                        target.Mode == ScheduledEventRescheduler.RescheduleMode.FromNow)
                        return $"Moves to {target.DelaySeconds:0} s after {trigger}";
                }
            }
            return "";
        }

        private static string Clock(float seconds)
        {
            int s = Mathf.RoundToInt(seconds);
            return $"{s / 60}:{s % 60:00}";
        }

        /// <summary>What is in the bag now and what is still missing. Stays as it was when the run ended.</summary>
        private string BagNote(ExperimentDataManager manager)
        {
            if (manager == null || !_tracker.Started) return _bagNote = null;
            if (_tracker.Ended) return _bagNote;

            IReadOnlyList<string> contents = manager.BagContents;
            _bagNote = contents.Count == 0
                ? "The bag is empty"
                : $"In the bag ({contents.Count}): {string.Join(", ", contents)}";

            int needed = manager.NeededBagItems.Count;
            if (needed > 0)
            {
                List<string> missing = manager.GetMissingBagItems();
                _bagNote += missing.Count == 0
                    ? $"\nAll {needed} needed items are in"
                    : $"\nMissing ({missing.Count} of {needed}): {string.Join(", ", missing)}";
            }
            return _bagNote;
        }

        // ------------------------------------------------------------------ //
        // Address panel in the headset
        // ------------------------------------------------------------------ //

        private void UpdatePanel()
        {
            // Once a phone has connected or a run has started the panel is finished
            // for good, so a Wi-Fi drop can't put it back in front of the participant.
            if (_tracker.Started || (_server != null && _server.IsPhoneConnected))
                _panelUntil = 0f;

            bool show = showAddressInHeadset && _server != null && _server.IsRunning &&
                        Time.realtimeSinceStartup < _panelUntil;
            if (!show)
            {
                if (_panel != null) Destroy(_panel);
                return;
            }

            if (_panel == null)
            {
                Camera head = Camera.main;
                if (head == null) return;
                BuildPanel(head.transform);
            }

            string address = Address();
            string named = NamedAddress();
            _panelText.text = address == null
                ? "Phone page\nThis headset has no Wi-Fi"
                : named == null
                    ? $"Phone page\n<size=120%>{address}</size>\nCode <b>{accessCode}</b>"
                    : $"Phone page\n<size=120%>{named}</size>\nor {address}\nCode <b>{accessCode}</b>";
        }

        private void BuildPanel(Transform head)
        {
            // World space, because a screen overlay doesn't draw in the headset.
            _panel = new GameObject("RunMonitorAddress");
            var canvas = _panel.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.sortingOrder = 1000;

            var rect = (RectTransform)_panel.transform;
            rect.SetParent(head, false);
            rect.sizeDelta = new Vector2(560f, 190f);
            rect.localScale = Vector3.one * 0.001f;
            rect.localPosition = new Vector3(0f, 0.08f, 0.8f);
            rect.localRotation = Quaternion.identity;

            var fill = new GameObject("Fill").AddComponent<Image>();
            fill.color = new Color(0f, 0f, 0f, 0.8f);
            fill.raycastTarget = false;
            Stretch(fill.rectTransform, rect);

            var text = new GameObject("Text").AddComponent<TextMeshProUGUI>();
            text.fontSize = 26f;
            text.alignment = TextAlignmentOptions.Center;
            text.color = Color.white;
            text.raycastTarget = false;
            Stretch(text.rectTransform, rect);
            _panelText = text;
        }

        private static void Stretch(RectTransform rect, Transform parent)
        {
            rect.SetParent(parent, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }
    }
}
