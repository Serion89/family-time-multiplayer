extern alias engine;
using System.Collections.Generic;
using GAT;
using UnityEngine;
using Animator = engine::UnityEngine.Animator;

namespace FamilyTimeMP
{
    /// <summary>
    /// Every player has a Wolf Mama of their own, which only they can carry, command and put to bed. The others see
    /// her as a puppet without scripts, with a tail and ears in her player's color: her position, her animation and her mood come from her owner's game.
    /// </summary>
    internal sealed class MamaSync
    {
        private const float Interval = 0.1f, Repeat = 1f, HideAfter = 6f, UpdatesPerSecond = 15f;
        private const int Angry = 1;
        private static readonly int Forward = Animator.StringToHash("forward");

        private struct State
        {
            public Vector3 Position;
            public Quaternion Rotation;
            public byte Speed, Flags, Progress; // Speed: -1..1, Progress: 0..1 of the animation
            public int Animation, Stamp;
        }

        private sealed class Puppet
        {
            public readonly MotionBuffer Motion = new MotionBuffer();
            public State Latest;
            public float ReceivedAt, PlayedAt;
            public bool Fresh;
            public GameObject Root;
            public Animator Animator;
            public MamaPaint Paint;
            public WolfMama Source; // what it was copied from; a new world has a new one
            public int Mood = -1;
            public float Speed;
        }

        private readonly Session _session;
        private readonly Dictionary<int, Puppet> _puppets = new Dictionary<int, Puppet>();
        private readonly Dictionary<int, PlayerSync.Budget> _budgets = new Dictionary<int, PlayerSync.Budget>();
        private WolfMama _own;
        private Animator _animator;
        private State _sent;
        private float _timer, _sentAt, _nextCopy, _placeAt;
        private bool _hasHome;
        private Vector3 _home, _homeForward;

        public MamaSync(Session session) { _session = session; }

        /// <summary>How many Wolf Mamas of other players are on screen.</summary>
        public int Visible
        {
            get
            {
                int count = 0;
                foreach (Puppet puppet in _puppets.Values) if (puppet.Root != null && puppet.Root.activeSelf) count++;
                return count;
            }
        }

        /// <summary>Where another player's Wolf Mama is shown, or null.</summary>
        public Transform Find(int owner)
        {
            Puppet puppet;
            return _puppets.TryGetValue(owner, out puppet) && puppet.Root != null && puppet.Root.activeSelf ? puppet.Root.transform : null;
        }

        /// <summary>Guest: the host's world was loaded, and with it the host's Wolf Mama. Ours goes back to her place.</summary>
        public void WorldLoaded() { _placeAt = Time.unscaledTime + 0.7f; }

        // ---- The local player's own ----

        public void Tick(float dt, bool inWorld)
        {
            WolfMama mama = WolfMama.ActiveInstance;
            if (inWorld && mama != null)
            {
                if (mama != _own)
                {
                    _own = mama;
                    _animator = mama.GetComponent<Animator>();
                    Unseen.KeepAnimating(_animator); // the others may be looking at her
                }
                if (_placeAt > 0f) Place(mama);
                else
                {
                    _timer += dt;
                    if (_timer >= Interval)
                    {
                        _timer = 0f;
                        SendOwn(mama);
                    }
                }
            }
            foreach (KeyValuePair<int, Puppet> pair in _puppets) Show(pair.Key, pair.Value, dt, inWorld);
        }

        private void Place(WolfMama mama)
        {
            PlayerController player = World.playerController;
            if (Time.unscaledTime < _placeAt || player == null || !player.IsPossessing) return;
            Vector3 position = _home, forward = _homeForward;
            if (!_hasHome)
            {
                // Next to the player, unless there is a wall.
                Vector3 at = player.CachedInstancePosition, side = Quaternion.Euler(0f, GameAccess.Yaw(player), 0f) * Vector3.right;
                World.HitInfo hit;
                position = World.Raycast(at + Vector3.up, side, 1.6f, out hit) ? at : at + side * 1.3f;
                if (World.heightfield != null) position.y = Mathf.Max(position.y, World.heightfield.GetWorldHeight(position.x, position.z));
                forward = -side;
            }
            if (GameAccess.PlaceMama(mama, position, forward)) _placeAt = 0f;
        }

