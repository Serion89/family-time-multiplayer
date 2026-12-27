using System.Collections.Generic;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>Another player's body. It is shown slightly in the past, between two known positions, so it moves smoothly.</summary>
    internal sealed class RemotePlayer
    {
        public const int Crouching = 1, Sprinting = 2, Carrying = 4;

        private struct Sample
        {
            public float Time, Yaw, Pitch;
            public Vector3 Position;
        }

        public readonly PlayerInfo Info;
        public string Bubble = "";
        public float BubbleUntil;

        private readonly List<Sample> _samples = new List<Sample>();
        private readonly PapaModel _body;
        private int _flags;

        public RemotePlayer(PlayerInfo info)
        {
            Info = info;
            _body = new PapaModel("FamilyTimeMP player " + info.Id, info.Color);
            _body.Root.SetActive(false);
        }

        public bool HasPosition { get { return _samples.Count > 0; } }

        public bool Visible { get { return _body.Root.activeSelf; } }

        public Vector3 Position { get { return _body.Root.transform.position; } }

        public void Add(Vector3 position, float yaw, float pitch, int flags)
        {
            _flags = flags;
            // After a teleport there is nothing to blend.
            if (_samples.Count > 0 && (_samples[_samples.Count - 1].Position - position).sqrMagnitude > 100f) _samples.Clear();
            _samples.Add(new Sample { Time = Time.unscaledTime, Position = position, Yaw = yaw, Pitch = pitch });
            Info.Position = position;
            Info.Yaw = yaw;
        }

        public void Say(string text, float seconds)
        {
            Bubble = text;
            BubbleUntil = Time.unscaledTime + seconds;
        }

        public void Tick(float dt, float delay, bool worldVisible)
        {
            bool visible = worldVisible && Info.IsInWorld && HasPosition;
            if (_body.Root.activeSelf != visible) _body.Root.SetActive(visible);
            float time = Time.unscaledTime - delay;
            while (_samples.Count > 2 && _samples[1].Time <= time) _samples.RemoveAt(0);
            if (!visible) return;

            Sample a = _samples[0], b = _samples[_samples.Count > 1 ? 1 : 0];
            float t = b.Time > a.Time ? Mathf.Clamp01((time - a.Time) / (b.Time - a.Time)) : 1f;
            Vector3 before = _body.Root.transform.position, position = Vector3.Lerp(a.Position, b.Position, t);
            _body.Root.transform.position = position;
            _body.Root.transform.rotation = Quaternion.Euler(0f, a.Yaw + Mathf.DeltaAngle(a.Yaw, b.Yaw) * t, 0f);
            Vector3 step = position - before;
            step.y = 0f;
            _body.Animate(dt, step.sqrMagnitude > 9f || dt <= 0f ? 0f : step.magnitude / dt, Mathf.Lerp(a.Pitch, b.Pitch, t),
                (_flags & Crouching) != 0, (_flags & Carrying) != 0);
        }

        public void Dispose() { _body.Dispose(); }
    }
}
