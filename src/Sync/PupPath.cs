using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>
    /// Walks a friend's pup along the way it took in its owner's game. The positions come a few times a second; here
    /// they become an even walk, a moment late. A pup that rests is left to the game. Needs no running game.
    /// </summary>
    internal sealed class PupPath
    {
        private const float MinDelay = 0.1f;
        private const float SmoothSeconds = 0.12f;  // rounds the corners between two positions
        private const float Drift = 0.3f;           // how far a resting pup may be pushed around before it walks back
        private const float Teleport = 3f;
        private const float RestSeconds = 0.25f;

        private MotionBuffer _motion;
        private int _sender;
        private float _still;
        private bool _moves;

        /// <summary>Where the owner's game had it, a moment ago.</summary>
        public Vector3 Played { get; private set; }

        public float PlayedYaw { get; private set; }

        public bool IsPlaying { get; private set; }

        /// <summary>Where it is drawn, while <see cref="IsFollowing"/>.</summary>
        public Vector3 Shown { get; private set; }

        public Vector3 Speed { get; private set; }

        public float Yaw { get; private set; }

        public bool IsFollowing { get; private set; }

        /// <summary>A position from another player. Every sender has a clock of its own.</summary>
        public void Add(int sender, int stamp, int now, Vector3 position, float yaw)
        {
            if (_motion == null || sender != _sender) _motion = new MotionBuffer(true);
            _sender = sender;
            _motion.Add(stamp, now, position, yaw, 0f);
        }

        /// <summary>Every frame, also when the pup is not drawn from here: the host passes these positions on.</summary>
        public void Play(int now, float dt)
        {
            Vector3 position;
            float yaw, pitch;
            if (_motion == null || !_motion.Read(now, dt * 1000f, MinDelay, out position, out yaw, out pitch)) return;
            _moves = IsPlaying && (position - Played).sqrMagnitude > 1e-8f;
            Played = position;
            PlayedYaw = yaw;
            IsPlaying = true;
        }

        /// <summary>
        /// The next step from where the pup is. False when the game may keep it: it rests, and close enough.
        /// </summary>
        public bool Follow(float dt, Vector3 position, float yaw)
        {
            if (!IsPlaying) return false;
            if (!IsFollowing)
            {
                if (!_moves && (position - Played).sqrMagnitude < Drift * Drift) return false;
                IsFollowing = true;
                Shown = position;
                Yaw = yaw;
                Speed = Vector3.zero;
                _still = 0f;
            }
            Vector3 behind = Shown - Played;
            if (behind.sqrMagnitude > Teleport * Teleport)
            {
                Shown = Played;
                Yaw = PlayedYaw;
                Speed = Vector3.zero;
            }
            else if (dt > 0f)
            {
                // A critically damped spring: no jumps in the speed and no swinging past the goal.
                float stiffness = 2f / SmoothSeconds, x = stiffness * dt, decay = 1f / (1f + x + 0.48f * x * x + 0.235f * x * x * x);
                Vector3 pull = (Speed + behind * stiffness) * dt;
                Speed = (Speed - pull * stiffness) * decay;
                Shown = Played + (behind + pull) * decay;
                Yaw += Mathf.DeltaAngle(Yaw, PlayedYaw) * (1f - Mathf.Exp(-12f * dt));
            }
            bool arrived = !_moves && (Shown - Played).sqrMagnitude < 0.0004f && Speed.sqrMagnitude < 0.0025f;
            _still = arrived ? _still + dt : 0f;
            if (_still > RestSeconds) Stop();
            return true;
        }

        /// <summary>The game moves the pup again.</summary>
        public void Stop()
        {
            IsFollowing = false;
            Speed = Vector3.zero;
        }
    }
}