        private void SendOwn(WolfMama mama)
        {
            if (_animator == null) return;
            RememberPlace(mama);
            Transform body = mama.transform;
            AnimatorStateInfo playing = _animator.IsInTransition(0) ? _animator.GetNextAnimatorStateInfo(0) : _animator.GetCurrentAnimatorStateInfo(0);
            State now = new State
            {
                Position = body.position,
                Rotation = body.rotation,
                Speed = (byte)Mathf.RoundToInt((Mathf.Clamp(_animator.GetFloat(Forward), -1f, 1f) + 1f) * 100f),
                Flags = (byte)(GameAccess.IsAngry(mama) ? Angry : 0),
                Animation = GameAccess.AnimationOf(playing),
                Progress = (byte)(Mathf.Repeat(playing.normalizedTime, 1f) * 255f),
                Stamp = RemotePlayer.Now
            };
            bool same = (now.Position - _sent.Position).sqrMagnitude < 0.0001f && Quaternion.Angle(now.Rotation, _sent.Rotation) < 1f
                && now.Animation == _sent.Animation && now.Flags == _sent.Flags && Mathf.Abs(now.Speed - _sent.Speed) < 4;
            if (same && Time.unscaledTime - _sentAt < Repeat) return;
            _sent = now;
            _sentAt = Time.unscaledTime;
            ByteWriter packet = Protocol.Packet(PacketType.Mama);
            if (!_session.IsHost) _session.Send(Protocol.HostId, Write(packet, now).ToArray(), true);
            else if (_session.HasGuests) _session.Broadcast(Write(packet.Int(_session.LocalId), now).ToArray(), 0, true);
        }

        // Remembers where she stands, for the next time the host's world is loaded.
        private void RememberPlace(WolfMama mama)
        {
            family.RigidTransformBridge bridge = mama.GetComponent<family.RigidTransformBridge>();
            _hasHome = bridge != null && bridge.Rigid != null && !bridge.Rigid.IsCarried && !GameAccess.MamaInBed;
            _home = mama.transform.position;
            _homeForward = mama.transform.forward;
        }

        private static ByteWriter Write(ByteWriter writer, State state)
        {
            return writer.Vector3(state.Position).CompactRotation(state.Rotation).Byte(state.Speed).Byte(state.Flags)
                .Int(state.Animation).Byte(state.Progress).Int(state.Stamp);
        }

        // ---- The others' ----

        public void Handle(int sender, ByteReader reader)
        {
            int owner = _session.IsHost ? sender : reader.Int();
            State state = new State
            {
                Position = reader.Vector3(), Rotation = reader.CompactRotation(), Speed = reader.Byte(), Flags = reader.Byte(),
                Animation = reader.Int(), Progress = reader.Byte(), Stamp = reader.Int()
            };
            if (owner == _session.LocalId || !_session.Players.ContainsKey(owner)) return;
            if (_session.IsHost)
            {
                if (!PlayerSync.Spend(_budgets, owner, UpdatesPerSecond)) return;
                _session.Broadcast(Write(Protocol.Packet(PacketType.Mama).Int(owner), state).ToArray(), owner, true);
            }
            Puppet puppet;
            if (!_puppets.TryGetValue(owner, out puppet)) _puppets[owner] = puppet = new Puppet();
            if (!puppet.Motion.Add(state.Stamp, RemotePlayer.Now, state.Position, 0f, 0f)) return;
            puppet.Latest = state;
            puppet.ReceivedAt = Time.unscaledTime;
            puppet.Fresh = true;
        }

        private void Show(int owner, Puppet puppet, float dt, bool inWorld)
        {
            WolfMama original = WolfMama.ActiveInstance;
            bool visible = inWorld && original != null && Time.unscaledTime - puppet.ReceivedAt < HideAfter;
            if (visible && (puppet.Root == null || puppet.Source != original))
            {
                if (Time.unscaledTime < _nextCopy) visible = false;
                else
                {
                    Discard(puppet);
                    PlayerInfo player;
                    if (!_session.Players.TryGetValue(owner, out player) || !Copy(puppet, original, player.Color))
                    {
                        _nextCopy = Time.unscaledTime + 5f;
                        visible = false;
                    }
                }
            }
            if (puppet.Root == null) return;
            Vector3 position;
            float yaw, pitch;
            if (!visible || !puppet.Motion.Read(RemotePlayer.Now, dt * 1000f, _session.Config.InterpolationDelay, out position, out yaw, out pitch))
            {
                if (!visible && puppet.Root.activeSelf) puppet.Root.SetActive(false);
                return; // until it is known where she is
            }
            Transform body = puppet.Root.transform;
            body.SetPositionAndRotation(position, Quaternion.Slerp(body.rotation, puppet.Latest.Rotation, 1f - Mathf.Exp(-12f * dt)));
            if (!puppet.Root.activeSelf)
            {
                body.rotation = puppet.Latest.Rotation;
                puppet.Root.SetActive(true);
            }
            Animate(puppet, dt);
        }

