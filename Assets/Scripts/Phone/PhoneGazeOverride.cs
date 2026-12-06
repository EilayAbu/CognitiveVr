using UnityEngine;

namespace CognitiveVR.Phone
{
    /// <summary>
    /// Head-direction read detection for the phone, used by
    /// <see cref="PhoneSessionEventBridge"/> in place of the gaze ray.
    ///
    /// The gaze ray rarely lands on the phone: people look down at it with
    /// their eyes, so the head's centre ray hits the desk or the laptop behind
    /// it. Here the player is "watching" the phone while it is within
    /// <see cref="_maxAngleDegrees"/> of where the head points and within
    /// <see cref="_maxDistance"/> of the head. The bridge counts a message as
    /// read after <see cref="ReadThresholdSeconds"/> of watching while it is
    /// open, and logs the head tilt.
    ///
    /// Put it on the phone (any object that moves with it). Disable the
    /// component to fall back to the gaze ray.
    /// </summary>
    [DisallowMultipleComponent]
    public class PhoneGazeOverride : MonoBehaviour
    {
        [Tooltip("Head transform. Empty = Camera.main.")]
        [SerializeField] private Transform _head;

        [Tooltip("Point on the phone the head must point at, e.g. the screen. Empty = this transform.")]
        [SerializeField] private Transform _screenPoint;

        [Tooltip("The phone counts as watched within this many degrees of the head's forward direction.")]
        [SerializeField, Range(1f, 90f)] private float _maxAngleDegrees = 30f;

        [Tooltip("The phone counts as watched within this distance (m) of the head.")]
        [SerializeField, Min(0.05f)] private float _maxDistance = 1f;

        [Tooltip("Seconds of watching while a message is open before it counts as read.")]
        [SerializeField, Min(0f)] private float _readThresholdSeconds = 1f;

        /// <summary>Seconds of watching while a message is open before it counts as read.</summary>
        public float ReadThresholdSeconds => _readThresholdSeconds;
        public float MaxAngleDegrees => _maxAngleDegrees;
        public float MaxDistance => _maxDistance;

        /// <summary>Result of the last <see cref="Sample"/>.</summary>
        public bool IsWatching { get; private set; }

        /// <summary>Head pitch at the last sample, in degrees. Positive = looking down.</summary>
        public float HeadPitchDegrees { get; private set; }

        /// <summary>Angle between the head's forward and the phone at the last sample, in degrees.</summary>
        public float AngleDegrees { get; private set; }

        /// <summary>Head-to-phone distance at the last sample, in metres.</summary>
        public float DistanceMeters { get; private set; }

        /// <summary>
        /// Measures where the head points relative to the phone right now and
        /// returns <see cref="IsWatching"/>. Call once per frame.
        /// </summary>
        public bool Sample()
        {
            IsWatching = false;

            Transform head = ResolveHead();
            if (head == null || !isActiveAndEnabled) return false;

            Vector3 toPhone = (_screenPoint != null ? _screenPoint.position : transform.position) - head.position;
            DistanceMeters = toPhone.magnitude;
            AngleDegrees = DistanceMeters > 1e-4f ? Vector3.Angle(head.forward, toPhone) : 0f;
            HeadPitchDegrees = Mathf.DeltaAngle(0f, head.eulerAngles.x);

            IsWatching = DistanceMeters <= _maxDistance && AngleDegrees <= _maxAngleDegrees;
            return IsWatching;
        }

        private Transform ResolveHead()
        {
            if (_head == null && Camera.main != null) _head = Camera.main.transform;
            return _head;
        }
    }
}
