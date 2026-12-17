/*
 * Copyright (c) Meta Platforms, Inc. and affiliates.
 * All rights reserved.
 *
 * Licensed under the Oculus SDK License Agreement (the "License");
 * you may not use the Oculus SDK except in compliance with the License,
 * which is provided at the time of installation or download, or which
 * otherwise accompanies this software in either electronic or hard copy form.
 *
 * You may obtain a copy of the License at
 *
 * https://developer.oculus.com/licenses/oculussdk/
 *
 * Unless required by applicable law or agreed to in writing, the Oculus SDK
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using CognitiveVR.Core;
using UnityEngine;
using UnityEngine.Events;

namespace Oculus.Interaction.Samples
{
    public class RespawnOnDropScene : MonoBehaviour
    {
        /// <summary>
        /// Respawn will happen when the transform moves below this World Y position.
        /// </summary>
        [SerializeField]
        [Tooltip("Respawn will happen when the transform moves below this World Y position.")]
        private float _yThresholdForRespawn;

        /// <summary>
        /// UnityEvent triggered when a respawn occurs.
        /// </summary>
        [SerializeField]
        [Tooltip("UnityEvent triggered when a respawn occurs.")]
        private UnityEvent _whenRespawned = new UnityEvent();

        /// <summary>
        /// If the transform has an associated rigidbody, make it kinematic during this
        /// number of frames after a respawn, in order to avoid ghost collisions.
        /// </summary>
        [SerializeField]
        [Tooltip("If the transform has an associated rigidbody, make it kinematic during this number of frames after a respawn, in order to avoid ghost collisions.")]
        private int _sleepFrames = 0;

        public UnityEvent WhenRespawned => _whenRespawned;

        // cached starting transform
        private Vector3 _initialPosition;
        private Quaternion _initialRotation;
        private Vector3 _initialScale;

#pragma warning disable CS0618 // Type or member is obsolete
        private TwoGrabFreeTransformer[] _freeTransformers;
#pragma warning restore CS0618 // Type or member is obsolete
        private Rigidbody _rigidBody;
        private int _sleepCountDown;

        // Wall check (OutOfBoundsVolume, e.g. wallOutBoundry). Objects that also have
        // a RespawnableObject are left to it.
        private const float WallCheckInterval = 0.25f;
        private Transform _initialParent;
        private Grabbable _grabbable;
        private bool _checkWalls;
        private float _nextWallCheckAt;

        protected virtual void Start()
        {
            _initialParent = transform.parent;
            _grabbable = GetComponentInChildren<Grabbable>();

            // Something that starts behind the wall has nowhere better to return to.
            _checkWalls = GetComponent<RespawnableObject>() == null &&
                          !OutOfBoundsVolume.IsInsideAnyVolume(transform.position, out _);
        }

        protected virtual void OnEnable()
        {
            _initialPosition = transform.position;
            _initialRotation = transform.rotation;
            _initialScale = transform.localScale;
#pragma warning disable CS0618 // Type or member is obsolete
            _freeTransformers = GetComponents<TwoGrabFreeTransformer>();
#pragma warning restore CS0618 // Type or member is obsolete
            _rigidBody = GetComponent<Rigidbody>();
        }

        protected virtual void Update()
        {
            if (transform.position.y < _yThresholdForRespawn)
            {
                Respawn();
                return;
            }

            if (!_checkWalls || Time.time < _nextWallCheckAt) return;
            _nextWallCheckAt = Time.time + WallCheckInterval;

            // Never out of a hand, and never out of the bag or the lunch box: those
            // carry the object as their child and come back with it.
            if (transform.parent != _initialParent) return;
            if (_grabbable != null && _grabbable.SelectingPointsCount > 0) return;

            if (OutOfBoundsVolume.IsInsideAnyVolume(transform.position, out _))
                Respawn();
        }

        protected virtual void FixedUpdate()
        {
            if (_sleepCountDown > 0)
            {
                if (--_sleepCountDown == 0)
                {
                    _rigidBody.isKinematic = false;
                }
            }
        }

        /// <summary>
        /// Makes the current pose the respawn pose (e.g. after a script moved the
        /// object to its real starting place, like the key after shelf calibration).
        /// </summary>
        public void CaptureCurrentPose()
        {
            _initialPosition = transform.position;
            _initialRotation = transform.rotation;
            _initialScale = transform.localScale;
        }

        public void Respawn()
        {
            transform.position = _initialPosition;
            transform.rotation = _initialRotation;
            transform.localScale = _initialScale;

            if (_rigidBody)
            {
#pragma warning disable CS0618 // Type or member is obsolete
                _rigidBody.velocity = Vector3.zero;
#pragma warning restore CS0618 // Type or member is obsolete
                _rigidBody.angularVelocity = Vector3.zero;

                if (!_rigidBody.isKinematic && _sleepFrames > 0)
                {
                    _sleepCountDown = _sleepFrames;
                    _rigidBody.isKinematic = true;
                }
            }

            foreach (var freeTransformer in _freeTransformers)
            {
                freeTransformer.MarkAsBaseScale();
            }

            _whenRespawned.Invoke();
        }
    }
}
