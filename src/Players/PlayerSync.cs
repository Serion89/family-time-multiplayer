using System.Collections.Generic;
using GAT;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>Positions of the players, their bodies and companions.</summary>
    internal sealed class PlayerSync
    {
        private readonly Session _session;
        private readonly Dictionary<int, RemotePlayer> _remotes = new Dictionary<int, RemotePlayer>();
        private readonly Dictionary<int, Companions> _companions = new Dictionary<int, Companions>();
        private readonly Dictionary<int, byte[]> _latest = new Dictionary<int, byte[]>(); // host: newest state of each player
        private readonly List<int> _scratch = new List<int>();
        private float _timer;

        public PlayerSync(Session session) { _session = session; }

        public IEnumerable<RemotePlayer> Remotes { get { return _remotes.Values; } }

        public IEnumerable<Companions> Families { get { return _companions.Values; } }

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
                _timer += dt;
                float interval = 1f / _session.Config.PlayerRate;
                if (_timer >= interval)
                {
                    _timer = Mathf.Min(_timer - interval, interval);
                    SendStates(player, me);
                }
            }
            foreach (RemotePlayer remote in _remotes.Values) remote.Tick(dt, _session.Config.InterpolationDelay, inWorld);
            TickCompanions(dt, inWorld);
        }

        private void SendStates(PlayerController player, PlayerInfo me)
        {
            int flags = (GameAccess.Crouching(player) ? RemotePlayer.Crouching : 0) | (GameAccess.Sprinting(player) ? RemotePlayer.Sprinting : 0)
                | (PlayerController.hand != null && PlayerController.hand.IsHandCarrying ? RemotePlayer.Carrying : 0);
            byte[] state = new ByteWriter().Vector3(me.Position).Float(me.Yaw).Float(GameAccess.Pitch(player)).Byte((byte)flags).ToArray();
            if (!_session.IsHost)
            {
                _session.Send(Protocol.HostId, Protocol.Packet(PacketType.PlayerState).Bytes(state, 0, state.Length).ToArray(), true);
                return;
            }
            if (!_session.HasGuests) return;
            // One packet with everybody instead of one packet per player and receiver.
            _latest[_session.LocalId] = state;
            ByteWriter all = Protocol.Packet(PacketType.PlayerState).UShort((ushort)_latest.Count);
            foreach (KeyValuePair<int, byte[]> pair in _latest) all.Int(pair.Key).Bytes(pair.Value, 0, pair.Value.Length);
            _session.Broadcast(all.ToArray(), 0, true);
            _latest.Clear();
        }

        public void Handle(PacketType type, int sender, ByteReader reader)
        {
            if (type == PacketType.FamilyCall)
            {
                int owner = _session.IsHost ? sender : reader.Int();
                Companions family;
                if (_companions.TryGetValue(owner, out family)) family.Call(Companions.RandomLine());
                if (_session.IsHost) _session.Broadcast(Protocol.Packet(PacketType.FamilyCall).Int(sender).ToArray(), sender);
                return;
            }
            if (_session.IsHost) { ReadState(sender, reader); return; }
            int count = reader.Count(25);
            for (int i = 0; i < count; i++) ReadState(reader.Int(), reader);
        }

        private void ReadState(int id, ByteReader reader)
        {
            Vector3 position = reader.Vector3();
            float yaw = reader.Float(), pitch = reader.Float();
            byte flags = reader.Byte();
            PlayerInfo info;
            if (id == _session.LocalId || !_session.Players.TryGetValue(id, out info)) return;
            RemotePlayer remote;
            if (!_remotes.TryGetValue(id, out remote)) _remotes[id] = remote = new RemotePlayer(info);
            remote.Add(position, yaw, pitch, flags);
            if (_session.IsHost)
                _latest[id] = new ByteWriter().Vector3(position).Float(yaw).Float(pitch).Byte(flags).ToArray();
        }

        public void CallMyPup()
        {
            Companions family;
            if (_companions.TryGetValue(_session.LocalId, out family)) family.Call(Companions.RandomLine());
            ByteWriter packet = Protocol.Packet(PacketType.FamilyCall);
            if (_session.IsHost) _session.Broadcast(packet.Int(_session.LocalId).ToArray());
            else _session.Send(Protocol.HostId, packet.ToArray());
        }

        private void TickCompanions(float dt, bool inWorld)
        {
            if (!_session.Config.Companions || _session.State == SessionState.Offline)
            {
                ClearCompanions();
                return;
            }
            foreach (PlayerInfo player in _session.Players.Values)
            {
                if (!player.IsInWorld || (!player.IsLocal && !HasPosition(player.Id))) continue;
                Companions family;
                if (!_companions.TryGetValue(player.Id, out family))
                {
                    if (!inWorld) continue;
                    _companions[player.Id] = family = new Companions(player);
                }
                RemotePlayer remote = Find(player.Id);
                family.Tick(dt, remote == null ? player.Position : remote.Position, player.Yaw, inWorld);
            }
        }

        private void ClearCompanions()
        {
            if (_companions.Count == 0) return;
            foreach (Companions family in _companions.Values) family.Dispose();
            _companions.Clear();
        }

        public void Remove(int id)
        {
            RemotePlayer remote;
            if (_remotes.TryGetValue(id, out remote)) remote.Dispose();
            _remotes.Remove(id);
            _latest.Remove(id);
            Companions family;
            if (_companions.TryGetValue(id, out family)) family.Dispose();
            _companions.Remove(id);
        }

        public void Reset()
        {
            _scratch.Clear();
            _scratch.AddRange(_remotes.Keys);
            for (int i = 0; i < _scratch.Count; i++) Remove(_scratch[i]);
            ClearCompanions();
            _latest.Clear();
        }
    }
}
