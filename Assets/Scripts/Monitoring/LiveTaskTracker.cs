using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace CognitiveVR.Monitoring
{
    /// <summary>
    /// Turns the rows written to the events CSV into "waiting / doing / done" per
    /// task, for the researcher's phone page. It only listens to the data, so what
    /// the phone shows can't disagree with what is saved. Plain C#, no Unity calls.
    ///
    /// Times are t_session_s, so 0 = the participant pressed Start. Rows before
    /// Start are ignored, like everywhere else in the data.
    /// </summary>
    public sealed class LiveTaskTracker
    {
        public enum Status { Waiting, Doing, Done, Missed }

        public sealed class TaskState
        {
            public string Id;
            public string Name;
            public Status Status;
            public float StartedAt = -1f;
            public float EndedAt = -1f;
            public string Note = "";
        }

        /// <summary>Something that will happen by itself later in the run.</summary>
        public struct Upcoming
        {
            public string Name;
            public float At;
            public string Note;
        }

        private readonly List<TaskState> _tasks = new List<TaskState>();

        public IReadOnlyList<TaskState> Tasks => _tasks;
        public bool Started { get; private set; }
        public bool Ended { get; private set; }
        public float EndedAt { get; private set; }
        public string EndReason { get; private set; } = "";

        /// <summary>When the rain alert reached the phone. -1 = not yet.</summary>
        public float RainAlertAt { get; private set; } = -1f;
        public bool WindowTaskStarted { get; private set; }
        /// <summary>When the first key hint is due. -1 = no countdown running.</summary>
        public float KeyHintAt { get; private set; } = -1f;

        public LiveTaskTracker() => Reset();

        public void Reset()
        {
            _tasks.Clear();
            Add("toast", "Make toast");
            Add("lunch", "Pack the lunch box");
            Add("key", "Get the key");
            Add("boss", "Read the boss's message");
            Add("rain", "Read the rain alert");
            Add("neighbor", "Answer the neighbor");
            Add("window", "Close the window");
            Add("puddle", "Clean the puddle");
            Add("bag", "Pack everything in the bag");
            Add("exit", "Leave the house");

            Started = Ended = WindowTaskStarted = false;
            EndedAt = RainAlertAt = KeyHintAt = -1f;
            EndReason = "";
        }

        private void Add(string id, string name) => _tasks.Add(new TaskState { Id = id, Name = name });

        public TaskState Get(string id)
        {
            foreach (TaskState task in _tasks)
                if (task.Id == id) return task;
            return null;
        }

        // ------------------------------------------------------------------ //
        // Rows in
        // ------------------------------------------------------------------ //

        /// <param name="t">t_session_s of the row.</param>
        public void HandleRow(string category, string evt, string obj, float? value, string details, float t)
        {
            if (category == "session")
            {
                if (evt == "logger_start") Reset();
                else if (evt == "session_start") { Reset(); Started = true; }
                else if (evt == "session_end") End(Detail(details, "reason"), value ?? t);
                return;
            }

            if (!Started || Ended) return;

            if (category == "backpack")
            {
                if (evt == "item_in") Begin("bag", t);
                return;
            }
            if (category != "task") return;

            switch (evt)
            {
                // Toast
                case "toaster_tried_to_activate":
                case "toaster_lid":
                case "toaster_power":
                case "toast_inserted":
                    Begin("toast", t);
                    break;
                case "toaster_cooking_started":
                    Begin("toast", t, "Cooking");
                    break;
                case "toaster_state":
                    HandleToasterState(details, t);
                    break;
                case "toaster_done":
                    Finish("toast", t, Severity(Detail(details, "severity")));
                    break;

                // Lunch box
                case "box_sealed":
                    Begin("lunch", t, "Toast is in the box");
                    break;
                case "box_unsealed":
                    Note("lunch", "Box opened again");
                    break;
                case "lunchbox_in_bag":
                    if (Detail(details, "has_toast") == "1") Finish("lunch", t, "In the bag with toast");
                    else Begin("lunch", t, "In the bag without toast");
                    break;
                case "lunchbox_out_of_bag":
                    Reopen("lunch", "Taken out of the bag");
                    break;

                // Key
                case "key_first_seen":
                    Begin("key", t, "Saw the key");
                    break;
                case "key_reach_attempt":
                case "key_task_first_attempt":
                    Begin("key", t, "Trying to reach it");
                    break;
                case "key_hint_countdown_started":
                    if (float.TryParse(Detail(details, "hint_delay_s"), NumberStyles.Float, CultureInfo.InvariantCulture, out float delay))
                        KeyHintAt = t + delay;
                    break;
                case "key_hint_started":
                    KeyHintAt = -1f;
                    Note("key", "Hint showing");
                    break;
                case "key_hints_stopped":
                    KeyHintAt = -1f;
                    break;
                case "key_task_solved":
                    KeyHintAt = -1f;
                    Finish("key", t, "With the " + Detail(details, "method"));
                    break;

                // Phone messages
                case "phone_msg_arrived":
                    if (!IsBoss(obj)) RainAlertAt = t;
                    Begin(MessageTask(obj), t, "Not opened yet");
                    break;
                case "phone_msg_opened":
                    Note(MessageTask(obj), "Open now");
                    break;
                case "phone_msg_closed":
                    Note(MessageTask(obj), "Opened, not read");
                    break;
                case "phone_msg_read":
                    Finish(MessageTask(obj), t, "Read");
                    break;

                // Neighbor
                case "guide_mission_start":
                    Begin("neighbor", t, "Knocking");
                    break;
                case "guide_door_opened":
                    Begin("neighbor", t, "Door opened");
                    break;
                case "guide_ask_start":
                    Begin("neighbor", t, "Neighbor is talking");
                    break;
                case "guide_choice_shown":
                    Begin("neighbor", t, "Choosing");
                    break;
                case "guide_choice":
                    Begin("neighbor", t, Choice(details));
                    break;
                case "guide_scenario_end":
                    Finish("neighbor", t, Choice(details));
                    break;

                // Window and puddle
                case "rain_task_start":
                    WindowTaskStarted = true;
                    Begin("window", t);
                    Begin("puddle", t);
                    break;
                case "rain_task_window_grab":
                    Note("window", "Touched the window");
                    break;
                case "rain_task_window_closed":
                    Finish("window", t, "Closed");
                    break;
                case "puddle_wipe":
                    Note("puddle", "Wiping");
                    break;
                case "rain_task_puddle_cleaned":
                    Finish("puddle", t, "Clean");
                    break;

                // Bag and exit
                case "bag_task_complete":
                    Finish("bag", t, "");
                    break;
                case "exit_pre_zone_enter":
                    Begin("exit", t, "At the door");
                    break;
                case "exit_pre_zone_return":
                    Note("exit", "Went back inside");
                    break;
                case "exit_complete":
                    Finish("exit", t, "Left the house");
                    break;
            }
        }

        private void HandleToasterState(string details, float t)
        {
            // Taken out, put back and burnt: the task stays done, but say so.
            TaskState toast = Get("toast");
            if (toast.Status == Status.Done && Detail(details, "state") == "Burnt")
                toast.Note = "Cooked again: Burnt";

            switch (Detail(details, "state"))
            {
                case "Cooking": Begin("toast", t, "Cooking"); break;
                case "Ready": Begin("toast", t, "Ready, still in the toaster"); break;
                case "Overcooked": Begin("toast", t, "Well done, still in the toaster"); break;
                case "Burnt": Begin("toast", t, "Burnt, still in the toaster"); break;
                case "Done": Finish("toast", t, Severity(Detail(details, "severity"))); break;
            }
        }

        private void End(string reason, float t)
        {
            Ended = true;
            EndedAt = t;
            EndReason = reason;
            KeyHintAt = -1f;
            foreach (TaskState task in _tasks)
            {
                if (task.Status == Status.Done) continue;
                if (task.Status == Status.Doing) task.EndedAt = t;
                task.Status = Status.Missed;
            }
        }

        private void Begin(string id, float t, string note = null)
        {
            TaskState task = Get(id);
            if (task.Status == Status.Done) return;
            if (task.StartedAt < 0f) task.StartedAt = t;
            task.Status = Status.Doing;
            if (note != null) task.Note = note;
        }

        private void Finish(string id, float t, string note)
        {
            TaskState task = Get(id);
            if (task.Status == Status.Done) return;
            if (task.StartedAt < 0f) task.StartedAt = t;
            task.EndedAt = t;
            task.Status = Status.Done;
            task.Note = note;
        }

        private void Reopen(string id, string note)
        {
            TaskState task = Get(id);
            if (task.Status == Status.Waiting) return;
            task.Status = Status.Doing;
            task.EndedAt = -1f;
            task.Note = note;
        }

        /// <summary>Changes the note of a task in progress. A finished task keeps its result.</summary>
        private void Note(string id, string note)
        {
            TaskState task = Get(id);
            if (task.Status == Status.Doing) task.Note = note;
        }

        private static bool IsBoss(string obj) => obj != null && obj.StartsWith("Boss", StringComparison.Ordinal);
        private static string MessageTask(string obj) => IsBoss(obj) ? "boss" : "rain";

        private static string Choice(string details)
        {
            string choice = Detail(details, "choice");
            return choice == "agree" ? "Agreed to help" : choice == "refuse" ? "Refused to help" : "";
        }

        private static string Severity(string severity) => severity == "Overcooked" ? "Well done" : severity;

        /// <summary>Value of "key=" in a "a=1|b=2" details cell, "" if missing.</summary>
        public static string Detail(string details, string key)
        {
            if (string.IsNullOrEmpty(details)) return "";
            foreach (string part in details.Split('|'))
            {
                int eq = part.IndexOf('=');
                if (eq == key.Length && part.StartsWith(key, StringComparison.Ordinal)) return part.Substring(eq + 1);
            }
            return "";
        }

        // ------------------------------------------------------------------ //
        // JSON out
        // ------------------------------------------------------------------ //

        /// <param name="phase">tutorial | ready | running | ended</param>
        /// <param name="bagNote">Live bag contents line. Null = leave the task's own note.</param>
        public string BuildJson(string phase, string run, string participant, float elapsed, float total,
            IEnumerable<Upcoming> upcoming, string bagNote)
        {
            var sb = new StringBuilder(2048);
            sb.Append("{\"phase\":");
            MonitorJson.AppendString(sb, phase);
            sb.Append(",\"run\":");
            MonitorJson.AppendString(sb, run);
            sb.Append(",\"participant\":");
            MonitorJson.AppendString(sb, participant);
            sb.Append(",\"elapsed\":");
            MonitorJson.AppendNumber(sb, elapsed);
            sb.Append(",\"total\":");
            MonitorJson.AppendNumber(sb, total);
            sb.Append(",\"endReason\":");
            MonitorJson.AppendString(sb, EndReason);

            sb.Append(",\"tasks\":[");
            for (int i = 0; i < _tasks.Count; i++)
            {
                TaskState task = _tasks[i];
                if (i > 0) sb.Append(',');
                sb.Append("{\"name\":");
                MonitorJson.AppendString(sb, task.Name);
                sb.Append(",\"status\":");
                MonitorJson.AppendString(sb, task.Status.ToString().ToLowerInvariant());
                sb.Append(",\"start\":");
                MonitorJson.AppendNumber(sb, task.StartedAt);
                sb.Append(",\"end\":");
                MonitorJson.AppendNumber(sb, task.EndedAt);
                sb.Append(",\"note\":");
                MonitorJson.AppendString(sb, task.Id == "bag" && bagNote != null ? bagNote : task.Note);
                sb.Append('}');
            }

            sb.Append("],\"upcoming\":[");
            bool first = true;
            foreach (Upcoming item in upcoming)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append("{\"name\":");
                MonitorJson.AppendString(sb, item.Name);
                sb.Append(",\"at\":");
                MonitorJson.AppendNumber(sb, item.At);
                sb.Append(",\"note\":");
                MonitorJson.AppendString(sb, item.Note);
                sb.Append('}');
            }
            return sb.Append("]}").ToString();
        }
    }
}
