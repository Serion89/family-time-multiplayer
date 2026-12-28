using System.Collections.Generic;
using GAT;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>A point that a player shows to the others for a few seconds.</summary>
    internal sealed class Marker
    {
        public int Owner;
        public Vector3 Position;
        public float Until;
        public string Label = "";   // what it points at
    }

    /// <summary>Positions of the players, their bodies, emotes and markers.</summary>
    internal sealed class PlayerSync
    {
        public const int Wave = 1, Point = 2, Cheer = 3, Sit = 4, HighFive = 5, RaiseHand = 6;
        public const float MarkerSeconds = 6f;
        private const float EmoteSeconds = 2.5f, BudgetSize = 3f; // three in a row, then one per second

        private struct State
        {
            public Vector3 Position;
            public float Yaw, Pitch;
            public byte Flags, Pose;
            public int Stamp;
        }

        internal struct Budget { public float Left, At; }

        private readonly Session _session;
        private readonly Dictionary<int, RemotePlayer> _remotes = new Dictionary<int, RemotePlayer>();
        private readonly Dictionary<int, State> _latest = new Dictionary<int, State>(); // host: newest state of each player
        private readonly Dictionary<int, Marker> _markers = new Dictionary<int, Marker>(); // one per player
        private readonly Dictionary<int, Budget> _markerBudget = new Dictionary<int, Budget>(), _emoteBudget = new Dictionary<int, Budget>();
        private readonly Dictionary<int, int> _emotes = new Dictionary<int, int>(); // host: each guest's accepted emote
        private readonly List<int> _scratch = new List<int>();
        private readonly ByteWriter _packet = new ByteWriter();
        private float _timer;
        private int _emote;
        private float _emoteUntil;
        private Vector3 _emoteAt;

        public PlayerSync(Session session)
        {
            _session = session;
            Night = new NightSync(session, this);
            Mamas = new MamaSync(session);
            Social = new SocialSync(session, this);
        }

        public readonly SocialSync Social;
        public readonly NightSync Night;
        public readonly MamaSync Mamas;

        public Dictionary<int, RemotePlayer> ById { get { return _remotes; } }

        /// <summary>Players who are in bed and wait for the night, the local one included.</summary>
        public int Sleepers { get; private set; }

        public IEnumerable<RemotePlayer> Remotes { get { return _remotes.Values; } }

        public Dictionary<int, Marker>.ValueCollection Markers { get { return _markers.Values; } }

        /// <summary>The local player's emote, 0 for none.</summary>
        public int Emote { get { return _emote; } }

        public bool HasPosition(int id)
        {
            RemotePlayer remote;
            return id == _session.LocalId || (_remotes.TryGetValue(id, out remote) && remote.HasPosition);
        }

        public RemotePlayer Find(int id)
        {
            RemotePlayer remote;
            return _remotes.TryGetValue(id, out remote) ? remote : null;
        }

        public void Tick(float dt)
        {
            bool inWorld = _session.State == SessionState.InWorld && !GameAccess.IsLoading;
            PlayerController player = World.playerController;
            PlayerInfo me;
            if (inWorld && player != null && player.IsPossessing && _session.Players.TryGetValue(_session.LocalId, out me))
            {
                me.Position = player.CachedInstancePosition;
                me.Yaw = GameAccess.Yaw(player);
                // Walking off ends an emote.
                if (_emote != 0 && (Time.unscaledTime > _emoteUntil || (me.Position - _emoteAt).sqrMagnitude > 0.09f)) _emote = 0;
                _timer += dt;
                float interval = 1f / _session.Config.PlayerRate;
                if (_timer >= interval)
                {
                    _timer = Mathf.Min(_timer - interval, interval);
                    SendStates(player, me);
                }
                Social.Tick(player);
                Night.Tick(player);
            }
            foreach (RemotePlayer remote in _remotes.Values) remote.Tick(dt, _session.Config.InterpolationDelay, inWorld);
            if (inWorld) Social.Draw();
            Mamas.Tick(dt, inWorld);
            Sleepers = Night.InBed ? 1 : 0;
            foreach (KeyValuePair<int, RemotePlayer> pair in _remotes) if (pair.Value.InBed) Sleepers++;
            if (_markers.Count > 0) ExpireMarkers(inWorld);
        }

        private void SendStates(PlayerController player, PlayerInfo me)
        {
            int flags = (GameAccess.Crouching(player) ? RemotePlayer.Crouching : 0) | (GameAccess.Sprinting(player) ? RemotePlayer.Sprinting : 0)
                | (PlayerController.hand != null && PlayerController.hand.IsHandCarrying ? RemotePlayer.Carrying : 0) | (_emote << RemotePlayer.EmoteShift);
            State state = new State { Position = me.Position, Yaw = me.Yaw, Pitch = GameAccess.Pitch(player), Flags = (byte)flags, Stamp = RemotePlayer.Now,
                Pose = Social.LocalPose(player) };
            _packet.Clear().Byte((byte)PacketType.PlayerState);
            if (!_session.IsHost)
            {
                Write(_packet, state);
                _session.Send(Protocol.HostId, _packet.ToArray(), true);
                return;
            }
            if (!_session.HasGuests) return;
            // One packet with everybody instead of one packet per player and receiver.
            _latest[_session.LocalId] = state;
            _packet.UShort((ushort)_latest.Count);
            foreach (KeyValuePair<int, State> pair in _latest)
            {
                _packet.Int(pair.Key);
                Write(_packet, pair.Value);
            }
            _session.Broadcast(_packet.ToArray(), 0, true);
            _latest.Clear();
        }

        // The sender's clock travels with the state, also through the host.
        private static void Write(ByteWriter writer, State state)
        {
            writer.Vector3(state.Position).Float(state.Yaw).Float(state.Pitch).Byte(state.Flags).Byte(state.Pose).Int(state.Stamp);
        }

        public void Handle(PacketType type, int sender, ByteReader reader)
        {
            if (type == PacketType.Preview || type == PacketType.Interact || type == PacketType.Social)
            {
                Social.Handle(type, sender, reader);
                return;
            }
            if (type == PacketType.Mama)
            {
                Mamas.Handle(sender, reader);
                return;
            }
            if (type == PacketType.Marker)
            {
                ReadMarker(sender, reader);
                return;
            }
            if (_session.IsHost) { ReadState(sender, reader); return; }
            int count = reader.Count(30);
            for (int i = 0; i < count; i++) ReadState(reader.Int(), reader);
        }

        private void ReadState(int id, ByteReader reader)
        {
            State state = new State { Position = reader.Vector3(), Yaw = reader.Float(), Pitch = reader.Float(), Flags = reader.Byte(), Pose = reader.Byte(), Stamp = reader.Int() };
            PlayerInfo info;
            if (id == _session.LocalId || !_session.Players.TryGetValue(id, out info)) return;
            if (_session.IsHost) LimitEmotes(id, ref state.Flags);
            RemotePlayer remote;
            if (!_remotes.TryGetValue(id, out remote)) _remotes[id] = remote = new RemotePlayer(info);
            bool lay = remote.InBed;
            remote.Add(state.Stamp, state.Position, state.Yaw, state.Pitch, state.Flags, state.Pose);
            if (!lay && remote.InBed) _session.Notify(info.Name + " is in bed." + (Night.InBed ? "" : " The night starts when everybody is."));
            if (_session.IsHost) _latest[id] = state;
        }

        private void LimitEmotes(int id, ref byte flags)
        {
            int wanted = (flags >> RemotePlayer.EmoteShift) & 7, accepted;
            _emotes.TryGetValue(id, out accepted);
            if (wanted != accepted && (wanted == 0 || (wanted <= RaiseHand && Spend(_emoteBudget, id)))) _emotes[id] = accepted = wanted;
            flags = (byte)((flags & 7) | (accepted << RemotePlayer.EmoteShift));
        }

        /// <summary>A token bucket per player: three at once, then <paramref name="perSecond"/>.</summary>
        internal static bool Spend(Dictionary<int, Budget> budgets, int id, float perSecond = 1f)
        {
            Budget budget;
            float now = Time.unscaledTime;
            if (!budgets.TryGetValue(id, out budget)) budget = new Budget { Left = BudgetSize, At = now };
            budget.Left = Mathf.Min(BudgetSize, budget.Left + (now - budget.At) * perSecond);
            budget.At = now;
            bool enough = budget.Left >= 1f;
            if (enough) budget.Left -= 1f;
            budgets[id] = budget;
            return enough;
        }

        /// <summary>Starts an emote of the local player, or stops it when it is the running one.</summary>
        public bool StartEmote(int emote)
        {
            PlayerInfo me;
            if (!_session.Players.TryGetValue(_session.LocalId, out me)) return false;
            if (_emote == emote)
            {
                _emote = 0;
                return false;
            }
            if (!Spend(_emoteBudget, _session.LocalId)) return false;
            _emote = emote;
            _emoteAt = me.Position;
            _emoteUntil = emote == Sit ? 1e30f : Time.unscaledTime + EmoteSeconds;
            return true;
        }

        /// <summary>Starts a gesture that answers something, without the limit of the emote keys.</summary>
        public void Gesture(int emote)
        {
            PlayerInfo me;
            if (!_session.Players.TryGetValue(_session.LocalId, out me)) return;
            _emote = emote;
            _emoteAt = me.Position;
            _emoteUntil = Time.unscaledTime + 2f;
        }

        public void PlaceMarker(Vector3 position, string label = "")
        {
            if (_session.State != SessionState.InWorld || !Spend(_markerBudget, _session.LocalId)) return;
            label = Text.Clean(label, 40);
            Show(_session.LocalId, position, label);
            ByteWriter packet = Protocol.Packet(PacketType.Marker);
            if (_session.IsHost) _session.Broadcast(packet.Int(_session.LocalId).Vector3(position).String(label).ToArray());
            else _session.Send(Protocol.HostId, packet.Vector3(position).String(label).ToArray());
        }

        private void ReadMarker(int sender, ByteReader reader)
        {
            int owner = _session.IsHost ? sender : reader.Int();
            Vector3 position = reader.Vector3();
            string label = Text.Clean(reader.String(), 40);
            if (Mathf.Abs(position.x) > 5000f || Mathf.Abs(position.y) > 5000f || Mathf.Abs(position.z) > 5000f) return;
            if (!_session.Players.ContainsKey(owner) || owner == _session.LocalId) return;
            if (_session.IsHost)
            {
                if (!Spend(_markerBudget, owner)) return;
                _session.Broadcast(Protocol.Packet(PacketType.Marker).Int(owner).Vector3(position).String(label).ToArray(), owner);
            }
            Show(owner, position, label);
        }

        private void Show(int owner, Vector3 position, string label)
        {
            _markers[owner] = new Marker { Owner = owner, Position = position, Label = label, Until = Time.unscaledTime + MarkerSeconds };
        }

        private void ExpireMarkers(bool inWorld)
        {
            _scratch.Clear();
            foreach (Marker marker in _markers.Values) if (!inWorld || Time.unscaledTime > marker.Until) _scratch.Add(marker.Owner);
            for (int i = 0; i < _scratch.Count; i++) _markers.Remove(_scratch[i]);
        }

        public void Remove(int id)
        {
            RemotePlayer remote;
            if (_remotes.TryGetValue(id, out remote)) remote.Dispose();
            _remotes.Remove(id);
            _latest.Remove(id);
            _markers.Remove(id);
            _markerBudget.Remove(id);
            _emoteBudget.Remove(id);
            _emotes.Remove(id);
            Social.Remove(id);
            Mamas.Remove(id);
        }

        public void Reset()
        {
            _scratch.Clear();
            _scratch.AddRange(_remotes.Keys);
            for (int i = 0; i < _scratch.Count; i++) Remove(_scratch[i]);
            _latest.Clear();
            _markers.Clear();
            _markerBudget.Clear();
            _emoteBudget.Clear();
            _emotes.Clear();
            _emote = 0;
            Sleepers = 0;
            Social.Reset();
            Night.Reset();
            Mamas.Reset();
        }
    }
}
