using System;
using System.Collections.Generic;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>
    /// Plays the positions of a player or a pup back smoothly. Samples carry the sender's clock, so an uneven network does not
    /// become uneven movement: they are shown a little late, evenly spaced as they were taken.
    /// </summary>
    internal sealed class MotionBuffer
    {
        private struct Sample
        {
            public int Stamp;
            public float Yaw, Pitch;
            public Vector3 Position;
        }

        private const float MaxDelayMs = 350f, ExtrapolateMs = 100f, RestMs = 500f;

        private readonly List<Sample> _samples = new List<Sample>();
        private readonly bool _rests;
        private int _offset;    // smallest (arrival - stamp) seen: the fastest delivery, plus the difference of the clocks
        private int _play;      // the moment in the sender's time that is on screen
        private float _fraction, _late, _spacing = 50f;
        private bool _playing;

        /// <param name="rests">The sender says nothing while nothing moves, so a gap is a rest and not a slow walk.</param>
        public MotionBuffer(bool rests = false)
        {
            _rests = rests;
            if (rests) _spacing = 200f;
        }

        public int Count { get { return _samples.Count; } }

        /// <summary>Milliseconds by which the other player is shown late.</summary>
        public float Delay { get; private set; }

        /// <summary>All times are millisecond clocks that may wrap around. False when the sample is dropped.</summary>
        public bool Add(int stamp, int now, Vector3 position, float yaw, float pitch)
        {
            if (!Finite(position.x) || !Finite(position.y) || !Finite(position.z) || !Finite(yaw) || !Finite(pitch)) return false;
            if (_samples.Count > 0)
            {
                Sample last = _samples[_samples.Count - 1];
                int step = unchecked(stamp - last.Stamp);
                if (step <= 0 && step > -5000) return false; // out of order
                // A new clock, or a teleport: there is nothing to blend.
                if (step < 0 || (last.Position - position).sqrMagnitude > 100f) _samples.Clear();
                else if (_rests && step > RestMs)
                {
                    // It stood there until just now.
                    last.Stamp = unchecked(stamp - (int)_spacing);
                    _samples.Add(last);
                }
                else _spacing += (Mathf.Min(step, _rests ? RestMs : 200f) - _spacing) * 0.1f;
            }
            int offset = unchecked(now - stamp);
            if (_samples.Count == 0)
            {
                _offset = offset;
                _late = 0f;
                _playing = false;
            }
            else
            {
                // Follows the fastest delivery down at once and up slowly, for clocks that drift and routes that get longer.
                int above = unchecked(offset - _offset);
                _offset = above < 0 ? offset : unchecked(_offset + Math.Min(above, 1));
            }
            _late = Mathf.Max(unchecked(offset - _offset), _late * 0.995f);
            _samples.Add(new Sample { Stamp = stamp, Position = position, Yaw = yaw, Pitch = pitch });
            if (_samples.Count > 64) _samples.RemoveAt(0);
            return true;
        }

        private static bool Finite(float value) { return !float.IsNaN(value) && !float.IsInfinity(value); }

        public bool Read(int now, float dtMs, float minDelaySeconds, out Vector3 position, out float yaw, out float pitch)
        {
            position = Vector3.zero;
            yaw = pitch = 0f;
            if (_samples.Count == 0) return false;
            float min = minDelaySeconds * 1000f;
            Delay = Mathf.Clamp(_spacing + _late + 10f, min, Mathf.Max(min, _rests ? RestMs + 100f : MaxDelayMs));
            int target = unchecked(now - _offset - (int)Delay);
            float error = unchecked(target - _play) - dtMs;
            if (!_playing || error > 500f || error < -500f)
            {
                _play = target;
                _fraction = 0f;
                _playing = true;
            }
            else
            {
                // Playback runs up to 10 % faster or slower to reach the wanted delay, so a change of it is not seen.
                float advance = dtMs + Mathf.Clamp(error * 0.1f, -0.1f * dtMs, 0.1f * dtMs) + _fraction;
                int whole = (int)advance;
                _fraction = advance - whole;
                _play = unchecked(_play + whole);
            }
            while (_samples.Count > 2 && unchecked(_samples[1].Stamp - _play) <= 0) _samples.RemoveAt(0);

            Sample a = _samples[0], b = _samples[_samples.Count > 1 ? 1 : 0];
            int span = unchecked(b.Stamp - a.Stamp);
            float t = 0f;
            if (span > 0)
            {
                float into = unchecked(_play - a.Stamp) + _fraction;
                // When samples run dry, go on for a moment and then stop. What rests has arrived.
                t = into <= span ? Mathf.Max(0f, into / span) : _rests ? 1f : 1f + Mathf.Min(into - span, ExtrapolateMs) / Mathf.Max(span, 40f);
            }
            position = a.Position + (b.Position - a.Position) * t;
            yaw = a.Yaw + Mathf.DeltaAngle(a.Yaw, b.Yaw) * Mathf.Min(t, 1f);
            pitch = Mathf.Lerp(a.Pitch, b.Pitch, t);
            return true;
        }
    }
}
