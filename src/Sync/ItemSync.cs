using System.Collections.Generic;
using System.Runtime.CompilerServices;
using family;
using GAT;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>
    /// Loose items: logs, stones, food, bowls. The game's own ids are physics shape ids that differ on every
    /// machine and are reused, so each item gets a network id. The host moves free items; a player who holds
    /// an item moves it. If two players grab the same item, the first to reach the host keeps it.
    /// </summary>
    internal sealed class ItemSync : SyncModule
    {
        private const int MovesPerPacket = 100;
        private const int RefreshPerTick = 8;

        private sealed class Item
        {
            public int Id;
            public RigidTransform Body;
            public int Holder;               // player id, 0 = nobody
            public Vector3 SentPosition;
            public Quaternion SentRotation;
            public Vector3 TargetPosition;   // while another player holds it
            public Quaternion TargetRotation;
        }

        // RigidTransform treats all destroyed items as equal, which would break a normal dictionary.
        internal sealed class ByReference : IEqualityComparer<RigidTransform>
        {
            public bool Equals(RigidTransform a, RigidTransform b) { return ReferenceEquals(a, b); }
            public int GetHashCode(RigidTransform item) { return RuntimeHelpers.GetHashCode(item); }
        }

        private RigidTransformManager _manager;
        private RigidTransformManager _loadingManager;
        private readonly Dictionary<int, Item> _byId = new Dictionary<int, Item>();
        private readonly Dictionary<RigidTransform, Item> _byBody = new Dictionary<RigidTransform, Item>(new ByReference());
        private readonly List<RigidTransform> _loadOrder = new List<RigidTransform>();
        private readonly List<RigidTransform> _sideEffects = new List<RigidTransform>();
        private readonly List<Item> _held = new List<Item>();
        private readonly List<Item> _moved = new List<Item>();
        private readonly List<Item> _remoteHeld = new List<Item>();
        private readonly List<RigidTransform> _carried = new List<RigidTransform>();
        private readonly ByteWriter _packet = new ByteWriter(), _relay = new ByteWriter();
        private bool _spawningFromNetwork;
        private int _nextId;
        private int _scanIndex;
        private int _refreshIndex;
        private float _timer;

        public ItemSync(Session session) : base(session) { }

        public int Count { get { return _byId.Count; } }

        // ---- Lifecycle ----

        public override void Begin()
        {
            _manager = World.rigidTransformManager;
            if (_manager == null) return;
            _manager.onRigidSpawned += OnSpawned;
            _manager.onRigidRemoved += OnRemoved;
            // The player id is in the upper bits, so ids never collide. The counter goes on after a new world
            // copy, because the copy still contains items this player made before.
            if (_nextId >> 20 != (Session.LocalId & 0x7FF)) _nextId = (Session.LocalId & 0x7FF) << 20;
            if (!Session.IsHost) return;
            for (int i = 0; i < _manager.Count; i++)
            {
                RigidTransform body;
                if (_manager.TryGetManagedRigid(i, out body)) Track(++_nextId, body);
            }
        }

        public override void End()
        {
            if ((object)_manager != null)
            {
                _manager.onRigidSpawned -= OnSpawned;
                _manager.onRigidRemoved -= OnRemoved;
            }
            _manager = null;
            _byId.Clear();
            _byBody.Clear();
            _held.Clear();
            _remoteHeld.Clear();
            _sideEffects.Clear();
            _carried.Clear();
        }

        private Item Track(int id, RigidTransform body)
        {
            Item item = new Item { Id = id, Body = body, SentPosition = body.position, SentRotation = body.rotation };
            _byId[id] = item;
            _byBody[body] = item;
            return item;
        }

        private void Untrack(Item item)
        {
            _byId.Remove(item.Id);
            _byBody.Remove(item.Body);
            _held.Remove(item);
            _remoteHeld.Remove(item);
        }

        // ---- World snapshot ----

        /// <summary>Host: the ids of all items, in the order in which the game saves them. 0 = not tracked.</summary>
        public List<int> CaptureIds()
        {
            List<int> ids = new List<int>();
            RigidTransformManager manager = World.rigidTransformManager;
            for (int i = 0; manager != null && i < manager.Count; i++)
            {
                RigidTransform body;
                Item item = null;
                if (manager.TryGetManagedRigid(i, out body)) _byBody.TryGetValue(body, out item);
                ids.Add(item == null ? 0 : item.Id);
            }
            return ids;
        }

        /// <summary>Guest: records the order in which the game creates the saved items.</summary>
        public void WatchLoading()
        {
            StopWatching();
            _loadOrder.Clear();
            _loadingManager = World.rigidTransformManager;
            if (_loadingManager != null) _loadingManager.onRigidSpawned += OnLoaded;
        }

        public void StopWatching()
        {
            if ((object)_loadingManager != null) _loadingManager.onRigidSpawned -= OnLoaded;
            _loadingManager = null;
        }

        private void OnLoaded(RigidTransform body, int prefab)
        {
            // The game empties the list before it loads the saved items.
            if (_loadingManager.Count == 1) _loadOrder.Clear();
            _loadOrder.Add(body);
        }

        /// <summary>Guest: gives the loaded items the host's ids.</summary>
        public void MapLoadedItems(List<int> ids)
        {
            StopWatching();
            for (int i = 0; i < ids.Count && i < _loadOrder.Count; i++)
            {
                if (ids[i] != 0 && _loadOrder[i].IsAlive) Track(ids[i], _loadOrder[i]);
            }
            Log.Info("Items: " + ids.Count + " from the host, " + _loadOrder.Count + " loaded, " + _byId.Count + " matched.");
            _loadOrder.Clear();
        }

        // ---- Local events ----

        private void OnSpawned(RigidTransform body, int prefab)
        {
            if (_spawningFromNetwork) return;
            if (Session.Creatures.IsEchoDrop(body.position))
            {
                _sideEffects.Add(body); // deleted at the next tick
                return;
            }
            if (Session.Applying > 0)
            {
                // A by-product of a remote change, for example items that fall out of a removed station.
                // The player who caused it sends the real ones.
                _sideEffects.Add(body);
                return;
            }
            if (!Session.IsLocalAction) return;
            Item item = Track(++_nextId, body);
            Session.SendWorld(WriteSpawn(item, prefab));
        }

        private void OnRemoved(RigidTransform body)
        {
            Item item;
            if (!_byBody.TryGetValue(body, out item)) return;
            Untrack(item);
            if (!Session.IsLocalAction) return;
            Session.Actions.Note(Actions.ItemKey(item.Id), Session.LocalId);
            Session.SendWorld(WriteRemove(item.Id));
        }

        private ByteWriter WriteRemove(int id) { return Protocol.Packet(PacketType.ItemRemove).Int(id).Int(Session.Actions.Current); }

        public void RemoveSideEffects()
        {
            if (_sideEffects.Count == 0) return;
            List<RigidTransform> extra = new List<RigidTransform>(_sideEffects);
            _sideEffects.Clear();
            for (int i = 0; i < extra.Count; i++) if (_manager != null) _manager.Delete(extra[i]);
        }

        private ByteWriter WriteSpawn(Item item, int prefab)
        {
            RigidTransform b = item.Body;
            return Protocol.Packet(PacketType.ItemSpawn).Int(item.Id).UShort((ushort)prefab)
                .Vector3(b.position).Quaternion(b.rotation).Vector3(b.LinearVelocity).Int(Session.Actions.Current);
        }

        // ---- Every frame ----

        public override void Tick(float dt)
        {
            if (_manager == null) return;
            RemoveSideEffects();
            MoveRemoteHeld(dt);
            _timer += dt;
            float interval = 1f / Session.Config.ItemRate;
            if (_timer < interval) return;
            _timer = Mathf.Min(_timer - interval, interval);
            UpdateHeld();
            if (Session.IsHost && !Session.HasGuests) return;
            CollectMoves();
            SendMoves();
        }

        // Items in another player's hands follow that player smoothly.
        private void MoveRemoteHeld(float dt)
        {
            float blend = 1f - Mathf.Exp(-14f * dt);
            for (int i = _remoteHeld.Count - 1; i >= 0; i--)
            {
                Item item = _remoteHeld[i];
                if (!item.Body.IsAlive) { _remoteHeld.RemoveAt(i); continue; }
                Vector3 position = (item.TargetPosition - item.Body.position).sqrMagnitude > 25f
                    ? item.TargetPosition : Vector3.Lerp(item.Body.position, item.TargetPosition, blend);
                item.Body.SetPosition(position);
                item.Body.SetRotation(Quaternion.Slerp(item.Body.rotation, item.TargetRotation, blend));
            }
        }

        private void UpdateHeld()
        {
            List<RigidTransform> carried = _carried;
            GameAccess.CarriedRigids(PlayerController.hand, carried);
            for (int i = 0; i < carried.Count; i++)
            {
                Item item;
                if (!_byBody.TryGetValue(carried[i], out item) || _held.Contains(item)) continue;
                if (item.Holder != 0 && item.Holder != Session.LocalId) { Drop(item); continue; }
                item.Holder = Session.LocalId;
                _held.Add(item);
                Session.SendWorld(Protocol.Packet(PacketType.ItemGrab).Int(item.Id).Int(Session.LocalId));
            }
            for (int i = _held.Count - 1; i >= 0; i--)
            {
                Item item = _held[i];
                bool still = false;
                for (int k = 0; k < carried.Count; k++) still |= ReferenceEquals(carried[k], item.Body);
                if (still) continue;
                _held.RemoveAt(i);
                item.Holder = 0;
                Session.SendWorld(WriteRelease(item));
            }
        }

        private static ByteWriter WriteRelease(Item item)
        {
            RigidTransform b = item.Body;
            return Protocol.Packet(PacketType.ItemRelease).Int(item.Id).Vector3(b.position).Quaternion(b.rotation).Vector3(b.LinearVelocity);
        }

        /// <summary>Takes an item out of the local player's hand because another player has it.</summary>
        private void Drop(Item item)
        {
            _held.Remove(item);
            HandService hand = PlayerController.hand;
            if (hand != null && hand.IsCarryingRigid(item.Body)) hand.ReleaseCarriedRigid(item.Body);
        }

        private bool NeedsSending(Item item)
        {
            return (item.Body.position - item.SentPosition).sqrMagnitude > 0.0009f
                || Quaternion.Dot(item.Body.rotation, item.SentRotation) * Quaternion.Dot(item.Body.rotation, item.SentRotation) < 0.9998f;
        }

        private void CollectMoves()
        {
            _moved.Clear();
            for (int i = 0; i < _held.Count; i++) if (_held[i].Body.IsAlive) _moved.Add(_held[i]);
            if (!Session.IsHost) return;

            int total = _manager.Count;
            // Continue where the last packet stopped, so many moving items share the bandwidth fairly.
            for (int step = 0; step < total && _moved.Count < MovesPerPacket; step++)
            {
                _scanIndex = (_scanIndex + 1) % total;
                Item item = GetByIndex(_scanIndex);
                if (item != null && item.Holder == 0 && NeedsSending(item)) _moved.Add(item);
            }
            // Repeat a few resting items, so every difference heals by itself.
            for (int step = 0; step < RefreshPerTick && step < total; step++)
            {
                _refreshIndex = (_refreshIndex + 1) % total;
                Item item = GetByIndex(_refreshIndex);
                if (item != null && item.Holder == 0) _moved.Add(item);
            }
        }

        private Item GetByIndex(int index)
        {
            RigidTransform body;
            Item item;
            return _manager.TryGetManagedRigid(index, out body) && body.IsAlive && _byBody.TryGetValue(body, out item) ? item : null;
        }

        // Moves are repeated all the time, so they are sent in short form: 18 bytes for a resting item instead of 44.
        private static void WriteMove(ByteWriter writer, int id, Vector3 position, Quaternion rotation, Vector3 velocity)
        {
            writer.Int(id).CompactPosition(position).CompactRotation(rotation).CompactVelocity(velocity);
        }

        private void SendMoves()
        {
            if (_moved.Count == 0) return;
            ByteWriter packet = _packet.Clear().Byte((byte)PacketType.ItemMoves).UShort((ushort)_moved.Count);
            for (int i = 0; i < _moved.Count; i++)
            {
                RigidTransform b = _moved[i].Body;
                WriteMove(packet, _moved[i].Id, b.position, b.rotation, b.LinearVelocity);
            }
            if (!Session.SendWorld(packet, 0, true)) return; // congested: they stay marked as moved
            for (int i = 0; i < _moved.Count; i++)
            {
                _moved[i].SentPosition = _moved[i].Body.position;
                _moved[i].SentRotation = _moved[i].Body.rotation;
            }
        }

        // ---- Network ----

        public override bool Handle(PacketType type, int sender, ByteReader reader)
        {
            switch (type)
            {
                case PacketType.ItemSpawn: ReadSpawn(sender, reader); return true;
                case PacketType.ItemRemove: ReadRemove(sender, reader); return true;
                case PacketType.ItemGrab: ReadGrab(sender, reader); return true;
                case PacketType.ItemRelease: ReadRelease(sender, reader); return true;
                case PacketType.ItemMoves: ReadMoves(sender, reader); return true;
                case PacketType.ItemGive: ReadGive(reader); return true;
                default: return false;
            }
        }

        private void ReadSpawn(int sender, ByteReader reader)
        {
            int id = reader.Int(), prefabIndex = reader.UShort();
            Vector3 position = reader.Vector3();
            Quaternion rotation = reader.Quaternion();
            Vector3 velocity = reader.Velocity();
            int number = reader.Int();
            RigidTransformDefinition prefab;
            if (_manager == null || _byId.ContainsKey(id) || !_manager.TryGetPrefab(prefabIndex, out prefab)) return;
            if (Session.IsHost && (id >> 20) != (sender & 0x7FF)) return; // guests only create ids of their own
            Actions.Record record = Session.IsHost ? Session.Actions.Get(sender, number) : null;
            if (record != null && record.Refused)
            {
                Session.Send(sender, WriteRemove(id).ToArray());
                return;
            }
            RigidTransform body;
            _spawningFromNetwork = true;
            try { body = _manager.Spawn(prefab, position, rotation); }
            finally { _spawningFromNetwork = false; }
            if (body == null) return;
            body.SetLinearVelocity(velocity);
            Item item = Track(id, body);
            if (record == null) return;
            record.Add(id);
            Session.SendWorld(WriteSpawn(item, prefabIndex), sender);
        }

        private void ReadRemove(int sender, ByteReader reader)
        {
            int id = reader.Int(), number = reader.Int();
            Item item;
            _byId.TryGetValue(id, out item);
            if (Session.IsHost)
            {
                Actions.Record record = Session.Actions.Get(sender, number);
                if (item == null)
                {
                    // Somebody else used it first, so what the guest got out of it does not count.
                    if (Session.Actions.Taken(Actions.ItemKey(id), sender)) Session.Actions.Refuse(record);
                    return;
                }
                if (item.Holder != 0 && item.Holder != sender) Session.Actions.Refuse(record);
                if (record.Refused)
                {
                    Restore(sender, item);
                    return;
                }
                Session.Actions.Note(Actions.ItemKey(id), sender);
                int prefab;
                if (_manager != null && item.Body.IsAlive && _manager.TryGetManagedPrefabIndex(item.Body, out prefab))
                    record.Add(new Actions.Used { Prefab = prefab, Position = item.Body.position, Rotation = item.Body.rotation });
                Session.SendWorld(WriteRemove(id), sender);
            }
            if (item != null) Delete(item);
        }

        private void Delete(Item item)
        {
            if (_held.Contains(item)) Drop(item);
            Untrack(item);
            if (_manager != null) _manager.Delete(item.Body);
        }

        // Host: gives a guest back an item whose removal was refused.
        private void Restore(int guest, Item item)
        {
            int prefab;
            if (_manager == null || !item.Body.IsAlive || !_manager.TryGetManagedPrefabIndex(item.Body, out prefab)) return;
            Session.Send(guest, WriteSpawn(item, prefab).ToArray());
            Session.Creatures.SendAnimal(guest, item.Body, item.Id);
            if (item.Holder != 0) Session.Send(guest, Protocol.Packet(PacketType.ItemGrab).Int(item.Id).Int(item.Holder).ToArray());
        }

        /// <summary>Host: a refused action had used this item up, so everybody gets it back, under a new id.</summary>
        public void GiveBack(Actions.Used used)
        {
            RigidTransformDefinition prefab;
            if (_manager == null || !_manager.TryGetPrefab(used.Prefab, out prefab)) return;
            RigidTransform body;
            _spawningFromNetwork = true;
            try { body = _manager.Spawn(prefab, used.Position, used.Rotation); }
            finally { _spawningFromNetwork = false; }
            if (body != null) Session.SendWorld(WriteSpawn(Track(++_nextId, body), used.Prefab));
        }

        /// <summary>Host: removes an item that a refused action had created.</summary>
        public void Undo(int id)
        {
            Item item;
            if (!_byId.TryGetValue(id, out item)) return;
            Session.Actions.Note(Actions.ItemKey(id), 0);
            Session.SendWorld(WriteRemove(id));
            Delete(item);
        }

        private void ReadGrab(int sender, ByteReader reader)
        {
            // The host may have picked it up a moment ago, before the next regular check.
            if (Session.IsHost && _manager != null) UpdateHeld();
            Item item;
            if (!_byId.TryGetValue(reader.Int(), out item)) return;
            int holder = reader.Int();
            if (Session.IsHost)
            {
                holder = sender;
                if (item.Holder != 0 && item.Holder != sender)
                {
                    // Too late. Tell the guest who has it.
                    Session.Send(sender, Protocol.Packet(PacketType.ItemGrab).Int(item.Id).Int(item.Holder).ToArray());
                    return;
                }
                Session.SendWorld(Protocol.Packet(PacketType.ItemGrab).Int(item.Id).Int(holder), sender);
            }
            if (holder == Session.LocalId) return;
            HoldRemote(item, holder);
        }

        private void HoldRemote(Item item, int holder)
        {
            Drop(item);
            item.Holder = holder;
            item.TargetPosition = item.Body.position;
            item.TargetRotation = item.Body.rotation;
            item.Body.RestoreRuntimeState(item.Body.position, item.Body.rotation, Vector3.zero, true, true);
            if (!_remoteHeld.Contains(item)) _remoteHeld.Add(item);
        }

        private void ReadRelease(int sender, ByteReader reader)
        {
            Item item;
            if (!_byId.TryGetValue(reader.Int(), out item)) return;
            Vector3 position = reader.Vector3();
            Quaternion rotation = reader.Quaternion();
            Vector3 velocity = reader.Velocity();
            if (Session.IsHost && item.Holder != sender) return;
            Free(item, position, rotation, velocity);
            if (Session.IsHost) Session.SendWorld(WriteRelease(item), sender);
        }

        private void Free(Item item, Vector3 position, Quaternion rotation, Vector3 velocity)
        {
            item.Holder = 0;
            _remoteHeld.Remove(item);
            if (item.Body.IsAlive) item.Body.RestoreRuntimeState(position, rotation, velocity, false, false);
        }

        private void ReadMoves(int sender, ByteReader reader)
        {
            int count = reader.Count(18);
            ByteWriter relay = _relay.Clear().Byte((byte)PacketType.ItemMoves).UShort(0);
            int relayed = 0;
            for (int i = 0; i < count; i++)
            {
                int id = reader.Int();
                Vector3 position = reader.CompactPosition();
                Quaternion rotation = reader.CompactRotation();
                Vector3 velocity = reader.CompactVelocity();
                Item item;
                if (!_byId.TryGetValue(id, out item) || !item.Body.IsAlive || _held.Contains(item)) continue;
                if (Session.IsHost)
                {
                    if (item.Holder != sender) continue;
                    item.TargetPosition = position;
                    item.TargetRotation = rotation;
                    WriteMove(relay, id, position, rotation, velocity);
                    relayed++;
                    continue;
                }
                if (item.Holder != 0)
                {
                    item.TargetPosition = position;
                    item.TargetRotation = rotation;
                    continue;
                }
                if (item.Body.IsCarried) continue; // a local child has it for now
                Vector3 error = position - item.Body.position;
                if (error.sqrMagnitude < 0.0025f && velocity.sqrMagnitude < 0.01f) continue;
                // Large differences snap. Small ones are absorbed over a few updates.
                item.Body.SetPosition(error.sqrMagnitude > 4f || velocity.sqrMagnitude < 0.01f ? position : item.Body.position + error * 0.5f);
                item.Body.SetRotation(rotation);
                item.Body.SetLinearVelocity(velocity);
            }
            if (relayed > 0) Session.SendWorld(relay.SetUShort(1, (ushort)relayed), sender, true);
        }

        /// <summary>The network id of an item, 0 when it has none.</summary>
        public int IdOf(RigidTransform body)
        {
            Item item;
            return _byBody.TryGetValue(body, out item) ? item.Id : 0;
        }

        /// <summary>The item with a network id, or null.</summary>
        public RigidTransform BodyOf(int id)
        {
            Item item;
            return _byId.TryGetValue(id, out item) ? item.Body : null;
        }

        // ---- Handing over ----

        /// <summary>The network id of the item in the local player's hand, 0 when there is none.</summary>
        public int IdInHand()
        {
            HandService hand = PlayerController.hand;
            RigidTransform body = hand == null ? null : hand.HandCarriedRigid;
            Item item;
            return body != null && _byBody.TryGetValue(body, out item) ? item.Id : 0;
        }

        /// <summary>The name of the tracked item next to a point, or null.</summary>
        public string NameAt(Vector3 point)
        {
            float best = 0.35f;
            string name = null;
            foreach (Item item in _byId.Values)
            {
                if (!item.Body.IsAlive) continue;
                float distance = (item.Body.position - point).sqrMagnitude;
                if (distance >= best || item.Body.Definition == null) continue;
                best = distance;
                name = item.Body.Definition.name;
            }
            return name;
        }

        /// <summary>Host: moves an item from one player's hand to another player. False when the giver does not hold it.</summary>
        public bool Give(int from, int to, int id)
        {
            if (from == Session.LocalId) UpdateHeld(); // the pickup may be newer than the last regular check
            Item item;
            if (!_byId.TryGetValue(id, out item) || item.Holder != from || !item.Body.IsAlive) return false;
            Session.SendWorld(Protocol.Packet(PacketType.ItemGive).Int(id).Int(from).Int(to));
            ApplyGive(item, from, to);
            return true;
        }

        private void ReadGive(ByteReader reader)
        {
            int id = reader.Int(), from = reader.Int(), to = reader.Int();
            Item item;
            if (!Session.IsHost && _byId.TryGetValue(id, out item) && item.Body.IsAlive) ApplyGive(item, from, to);
        }

        private void ApplyGive(Item item, int from, int to)
        {
            if (from == Session.LocalId) Drop(item);
            if (to != Session.LocalId)
            {
                HoldRemote(item, to);
                return;
            }
            _remoteHeld.Remove(item);
            item.Body.RestoreRuntimeState(item.Body.position, item.Body.rotation, Vector3.zero, false, false);
            item.Holder = to;
            if (GameAccess.TryHold(PlayerController.hand, item.Body))
            {
                if (!_held.Contains(item)) _held.Add(item);
                return;
            }
            // Hands are full: it lands in front of the feet, and everybody hears where.
            PlayerController player = World.playerController;
            if (player != null)
                Free(item, player.CachedInstancePosition + Quaternion.Euler(0f, GameAccess.Yaw(player), 0f) * new Vector3(0f, 0.6f, 0.6f),
                    item.Body.rotation, Vector3.zero);
            item.Holder = 0;
            Session.SendWorld(WriteRelease(item));
        }

        /// <summary>Host: tells a guest who just loaded the world which items are in someone's hands.</summary>
        public void SendHolders(int guest)
        {
            foreach (Item item in _byId.Values)
            {
                if (item.Holder != 0) Session.Send(guest, Protocol.Packet(PacketType.ItemGrab).Int(item.Id).Int(item.Holder).ToArray());
            }
        }

        /// <summary>Host: a player left. Whatever they held falls to the ground.</summary>
        public void ReleaseOwner(int player)
        {
            for (int i = _remoteHeld.Count - 1; i >= 0; i--)
            {
                Item item = _remoteHeld[i];
                if (item.Holder != player) continue;
                Free(item, item.Body.position, item.Body.rotation, Vector3.zero);
                Session.SendWorld(WriteRelease(item));
            }
        }
    }
}