        private static void Animate(Puppet puppet, float dt)
        {
            Animator animator = puppet.Animator;
            State state = puppet.Latest;
            puppet.Speed = Mathf.Lerp(puppet.Speed, state.Speed / 100f - 1f, 1f - Mathf.Exp(-10f * dt));
            animator.SetFloat(Forward, puppet.Speed);
            if (puppet.Fresh)
            {
                puppet.Fresh = false;
                // Both animators follow the same transitions, so only what the other one was told to play is needed.
                AnimatorStateInfo playing = animator.IsInTransition(0) ? animator.GetNextAnimatorStateInfo(0) : animator.GetCurrentAnimatorStateInfo(0);
                if (state.Animation != 0 && GameAccess.AnimationOf(playing) != state.Animation && Time.unscaledTime - puppet.PlayedAt > 0.3f)
                {
                    puppet.PlayedAt = Time.unscaledTime;
                    animator.CrossFade(state.Animation, 0.1f, 0, state.Progress / 255f, 0f);
                }
            }
            int mood = state.Flags & Angry;
            if (mood == puppet.Mood) return;
            puppet.Mood = mood;
            foreach (SkinnedMeshRenderer face in puppet.Root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                for (int i = 0; face.sharedMesh != null && i < face.sharedMesh.blendShapeCount; i++)
                {
                    string name = face.sharedMesh.GetBlendShapeName(i);
                    face.SetBlendShapeWeight(i, mood != 0 && (name == "~" || name == "eyes_angry") ? 100f : 0f);
                }
            }
        }

        // Copies the look of the real Wolf Mama without her scripts. Below an inactive parent no script of the copy
        // runs, so WolfMama.ActiveInstance and the story stay untouched.
        private bool Copy(Puppet puppet, WolfMama original, Color color)
        {
            GameObject holder = new GameObject("FamilyTimeMP clone holder");
            holder.SetActive(false);
            try
            {
                GameObject copy = Object.Instantiate(original.gameObject, holder.transform, false);
                // Some scripts require others, so removing them can take several rounds.
                for (int round = 0; round < 6; round++)
                {
                    if (!HasScripts(copy)) break;
                    MonoBehaviour[] scripts = copy.GetComponentsInChildren<MonoBehaviour>(true);
                    for (int i = scripts.Length - 1; i >= 0; i--) if (scripts[i] != null && !(scripts[i] is AnimationSound)) Object.DestroyImmediate(scripts[i]);
                }
                puppet.Animator = copy.GetComponentInChildren<Animator>(true);
                if (puppet.Animator == null || HasScripts(copy)) return false;
                puppet.Animator.gameObject.AddComponent<MamaPuppet>().Set(_session, original);
                Unseen.KeepAnimating(puppet.Animator); // her roar scares enemies from inside an animation
                copy.name = "FamilyTimeMP Wolf Mama";
                copy.SetActive(false);
                copy.transform.SetParent(null, false);
                Object.DontDestroyOnLoad(copy);
                puppet.Root = copy;
                puppet.Paint = new MamaPaint(copy, color);
                puppet.Source = original;
                puppet.Mood = -1;
                puppet.PlayedAt = 0f;
                puppet.Fresh = true;
                return true;
            }
            finally { Object.Destroy(holder); }
        }

        // AnimationSound only plays the sounds of her animations, so it may stay.
        private static bool HasScripts(GameObject copy)
        {
            foreach (MonoBehaviour script in copy.GetComponentsInChildren<MonoBehaviour>(true)) if (!(script is AnimationSound)) return true;
            return false;
        }

        private static void Discard(Puppet puppet)
        {
            if (puppet.Root != null) Object.Destroy(puppet.Root);
            if (puppet.Paint != null) puppet.Paint.Dispose();
            puppet.Root = null;
            puppet.Paint = null;
            puppet.Animator = null;
            puppet.Source = null;
        }

        public void Remove(int owner)
        {
            Puppet puppet;
            if (_puppets.TryGetValue(owner, out puppet)) Discard(puppet);
            _puppets.Remove(owner);
            _budgets.Remove(owner);
        }

        public void Reset()
        {
            foreach (Puppet puppet in _puppets.Values) Discard(puppet);
            _puppets.Clear();
            _budgets.Clear();
            _own = null;
            _animator = null;
            _sent = default(State);
            _placeAt = 0f;
            _hasHome = false;
        }
    }
}
