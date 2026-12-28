using GAT;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>Another player's body.</summary>
    internal sealed class RemotePlayer
    {
        public const int Crouching = 1, Sprinting = 2, Carrying = 4, EmoteShift = 3;
        public const int Using = 8, Asleep = 16, Bedded = 32, MamaBedded = 64, AwakePups = 128; // in the pose byte, above the 3 bits of the tool

        public readonly PlayerInfo Info;
        public string Bubble = "";
        public float BubbleUntil;

        private readonly MotionBuffer _motion = new MotionBuffer();
        private readonly PapaModel _body;
        private int _flags, _pose;

        public RemotePlayer(PlayerInfo info)
        {
            Info = info;
            _body = new PapaModel("FamilyTimeMP player " + info.Id, info.Color);
            _body.Root.SetActive(false);
        }

        /// <summary>The millisecond clock that is sent along with positions.</summary>
        public static int Now { get { return unchecked((int)(long)(Time.unscaledTime * 1000.0)); } }

        public bool HasPosition { get { return _motion.Count > 0; } }

        public bool Visible { get { return _body.Root.activeSelf; } }

        public Vector3 Position { get { return _body.Root.transform.position; } }

        /// <summary>One of PlayerSync's emotes, 0 for none.</summary>
        public int Emote { get { return (_flags >> EmoteShift) & 7; } }

        public bool Lying { get { return (_pose & Asleep) != 0; } }

        /// <summary>Is in bed and waits for the night.</summary>
        public bool InBed { get { return (_pose & Bedded) != 0; } }

        /// <summary>This player's own Wolf Mama is in bed.</summary>
        public bool MamaInBed { get { return (_pose & MamaBedded) != 0; } }

        /// <summary>At least one of this player's pups is not in bed.</summary>
        public bool PupsAwake { get { return (_pose & AwakePups) != 0; } }

        public void Add(int stamp, Vector3 position, float yaw, float pitch, int flags, int pose)
        {
            if (!_motion.Add(stamp, Now, position, yaw, pitch)) return;
            _flags = flags;
            _pose = pose;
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
            Vector3 position;
            float yaw, pitch;
            if (!visible || !_motion.Read(Now, dt * 1000f, delay, out position, out yaw, out pitch)) return;
            Vector3 step = position - _body.Root.transform.position;
            _body.Root.transform.position = position;
            _body.Root.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            step.y = 0f;
            float speed = step.sqrMagnitude > 9f || dt <= 0f ? 0f : step.magnitude / dt;
            _body.Hold((Tool.ToolEnum)(_pose & 7));
            _body.Animate(dt, speed, pitch, (_flags & Crouching) != 0, (_flags & Carrying) != 0, speed > 0.6f ? 0 : Emote, (_pose & Using) != 0, Lying);
        }

        public void Dispose() { _body.Dispose(); }
    }
}
