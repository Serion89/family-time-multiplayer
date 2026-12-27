using System.Collections.Generic;
using GAT;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace FamilyTimeMP
{
    /// <summary>
    /// The pups of the family. Every machine simulates them on its GPU. The host's result is the truth, and the
    /// others pull their copies towards it. A guest who carries or commands pups controls those until it lets go.
    /// Wild animals are not synced: every machine spawns its own around its player.
    /// </summary>
    internal sealed class CreatureSync : SyncModule
    {
        private const int EntryBytes = 12;
        private const int EntriesPerPacket = 400;
        private const int FixesPerFrame = 64;
        private const float ClaimSeconds = 1.5f;
        private const float WorldOffset = 2048f;

        private sealed class Pup
        {
            public ushort Id;                // the host's handle
            public ushort Handle;            // the handle on this machine
            public Vector3 Position;         // last known local position
            public float Yaw;
            public bool Seen;                // Position is valid
            public int Controller;           // host: guest that controls it, 0 = host
            public float ControlUntil;
            public bool HasTarget;
            public Vector3 Target;
            public float TargetYaw;
            public float TargetTime;
            public bool TargetCarried;
            public bool Pinned;              // held in place by us because a remote player carries it
        }

        private GAT.GAT _gat;
        private GATUtilities _utilities;
        private GATNames _names;
        private int _template = -1;
        private readonly Dictionary<ushort, Pup> _byId = new Dictionary<ushort, Pup>();
        private readonly Dictionary<ushort, Pup> _byHandle = new Dictionary<ushort, Pup>();
        private readonly HashSet<ushort> _removedHandles = new HashSet<ushort>(); // deleted while stored out of view
        private readonly Dictionary<ushort, float> _unknownSince = new Dictionary<ushort, float>();
        private readonly Dictionary<ushort, int> _expectedHunger = new Dictionary<ushort, int>();
        private readonly HashSet<ushort> _carried = new HashSet<ushort>();
        private readonly List<Pup> _outgoing = new List<Pup>();
        private readonly List<Pup> _all = new List<Pup>();
        private bool _reading;
        private float _timer;
        private int _generation;
        private int _sendIndex;
        private int _fixIndex;

        public CreatureSync(Session session) : base(session) { }

        public int Count { get { return _byId.Count; } }

        /// <summary>Average distance between the copies here and the host's pups. For diagnostics.</summary>
        public float AverageError()
        {
            float sum = 0f;
            int count = 0;
            foreach (Pup pup in _byId.Values)
            {
                if (!pup.Seen || !pup.HasTarget) continue;
                sum += Vector3.Distance(pup.Position, pup.Target);
                count++;
            }
            return count == 0 ? 0f : sum / count;
        }

        // ---- Lifecycle ----

        public override void Begin()
        {
            _gat = World.gat;
            _utilities = World.gatUtilities;
            _names = World.gatNames;
            _template = World.commandOwnershipService == null ? -1 : World.commandOwnershipService.WorkerTemplateIndex;
            if (_gat == null || _template < 0) { _gat = null; return; }
            _gat.onHandleDeleted += OnDeleted;
            if (_utilities != null) _utilities.onHungerChanged += OnHunger;
            if (_names != null) _names.onNameChanged += OnName;
            if (!Session.IsHost) return;
            foreach (ushort handle in AllHandles()) Add(handle, handle);
        }

        public override void End()
        {
            if ((object)_gat != null) _gat.onHandleDeleted -= OnDeleted;
            if ((object)_utilities != null) _utilities.onHungerChanged -= OnHunger;
            if ((object)_names != null) _names.onNameChanged -= OnName;
            _gat = null;
            _utilities = null;
            _names = null;
            _generation++;
            _reading = false;
            _byId.Clear();
            _byHandle.Clear();
            _removedHandles.Clear();
            _unknownSince.Clear();
            _expectedHunger.Clear();
            _all.Clear();
        }

        private HashSet<ushort> AllHandles()
        {
            HashSet<ushort> result = new HashSet<ushort>();
            Handle[] active = _gat.GetAllHandlesByTemplate(_template);
            for (int i = 0; i < active.Length; i++) result.Add(active[i].stableIndex);
            GameAccess.GetStoredCreatures(_template, result);
            return result;
        }

        private Pup Add(ushort id, ushort handle)
        {
            Pup pup = new Pup { Id = id, Handle = handle };
            _byId[id] = pup;
            _byHandle[handle] = pup;
            _all.Add(pup);
            _unknownSince.Remove(handle);
            return pup;
        }

        private void Forget(Pup pup)
        {
            _byId.Remove(pup.Id);
            _byHandle.Remove(pup.Handle);
            _all.Remove(pup);
        }

        /// <summary>Host: every pup in the world. The handles are part of the save, so guests get the same ones.</summary>
        public List<int> CaptureIds()
        {
            List<int> ids = new List<int>();
            if (_gat != null) foreach (ushort handle in AllHandles()) ids.Add(handle);
            return ids;
        }

        public void MapLoadedCreatures(List<int> ids)
        {
            if (_gat == null) return;
            for (int i = 0; i < ids.Count; i++) Add((ushort)ids[i], (ushort)ids[i]);
            Log.Info("Pups: " + ids.Count + " from the host.");
        }

        private static Handle ToHandle(ushort index) { return new Handle { stableIndex = index }; }

        // ---- Local events ----

        private void OnDeleted(Handle handle, DeletionReason reason)
        {
            if (reason == DeletionReason.CHUNK_CULL) return; // only stored away
            Pup pup;
            if (!_byHandle.TryGetValue(handle.stableIndex, out pup)) return;
            // The game applies deletions later, so ours are forgotten before this event arrives.
            Forget(pup);
            if (Session.IsLocalAction) Session.SendWorld(Protocol.Packet(PacketType.CreatureRemove).UShort(pup.Id));
        }

        private void OnHunger(GATUtilities.InfoDeltaResult result)
        {
            Pup pup;
            ushort handle = result.targetHandle.stableIndex;
            if (!_byHandle.TryGetValue(handle, out pup)) return;
            int expected;
            if (_expectedHunger.TryGetValue(handle, out expected))
            {
                if (expected > 1) _expectedHunger[handle] = expected - 1;
                else _expectedHunger.Remove(handle);
                return;
            }
            if (Session.IsLocalAction)
                Session.SendWorld(Protocol.Packet(PacketType.CreatureHunger).UShort(pup.Id).UShort((ushort)result.effectiveDelta));
        }

        private void OnName(Handle handle)
        {
            Pup pup;
            if (!Session.IsLocalAction || !_byHandle.TryGetValue(handle.stableIndex, out pup)) return;
            string name;
            _names.TryGetName(handle, out name);
            Session.SendWorld(Protocol.Packet(PacketType.CreatureName).UShort(pup.Id).String(name ?? ""));
        }

        // ---- Every frame ----

        public override void Tick(float dt)
        {
            if (_gat == null) return;
            if (Session.IsHost && !Session.HasGuests) return;
            ApplyTargets(dt);
            _timer += dt;
            if (_timer < 1f / Session.Config.CreatureRate || _reading) return;
            _timer = 0f;
            ReadPositions();
        }

        private void ReadPositions()
        {
            Handle[] handles = _gat.GetAllHandlesByTemplate(_template);
            ComputeBuffer matrices = _gat.GetInstanceMatricesBuffer();
            if (handles.Length == 0 || matrices == null) { Exchange(); return; }
            int start = _gat.HandleToPhysical(handles[0]);
            if (start + handles.Length > matrices.count) return;
            int generation = _generation;
            _reading = true;
            AsyncGPUReadback.Request(matrices, handles.Length * 64, start * 64, delegate (AsyncGPUReadbackRequest request)
            {
                if (generation != _generation) return;
                _reading = false;
                if (request.hasError || GameAccess.IsLoading) return;
                NativeArray<Matrix4x4> data = request.GetData<Matrix4x4>();
                float now = Time.unscaledTime;
                for (int i = 0; i < data.Length; i++)
                {
                    Matrix4x4 m = data[i];
                    // The game keeps the handle in the unused corner of the matrix.
                    ushort handle = (ushort)Mathf.RoundToInt(m.m33);
                    Pup pup;
                    if (_byHandle.TryGetValue(handle, out pup))
                    {
                        pup.Position = new Vector3(m.m03, m.m13, m.m23);
                        pup.Yaw = Mathf.Atan2(m.m02, m.m22) * 57.29578f;
                        pup.Seen = true;
                    }
                    else FoundUnknown(handle, new Vector3(m.m03, m.m13, m.m23), now);
                }
                Exchange();
            });
        }

        // A pup that appeared without the network: born, bought or built on this machine.
        private void FoundUnknown(ushort handle, Vector3 position, float now)
        {
            if (!_gat.IsHandleValid(ToHandle(handle)) || _gat.GetTemplateIndexFromHandle(ToHandle(handle)) != _template) return;
            if (_removedHandles.Remove(handle)) { _gat.DeleteInstance(ToHandle(handle)); return; }
            if (Session.IsHost) { Add(handle, handle); return; }
            float since;
            if (!_unknownSince.TryGetValue(handle, out since)) _unknownSince[handle] = now;
            else if (now - since > 1f)
            {
                _unknownSince[handle] = now + 10f; // ask again only if the answer is lost
                Session.SendWorld(Protocol.Packet(PacketType.CreatureCreated).UShort(handle).Vector3(position));
            }
        }

        /// <summary>The local player carries this pup or gave it an order.</summary>
        private bool IsControlledHere(Pup pup)
        {
            if (_carried.Contains(pup.Handle)) return true;
            CommandOwnershipService commands = World.commandOwnershipService;
            return commands != null && _gat.IsHandleValid(ToHandle(pup.Handle)) && commands.IsCommandReserved(ToHandle(pup.Handle));
        }

        private void Exchange()
        {
            _carried.Clear();
            if (PlayerController.hand != null)
            {
                List<Handle> carried = PlayerController.hand.CollectAllCarriedHandles();
                for (int i = 0; i < carried.Count; i++) _carried.Add(carried[i].stableIndex);
            }
            _outgoing.Clear();
            int total = _all.Count;
            for (int step = 0; step < total && _outgoing.Count < EntriesPerPacket; step++)
            {
                _sendIndex = (_sendIndex + 1) % total;
                Pup pup = _all[_sendIndex];
                if (!pup.Seen) continue;
                if (Session.IsHost || IsControlledHere(pup)) _outgoing.Add(pup);
            }
            if (_outgoing.Count == 0) return;
            ByteWriter packet = Protocol.Packet(PacketType.CreatureStates).UShort((ushort)_outgoing.Count);
            for (int i = 0; i < _outgoing.Count; i++)
            {
                Pup pup = _outgoing[i];
                bool remote = Session.IsHost && IsControlledByGuest(pup);
                Vector3 p = remote ? pup.Target : pup.Position;
                bool carriedNow = remote ? pup.TargetCarried : _carried.Contains(pup.Handle);
                packet.UShort(pup.Id)
                    .UShort(Quantize((p.x + WorldOffset) * 16f)).UShort(Quantize(p.y * 128f)).UShort(Quantize((p.z + WorldOffset) * 16f))
                    .Byte((byte)(int)(Mathf.Repeat(remote ? pup.TargetYaw : pup.Yaw, 360f) / 360f * 256f))
                    .Bool(carriedNow)
                    .UShort((ushort)(remote ? pup.Controller : Session.IsHost && IsControlledHere(pup) ? Protocol.HostId : 0));
            }
            Session.SendWorld(packet, 0, true);
        }

        private static ushort Quantize(float value) { return (ushort)Mathf.Clamp(Mathf.RoundToInt(value), 0, 65535); }

        private static bool IsControlledByGuest(Pup pup) { return pup.Controller != 0 && Time.unscaledTime < pup.ControlUntil; }

        private void ApplyTargets(float dt)
        {
            int total = _all.Count, fixes = 0;
            float now = Time.unscaledTime;
            for (int step = 0; step < total && fixes < FixesPerFrame; step++)
            {
                _fixIndex = (_fixIndex + 1) % total;
                Pup pup = _all[_fixIndex];
                bool active = pup.HasTarget && now - pup.TargetTime < ClaimSeconds;
                Handle handle = ToHandle(pup.Handle);
                if (pup.Pinned && !(active && pup.TargetCarried))
                {
                    // Put down: give it back to the simulation.
                    pup.Pinned = false;
                    if (_gat.IsHandleValid(handle)) SetPose(handle, pup.Position, pup.Yaw, true);
                    fixes++;
                    continue;
                }
                if (!active || !_gat.IsHandleValid(handle) || _carried.Contains(pup.Handle)) continue;
                if (pup.TargetCarried)
                {
                    pup.Pinned = true;
                    pup.Position = Vector3.Lerp(pup.Position, pup.Target, 1f - Mathf.Exp(-12f * dt));
                    pup.Yaw = pup.TargetYaw;
                    SetPose(handle, pup.Position, pup.Yaw, false);
                    fixes++;
                    continue;
                }
                if (!pup.Seen) continue;
                float error = (pup.Target - pup.Position).magnitude;
                if (error < 0.4f) continue;
                pup.Seen = false; // wait for the next read before correcting again
                SetPose(handle, error > 3f ? pup.Target : Vector3.Lerp(pup.Position, pup.Target, 0.5f), pup.TargetYaw, true);
                fixes++;
            }
        }

        private void SetPose(Handle handle, Vector3 position, float yaw, bool simulate)
        {
            _gat.SetInstanceMatrix(handle, Matrix4x4.TRS(position, Quaternion.Euler(0f, yaw, 0f), Vector3.one), simulate, simulate, simulate);
        }

        // ---- Network ----

        public override bool Handle(PacketType type, int sender, ByteReader reader)
        {
            switch (type)
            {
                case PacketType.CreatureStates: ReadStates(sender, reader); return true;
                case PacketType.CreatureRemove: ReadRemove(sender, reader); return true;
                case PacketType.CreatureHunger: ReadHunger(sender, reader); return true;
                case PacketType.CreatureName: ReadName(sender, reader); return true;
                case PacketType.CreatureCreated: ReadCreated(sender, reader); return true;
                case PacketType.CreatureMapped: ReadMapped(reader); return true;
                default: return false;
            }
        }

        private void ReadStates(int sender, ByteReader reader)
        {
            int count = reader.Count(EntryBytes);
            float now = Time.unscaledTime;
            for (int i = 0; i < count; i++)
            {
                ushort id = reader.UShort();
                Vector3 position = new Vector3(reader.UShort() / 16f - WorldOffset, reader.UShort() / 128f, reader.UShort() / 16f - WorldOffset);
                float yaw = reader.Byte() * 360f / 256f;
                bool carried = reader.Bool();
                int controller = reader.UShort();
                if (_gat == null) continue;
                Pup pup;
                if (!_byId.TryGetValue(id, out pup))
                {
                    if (!Session.IsHost) CreateCopy(id, position, yaw);
                    continue;
                }
                if (Session.IsHost)
                {
                    // The host's own orders win, then the guest who came first.
                    if (IsControlledHere(pup) || (IsControlledByGuest(pup) && pup.Controller != sender)) continue;
                    pup.Controller = sender;
                    pup.ControlUntil = now + ClaimSeconds;
                }
                else if (controller == Session.LocalId || (controller == 0 && IsControlledHere(pup)))
                {
                    pup.HasTarget = false;
                    continue;
                }
                else if (_carried.Contains(pup.Handle) && PlayerController.hand != null)
                {
                    PlayerController.hand.ReleaseCarriedGAT(ToHandle(pup.Handle)); // someone else has it
                    _carried.Remove(pup.Handle);
                }
                pup.HasTarget = true;
                pup.Target = position;
                pup.TargetYaw = yaw;
                pup.TargetCarried = carried;
                pup.TargetTime = now;
            }
        }

        private void CreateCopy(ushort id, Vector3 position, float yaw)
        {
            Handle handle = _gat.CreateInstance(Matrix4x4.TRS(position, Quaternion.Euler(0f, yaw, 0f), Vector3.one), _template, null);
            Add(id, handle.stableIndex);
        }

        private void Delete(Pup pup)
        {
            Handle handle = ToHandle(pup.Handle);
            Forget(pup); // first, so that our own event is not sent
            if (_gat.IsHandleValid(handle)) _gat.DeleteInstance(handle);
            else _removedHandles.Add(pup.Handle);
        }

        private void ReadRemove(int sender, ByteReader reader)
        {
            ushort id = reader.UShort();
            Pup pup;
            if (_gat == null || !_byId.TryGetValue(id, out pup)) return;
            Delete(pup);
            if (Session.IsHost) Session.SendWorld(Protocol.Packet(PacketType.CreatureRemove).UShort(id), sender);
        }

        private void ReadHunger(int sender, ByteReader reader)
        {
            ushort id = reader.UShort();
            short delta = (short)reader.UShort();
            Pup pup;
            if (_utilities == null || !_byId.TryGetValue(id, out pup)) return;
            if (Session.IsHost) Session.SendWorld(Protocol.Packet(PacketType.CreatureHunger).UShort(id).UShort((ushort)delta), sender);
            ushort handle = pup.Handle;
            int generation = _generation;
            int expected;
            _expectedHunger.TryGetValue(handle, out expected);
            _expectedHunger[handle] = expected + 1;
            _utilities.ApplyHungerDelta(ToHandle(handle), delta, delegate (GATUtilities.InfoDeltaResult result)
            {
                // Without a change there is no event to swallow.
                if (generation != _generation || result.effectiveDelta != 0 || !_expectedHunger.TryGetValue(handle, out expected)) return;
                if (expected > 1) _expectedHunger[handle] = expected - 1;
                else _expectedHunger.Remove(handle);
            });
        }

        private void ReadName(int sender, ByteReader reader)
        {
            ushort id = reader.UShort();
            string name = Text.Clean(reader.String(), 40);
            Pup pup;
            if (_names == null || !_byId.TryGetValue(id, out pup)) return;
            _names.SetName(ToHandle(pup.Handle), name);
            if (Session.IsHost) Session.SendWorld(Protocol.Packet(PacketType.CreatureName).UShort(id).String(name), sender);
        }

        private void ReadCreated(int sender, ByteReader reader)
        {
            ushort theirs = reader.UShort();
            Vector3 position = reader.Vector3();
            if (_gat == null || !Session.IsHost || !MayBuild(sender)) return;
            Handle handle = _gat.CreateInstance(Matrix4x4.TRS(position, Quaternion.identity, Vector3.one), _template, null);
            Add(handle.stableIndex, handle.stableIndex);
            Session.Send(sender, Protocol.Packet(PacketType.CreatureMapped).UShort(theirs).UShort(handle.stableIndex).ToArray());
        }

        private void ReadMapped(ByteReader reader)
        {
            ushort mine = reader.UShort(), id = reader.UShort();
            Pup copy;
            if (_gat == null || _byHandle.ContainsKey(mine)) return;
            if (_byId.TryGetValue(id, out copy)) Delete(copy); // a state packet was faster and made a second one
            Add(id, mine);
        }

        /// <summary>Host: a guest left. Its pups are the host's again.</summary>
        public void ReleaseOwner(int player)
        {
            for (int i = 0; i < _all.Count; i++)
            {
                if (_all[i].Controller != player) continue;
                _all[i].Controller = 0;
                _all[i].HasTarget = false;
            }
        }
    }
}
