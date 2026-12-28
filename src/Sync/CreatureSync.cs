using System.Collections;
using System.Collections.Generic;
using family;
using GAT;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace FamilyTimeMP
{
    /// <summary>
    /// Every creature of the game: pups, animals, fish, food, bowls, seeds, enemies. All of them live on the GPU,
    /// where every machine simulates them for itself. The host's result is the truth and the others pull their
    /// copies towards it. A guest leads its own pups and what it carries, commands or fishes with. Only the players'
    /// own bodies and the story's Wolf Mama stay local.
    ///
    /// The network id is the host's handle at the time the creature became known. The game gives a creature a new
    /// handle whenever it comes back from a chunk that was out of view, so the handle here is kept separately.
    /// </summary>
    internal sealed partial class CreatureSync : SyncModule
    {
        private const int EntryBytes = 10;
        private const int EntriesPerPacket = 400;
        private const int FixesPerFrame = 64, WalkersPerFrame = 200;
        private const float WalkerDistance = 60f;
        private const int MaxNewPerRead = 512, MaxBorn = 4096, MaxInstances = 40000, CreatedPerWindow = 2000;
        private const float LedSeconds = 1.5f, CreatedWindow = 10f;
        private const float WorldOffset = 2048f;
        private const float SpillSeconds = 10f;
        private const byte Hunger = 0, Soup = 1;

        /// <summary>What the copy of the world says about one creature of the host.</summary>
        public struct Known
        {
            public ushort Id, Handle;        // Handle is NoId when the host has none at the moment
            public byte Template;
            public Vector3 Position;
        }

        private sealed class Creature
        {
            public ushort Id;
            public ushort Handle;            // on this machine
            public int Template;
            public int Index;                // in _all
            public Vector3 Position;         // last known local position
            public float Yaw;
            public bool Seen;                // Position is from the last read and not corrected since
            public bool Stored;              // no handle here: its chunk is out of view
            public bool Gone;                // guest: our own game killed it, the host did not
            public float GoneAt;
            public float LedAt = -100f;      // when the local player last carried, commanded or fished with it
            public int CarriedPass;          // the read in which it was carried here
            public int Controller;           // player that leads it, 0 = the host's simulation
            public float ControlUntil;
            public bool Targeted;            // in _targets
            public Vector3 Target;
            public float TargetYaw;
            public float TargetTime = -100f;
            public bool TargetCarried;
            public PupPath Path;             // a friend's pup: the way it takes, since it was last put down
            public bool Smooth;              // walks along Path in this frame
            public bool Pinned;              // held in place by us because a remote player carries it
            public bool Full, FullDue;       // a bowl with soup; FullDue: not applied here yet
            public ulong Sent, Sending;      // what was last sent, and what is being sent
            public float SentAt;
            public float FilledAt;           // when a bowl of the local player got its soup
            public int OwnerId = Protocol.HostId; // pups: whose it is
            public string OwnerKey;          // host: the family of a friend, also while the friend is away
            public bool Locked;              // locked by us because it is someone else's
            public bool LockWanted, LockKnown; // whether its owner locked it; LockKnown: LockWanted holds here
            public bool WithStranger;        // in the hand of a player it does not belong to
            public float SpeakAt, SpeaksAgain;
            public PupLine Line;
        }

        private struct Report { public int Number, Template, Removed; public bool Gone; }

        private struct Found { public ushort Handle; public Vector3 Position; public float Yaw; }

        private GAT.GAT _gat;
        private GATUtilities _utilities;
        private GATNames _names;
        private BufferRelayoutUtil _relayout;
        private System.Action<AsyncGPUReadbackRequest> _onRead;
        private int _pupTemplate = -1, _bowlTemplate = -1, _playerTemplate = -1, _mamaTemplate = -1;
        private readonly Dictionary<ushort, Creature> _byId = new Dictionary<ushort, Creature>();
        private Creature[] _byHandle;
        private readonly List<Creature> _all = new List<Creature>();
        private readonly List<Creature> _targets = new List<Creature>();
        private readonly List<Creature> _doomed = new List<Creature>(); // deleted while on the way back from a chunk
        private readonly List<Creature> _outgoing = new List<Creature>();
        private readonly List<Found> _found = new List<Found>();
        private readonly Dictionary<ushort, int> _born = new Dictionary<ushort, int>();      // new here: handle, action
        private readonly Dictionary<ushort, int> _killed = new Dictionary<ushort, int>();    // handle, action
        private readonly HashSet<ushort> _echo = new HashSet<ushort>();                      // kills that do not count
        private readonly Dictionary<ushort, Report> _reported = new Dictionary<ushort, Report>();
        private readonly Dictionary<ushort, float> _unknownSince = new Dictionary<ushort, float>();
        private readonly Dictionary<ushort, int> _expectedHunger = new Dictionary<ushort, int>();
        private readonly Dictionary<int, Vector2> _rates = new Dictionary<int, Vector2>();    // guest: window start, count
        private readonly Dictionary<ushort, GameAccess.StoredCreature> _store = new Dictionary<ushort, GameAccess.StoredCreature>();
        private readonly HashSet<ushort> _inHand = new HashSet<ushort>();
        private readonly HashSet<ushort> _victims = new HashSet<ushort>();                   // what the player's pups attack
        private readonly List<Handle> _attackers = new List<Handle>(), _attacked = new List<Handle>();
        private readonly HashSet<RigidTransform> _converted = new HashSet<RigidTransform>(new ItemSync.ByReference());
        private readonly ByteWriter _packet = new ByteWriter();
        private readonly Matrix4x4[] _pose = new Matrix4x4[1];
        private readonly Vector3[] _speed = new Vector3[1];
        private bool _reading, _idle, _storeRead;
        private int _readAt; // when the positions were asked for, on the clock that goes out with them
        private int _generation, _pass, _sendIndex, _fixIndex, _pups, _stored;
        private int _markedDay, _dropFrame = -1;
        private Vector3 _dropAt;
        private float _timer, _spawnTimer, _cullAt, _spillUntil;
        private Handle[] _scared;
        private Vector3 _scaredBy;
        private float _scaredUntil;
        private int _spill; // refused portions of soup that were not found in a bowl yet

        public CreatureSync(Session session) : base(session) { }

        /// <summary>Pups that are synced.</summary>
        public int Count { get { return _pups; } }

        /// <summary>Creatures of every kind that are synced.</summary>
        public int Total { get { return _byId.Count; } }

        /// <summary>Average distance between the pups here and the host's. For diagnostics.</summary>
        public float AverageError()
        {
            float sum = 0f, now = Time.unscaledTime;
            int count = 0;
            for (int i = 0; i < _targets.Count; i++)
            {
                Creature c = _targets[i];
                if (c.Template != _pupTemplate || !c.Seen || now - c.TargetTime >= CreatureRules.ClaimSeconds) continue;
                sum += Vector3.Distance(c.Position, c.Smooth ? c.Path.Played : c.Target);
                count++;
            }
            return count == 0 ? 0f : sum / count;
        }

        /// <summary>The name of the pup at a point, or null when there is none.</summary>
        public string NameAt(Vector3 point)
        {
            for (int i = 0; i < _all.Count; i++)
            {
                Creature c = _all[i];
                if (c.Template != _pupTemplate || !c.Seen || (c.Position + Vector3.up * 0.3f - point).sqrMagnitude > 0.5f) continue;
                string name;
                return _names != null && _names.TryGetName(ToHandle(c.Handle), out name) && !string.IsNullOrEmpty(name) ? name : "a pup";
            }
            return null;
        }

        // ---- Lifecycle ----

        public override void Begin()
        {
            _gat = World.gat;
            _utilities = World.gatUtilities;
            _names = World.gatNames;
            _relayout = World.bufferRelayoutUtil;
            _pupTemplate = World.commandOwnershipService == null ? -1 : World.commandOwnershipService.WorkerTemplateIndex;
            _bowlTemplate = _playerTemplate = _mamaTemplate = -1;
            if (_gat == null) return;
            _byHandle = new Creature[65536];
            _gat.onHandleDeleted += OnDeleted;
            if (_relayout != null) _relayout.onRelayout += OnRelayout;
            if (_utilities != null)
            {
                _utilities.onHungerChanged += OnHunger;
                _utilities.onInstanceKilled += OnKilled;
            }
            if (_names != null) _names.onNameChanged += OnName;
            int generation = _generation;
            _onRead = delegate (AsyncGPUReadbackRequest request) { if (generation == _generation) OnRead(request); };
            _idle = Session.IsHost;
            _markedDay = -1;
            if (Session.IsHost) OpenFamilies();
            IDictionary conversions = GameAccess.Conversions;
            if (conversions != null) foreach (object body in conversions.Keys) _converted.Add((RigidTransform)body);
            if (Session.IsHost) return;
            MarkChunks();
            GameAccess.EndTutorial();
        }

        public override void End()
        {
            CloseFamilies();
            if ((object)_gat != null) _gat.onHandleDeleted -= OnDeleted;
            if (_relayout != null) _relayout.onRelayout -= OnRelayout;
            if ((object)_utilities != null)
            {
                _utilities.onHungerChanged -= OnHunger;
                _utilities.onInstanceKilled -= OnKilled;
            }
            if ((object)_names != null) _names.onNameChanged -= OnName;
            _gat = null;
            _utilities = null;
            _names = null;
            _relayout = null;
            _onRead = null;
            _generation++;
            _reading = _idle = false;
            _cullAt = 0f;
            _spill = 0;
            _scared = null;
            _dropFrame = -1;
            Clear();
            _born.Clear();
            _killed.Clear();
            _echo.Clear();
            _reported.Clear();
            _unknownSince.Clear();
            _expectedHunger.Clear();
            _rates.Clear();
            _converted.Clear();
            _byHandle = null;
        }

        private void Clear()
        {
            _byId.Clear();
            if (_byHandle != null) System.Array.Clear(_byHandle, 0, _byHandle.Length);
            _all.Clear();
            _targets.Clear();
            _doomed.Clear();
            _outgoing.Clear();
            _pups = _stored = _friendPups = 0;
        }

        private static Handle ToHandle(ushort index) { return new Handle { stableIndex = index }; }

        private bool GuestSleeps { get { return !Session.IsHost && GameSession.Instance != null && GameSession.Instance.IsSleeping; } }

        // The players' own bodies, the game's dummy and the story's Wolf Mama are every machine's own.
        private bool Shared(int template)
        {
            if (template < 0 || _gat == null || template >= _gat.GetTemplateEntries().Count || template > 255) return false;
            PlayerController player = World.playerController;
            if (_playerTemplate < 0 && player != null) _playerTemplate = _gat.GetTemplateIndexFromHandle(player.PossessedHandle);
            WolfMama mama = WolfMama.ActiveInstance;
            if (_mamaTemplate < 0 && mama != null) _mamaTemplate = _gat.GetTemplateIndexFromHandle(mama.FakeGATHandle);
            return template != _gat.ghostTemplateIndex && template != _playerTemplate && template != _mamaTemplate;
        }

        // A stored creature has no handle. Its old number stays in Handle so that it can be found again, but
        // another creature may have that number by now.
        private Creature Add(ushort id, ushort handle, int template, bool stored = false)
        {
            Creature c = new Creature { Id = id, Handle = handle, Template = template, Index = _all.Count, Stored = stored, OwnerId = OwnerOf(id) };
            _byId[id] = c;
            _all.Add(c);
            if (template == _pupTemplate) _pups++;
            if (stored)
            {
                _stored++;
                return c;
            }
            _byHandle[handle] = c;
            _born.Remove(handle);
            _unknownSince.Remove(handle);
            return c;
        }

        private void Forget(Creature c)
        {
            if (!_byId.Remove(c.Id)) return;
            _locks.Remove(c.Id); // the id may be used again
            if (_byHandle[c.Handle] == c) _byHandle[c.Handle] = null;
            Creature last = _all[_all.Count - 1];
            _all[c.Index] = last;
            last.Index = c.Index;
            _all.RemoveAt(_all.Count - 1);
            if (c.Targeted) _targets.Remove(c);
            c.Targeted = c.Smooth = false;
            if (c.Template == _pupTemplate) _pups--;
            if (c.OwnerKey != null) _friendPups--;
            if (c.Stored) _stored--;
        }

        private ushort FreeId(ushort wanted) { return CreatureRules.FreeId(wanted, _byId.ContainsKey); }

        // ---- World snapshot ----

        /// <summary>Host: every creature in the world, for the guest that gets a copy of it.</summary>
        public List<Known> CaptureIds()
        {
            List<Known> ids = new List<Known>();
            if (_gat == null) return ids;
            if (_idle) Clear(); // nobody knows the old ids, and nothing was followed
            _idle = false;
            GameAccess.GetStoredCreatures(_store);
            foreach (KeyValuePair<ushort, GameAccess.StoredCreature> pair in _store)
            {
                if (!Shared(pair.Value.Template) || IsStored(pair.Key)) continue;
                Creature c = Add(FreeId(pair.Key), pair.Key, pair.Value.Template, true);
                c.Position = pair.Value.Position;
            }
            for (int template = 0; template < _gat.GetTemplateEntries().Count; template++)
            {
                if (!Shared(template)) continue;
                Handle[] handles = _gat.GetAllHandlesByTemplate(template);
                for (int i = 0; i < handles.Length; i++)
                    if (_byHandle[handles[i].stableIndex] == null) Adopt(Add(FreeId(handles[i].stableIndex), handles[i].stableIndex, template));
            }
            for (int i = 0; i < _all.Count; i++)
            {
                Creature c = _all[i];
                ushort handle = c.Stored && !_store.ContainsKey(c.Handle) ? CreatureRules.NoId : c.Handle;
                ids.Add(new Known { Id = c.Id, Handle = handle, Template = (byte)c.Template, Position = c.Position });
            }
            return ids;
        }

        private bool IsStored(ushort handle)
        {
            for (int i = 0; _stored > 0 && i < _all.Count; i++) if (_all[i].Stored && _all[i].Handle == handle) return true;
            return false;
        }

        // A stored creature has no handle: the number stays in Handle so that it can be found again.
        private void Store(Creature c)
        {
            if (_byHandle[c.Handle] == c) _byHandle[c.Handle] = null;
            if (!c.Stored) _stored++;
            c.Stored = true;
            c.Seen = false;
        }

        /// <summary>Guest: gives the loaded creatures the host's ids.</summary>
        public void MapLoadedCreatures(List<Known> ids)
        {
            if (_gat == null) return;
            for (int i = 0; i < ids.Count; i++)
            {
                Known known = ids[i];
                if (known.Id == CreatureRules.NoId || _byId.ContainsKey(known.Id) || !Shared(known.Template)) continue;
                Handle handle = ToHandle(known.Handle);
                bool live = !handle.isNull && _gat.IsHandleValid(handle) && _gat.GetTemplateIndexFromHandle(handle) == known.Template
                    && _byHandle[known.Handle] == null;
                Add(known.Id, known.Handle, known.Template, !live).Position = known.Position;
            }
            _born.Clear();
            Log.Info("Creatures: " + ids.Count + " from the host, " + _pups + " of them pups.");
        }

        // ---- Local events ----

        // New instances, a frame after somebody asked for them. Their positions come with the next read.
        private void OnRelayout(GAT.GAT.StructuralDelta delta)
        {
            if (delta.fullReset || _idle || !Session.IsLocalAction || GuestSleeps) return;
            for (int r = 0; r < delta.newRanges.Count; r++)
            {
                GATTemplateModifiedRange range = delta.newRanges[r];
                if (!Shared(range.templateIndex)) continue;
                for (int i = 0; i < range.rangeLength && _born.Count < MaxBorn; i++)
                {
                    Handle handle = _gat.GetHandle((ushort)(range.rangeStart + i));
                    if (!handle.isNull && _byHandle[handle.stableIndex] == null) _born[handle.stableIndex] = Session.Actions.Behind;
                }
            }
        }

        private void OnDeleted(Handle handle, DeletionReason reason)
        {
            ushort h = handle.stableIndex;
            Creature c = _byHandle[h];
            _born.Remove(h);
            _unknownSince.Remove(h);
            if (reason == DeletionReason.CHUNK_CULL)
            {
                if (c != null) Store(c);
                return;
            }
            int number;
            bool killed = _killed.TryGetValue(h, out number);
            if (killed) _killed.Remove(h);
            else number = Session.Actions.Behind;
            bool echo = _echo.Remove(h);
            if (c == null)
            {
                Report report;
                if (!_reported.TryGetValue(h, out report)) return;
                report.Gone = true; // deleted before the host answered
                report.Removed = number;
                _reported[h] = report;
                return;
            }
            // A guest's own game also eats and takes creatures away. That only counts next to what the player does.
            if (echo || (!killed && !Session.IsHost && !OwnDoing(c)))
            {
                // The host still has it. It comes back when the host keeps reporting it.
                _byHandle[h] = null;
                c.Gone = true;
                c.GoneAt = Time.unscaledTime;
                c.Seen = false;
                return;
            }
            // The game applies deletions later, so ours are forgotten before this event arrives.
            Forget(c);
            if (!Session.IsLocalAction || GuestSleeps || _idle) return;
            Session.Actions.Note(Actions.Key(Actions.Creature, c.Id), Session.LocalId);
            Session.SendWorld(WriteRemove(c.Id, number));
        }

        private void OnKilled(GATUtilities.DeathNotification kill)
        {
            ushort h = kill.handle.stableIndex;
            int number = Session.Actions.Current;
            if (_killed.Count < MaxBorn) _killed[h] = number;
            Creature c = _byHandle[h];
            if (Session.IsHost || c == null) return;
            if (CreatureRules.KillIsReal(c.Template == _pupTemplate, IsLed(c) || _victims.Contains(h), LedPupNear(c, kill.position), GameAccess.CauldronNear(kill.position, 1.8f)))
            {
                kill.onDropSpawned += delegate (Handle drop, Template template) { if (_born.ContainsKey(drop.stableIndex)) _born[drop.stableIndex] = number; };
                return;
            }
            // Our own game killed it, not a player. Neither the death nor what it drops counts.
            _echo.Add(h);
            _dropFrame = Time.frameCount;
            _dropAt = kill.position;
            kill.onDropSpawned += DiscardDrop;
        }

        private bool LedPupNear(Creature victim, Vector3 position)
        {
            for (int i = 0; i < _all.Count; i++)
            {
                Creature pup = _all[i];
                if (pup != victim && pup.Template == _pupTemplate && IsLed(pup) && (pup.Position - position).sqrMagnitude < 6.25f) return true;
            }
            return false;
        }

        // In the player's hand or at their feet, at a commanded pup, or at a cauldron.
        private bool OwnDoing(Creature c)
        {
            if (IsLed(c)) return true;
            PlayerInfo me;
            if (Session.Players.TryGetValue(Session.LocalId, out me) && (me.Position - c.Position).sqrMagnitude < 9f) return true;
            return LedPupNear(c, c.Position) || GameAccess.CauldronNear(c.Position, 1.8f);
        }

        private void DiscardDrop(Handle drop, Template template)
        {
            _born.Remove(drop.stableIndex);
            if (_gat != null) _gat.DeleteInstance(drop);
        }

        /// <summary>An item appearing here and now is loot of a kill that does not count.</summary>
        public bool IsEchoDrop(Vector3 position)
        {
            return _dropFrame == Time.frameCount && (position - _dropAt).sqrMagnitude < 4f;
        }

        private bool IsLed(Creature c) { return Time.unscaledTime - c.LedAt < LedSeconds; }

        private static bool IsControlledByGuest(Creature c) { return c.Controller != 0 && Time.unscaledTime < c.ControlUntil; }

        private void OnHunger(GATUtilities.InfoDeltaResult result)
        {
            ushort handle = result.targetHandle.stableIndex;
            Creature c = _byHandle[handle];
            if (c == null) return;
            int expected;
            if (_expectedHunger.TryGetValue(handle, out expected))
            {
                if (expected > 1) _expectedHunger[handle] = expected - 1;
                else _expectedHunger.Remove(handle);
                return;
            }
            // Every game lets its creatures eat. Only the one that leads the creature tells the others.
            if (Session.IsLocalAction && (Session.IsHost ? !IsControlledByGuest(c) : IsLed(c)))
                Session.SendWorld(WriteValue(c.Id, Hunger, (ushort)result.effectiveDelta));
        }

        private void OnName(Handle handle)
        {
            Creature c = _byHandle[handle.stableIndex];
            if (!Session.IsLocalAction || c == null || (IsPup(c) && !IsOwn(c))) return;
            Session.SendWorld(WriteName(c));
        }

        // ---- Every frame ----

        public override void Tick(float dt)
        {
            if (_gat == null) return;
            if (Session.IsHost)
            {
                if (!Session.HasGuests && _friendPups == 0)
                {
                    _idle = true;
                    _born.Clear();
                    _killed.Clear();
                }
                if (_idle) return; // until a guest gets a copy of the world
                if (_starters.Count > 0) GiveStarters();
                SpawnForGuests(dt);
                KeepScared();
            }
            else
            {
                if (GuestSleeps) return; // the host's world follows
                MarkChunks();
            }
            WalkPups(dt);
            ApplyTargets(dt);
            KeepNames();
            TickLines(dt);
            if (Session.HasGuests || !Session.IsHost) GameAccess.SetAwakePups(_awake);
            _timer += dt;
            if (_timer < 1f / Session.Config.CreatureRate || _reading) return;
            _timer = 0f;
            ReadPositions();
        }

        // The animals of a day appear when a chunk is first seen. On a guest that would make a second set, so the
        // guest's game is told it has seen them all, and the host lets them appear around the guests as well.
        private void MarkChunks()
        {
            DayManager days = World.dayManager;
            GATChunkManager chunks = World.gatChunkManager;
            if (days == null || chunks == null || days.Day == _markedDay) return;
            _markedDay = days.Day;
            var infos = chunks.ChunkRuntimeInfos;
            for (int i = 0; i < infos.Count; i++) if (infos[i] != null) infos[i].lastDayVisited = _markedDay;
        }

        private void SpawnForGuests(float dt)
        {
            DayManager days = World.dayManager;
            GATChunkManager chunks = World.gatChunkManager;
            if (days == null || chunks == null) return;
            if (_cullAt > 0f && Time.unscaledTime > _cullAt)
            {
                _cullAt = 0f;
                chunks.CullOutOfView(); // by now they were read and announced
            }
            _spawnTimer += dt;
            if (_spawnTimer < 0.5f) return;
            _spawnTimer = 0f;
            int radius = GameAccess.ChunkRadius;
            foreach (PlayerInfo player in Session.Players.Values)
            {
                if (player.Id == Session.LocalId || !player.IsInWorld || !Session.People.HasPosition(player.Id)) continue;
                int cx = Mathf.FloorToInt(player.Position.x / GATChunkManager.ChunkSize), cz = Mathf.FloorToInt(player.Position.z / GATChunkManager.ChunkSize);
                for (int x = cx - radius; x <= cx + radius; x++)
                {
                    for (int z = cz - radius; z <= cz + radius; z++)
                    {
                        Vector2Int chunk = new Vector2Int(x, z);
                        GATChunkManager.ChunkRuntimeInfo info = chunks.GetChunkRuntimeInfo(chunk);
                        if (info == null || info.lastDayVisited == days.Day) continue;
                        info.lastDayVisited = days.Day;
                        GameAccess.SpawnChunk(chunk, info);
                        _cullAt = Time.unscaledTime + 2f;
                        return; // one chunk at a time
                    }
                }
            }
        }

        private void ReadPositions()
        {
            _readAt = RemotePlayer.Now;
            int count = _gat.instanceCount;
            ComputeBuffer matrices = _gat.GetInstanceMatricesBuffer();
            if (count <= 0 || matrices == null || count > matrices.count) { Exchange(); return; }
            _reading = true;
            AsyncGPUReadback.Request(matrices, count * 64, 0, _onRead);
        }

        // One read for every creature there is.
        private void OnRead(AsyncGPUReadbackRequest request)
        {
            _reading = false;
            if (_gat == null || _idle || request.hasError || GameAccess.IsLoading || GuestSleeps) return;
            NativeArray<Matrix4x4> data = request.GetData<Matrix4x4>();
            _found.Clear();
            for (int i = 0; i < data.Length; i++)
            {
                Matrix4x4 m = data[i];
                // The game keeps the handle in the unused corner of the matrix.
                ushort handle = (ushort)Mathf.RoundToInt(m.m33);
                Creature c = _byHandle[handle];
                if (c != null)
                {
                    if (c.Smooth && c.Path.IsFollowing) continue; // we put it there ourselves, and further since
                    c.Position = new Vector3(m.m03, m.m13, m.m23);
                    c.Yaw = Mathf.Atan2(m.m02, m.m22) * 57.29578f;
                    c.Seen = true;
                }
                else if (_found.Count < MaxNewPerRead)
                    _found.Add(new Found { Handle = handle, Position = new Vector3(m.m03, m.m13, m.m23), Yaw = Mathf.Atan2(m.m02, m.m22) * 57.29578f });
            }
            _storeRead = false;
            float now = Time.unscaledTime;
            for (int i = 0; i < _found.Count; i++) FoundUnknown(_found[i], now);
            Exchange();
        }

        // A creature without an id: born, bought, built or back from a chunk on this machine.
        private void FoundUnknown(Found found, float now)
        {
            Handle handle = ToHandle(found.Handle);
            if (!_gat.IsHandleValid(handle) || _reported.ContainsKey(found.Handle)) return;
            int template = _gat.GetTemplateIndexFromHandle(handle);
            if (!Shared(template)) return;
            if (Restored(found, template)) return;
            if (Session.IsHost)
            {
                Creature c = Add(FreeId(found.Handle), found.Handle, template);
                c.Position = found.Position;
                c.Yaw = found.Yaw;
                c.Seen = true;
                Adopt(c);
                Session.SendWorld(WriteCreated(c));
                return;
            }
            int number;
            if (!_born.TryGetValue(found.Handle, out number))
            {
                // Nobody saw it being made: give the game a moment before asking the host for an id.
                float since;
                if (!_unknownSince.TryGetValue(found.Handle, out since)) { _unknownSince[found.Handle] = now; return; }
                if (now - since < 2f) return;
                number = Session.Actions.Current;
            }
            _born.Remove(found.Handle);
            _unknownSince.Remove(found.Handle);
            _reported[found.Handle] = new Report { Number = number, Template = template };
            Session.SendWorld(Protocol.Packet(PacketType.CreatureCreated).UShort(found.Handle).Byte((byte)template)
                .Vector3(found.Position).Float(found.Yaw).Bool(false).Int(number));
        }

        // The game gives a creature that comes back from a chunk a new handle. Template and place say which it was.
        private bool Restored(Found found, int template)
        {
            if (_stored == 0 && _doomed.Count == 0) return false;
            if (!_storeRead)
            {
                _storeRead = true;
                GameAccess.GetStoredCreatures(_store);
            }
            for (int i = 0; i < _doomed.Count; i++)
            {
                Creature dead = _doomed[i];
                if (dead.Template != template || _store.ContainsKey(dead.Handle) || (dead.Position - found.Position).sqrMagnitude > 36f) continue;
                _doomed.RemoveAt(i);
                _born.Remove(found.Handle);
                _gat.DeleteInstance(ToHandle(found.Handle));
                return true;
            }
            Creature best = null;
            float closest = 36f;
            for (int i = 0; i < _all.Count; i++)
            {
                Creature c = _all[i];
                if (!c.Stored || c.Template != template) continue;
                if (c.Handle == found.Handle) { best = c; break; }
                if (_store.ContainsKey(c.Handle)) continue; // still away
                float distance = (c.Position - found.Position).sqrMagnitude;
                if (distance >= closest) continue;
                closest = distance;
                best = c;
            }
            if (best == null) return false;
            best.Stored = false;
            _stored--;
            best.Handle = found.Handle;
            _byHandle[found.Handle] = best;
            best.Position = found.Position;
            best.Yaw = found.Yaw;
            best.Seen = true;
            _born.Remove(found.Handle);
            return true;
        }

        // The local player's pups, what the player carries, commands or fishes with, and what the pups carry.
        private void FindLed(float now)
        {
            _pass++;
            _inHand.Clear();
            _victims.Clear();
            // Pups that attack count as free for the game, so they are asked for one by one.
            GameAccess.GetAttack(_attackers, _attacked);
            for (int i = 0; i < _attackers.Count; i++) Lead(_attackers[i].stableIndex, false, now);
            for (int i = 0; i < _attacked.Count; i++) _victims.Add(_attacked[i].stableIndex);
            CommandOwnershipService ownership = World.commandOwnershipService;
            if (PlayerController.hand != null)
            {
                List<Handle> carried = PlayerController.hand.CollectAllCarriedHandles();
                for (int i = 0; i < carried.Count; i++)
                {
                    _inHand.Add(carried[i].stableIndex);
                    Lead(carried[i].stableIndex, true, now);
                }
            }
            CommandService commands = World.commandService;
            for (int i = 0; i < _all.Count; i++)
            {
                Creature c = _all[i];
                if (c.Stored || c.Gone) continue;
                Handle handle = ToHandle(c.Handle), held;
                if (c.Template == _pupTemplate)
                {
                    if (IsOwn(c) && !CarriedByOther(c, now)) c.LedAt = now;
                    if (ownership == null || !_gat.IsHandleValid(handle)) continue;
                    bool reserved = ownership.IsCommandReserved(handle);
                    if (reserved) Lead(c.Handle, false, now);
                    if ((reserved || c.CarriedPass == _pass) && ownership.TryGetHeldHandle(handle, out held)) Lead(held.stableIndex, true, now);
                }
                else if (commands != null && commands.IsFishingHandle(handle)) Lead(c.Handle, true, now);
            }
        }

        private void Lead(ushort handle, bool carried, float now)
        {
            Creature c = _byHandle[handle];
            if (c == null) return;
            c.LedAt = now;
            if (!carried) return;
            c.CarriedPass = _pass;
            if (!Session.IsHost) return;
            // What the host holds is the host's at once, whoever led it.
            c.ControlUntil = 0f;
            c.TargetTime = -100f;
        }

        // Soup is a yes or no, so however often and by whomever it is sent, it is never doubled.
        private void ShareSoup(Creature c)
        {
            CommandService commands = World.commandService;
            if (commands == null || (_bowlTemplate >= 0 && c.Template != _bowlTemplate)) return;
            Handle handle = ToHandle(c.Handle);
            if (_bowlTemplate < 0)
            {
                if (!commands.IsBowl(handle)) return;
                _bowlTemplate = c.Template;
            }
            if (!_gat.IsHandleValid(handle)) return;
            bool full = commands.BowlHasSoup(handle);
            if (c.FullDue)
            {
                c.FullDue = false;
                if (full == c.Full) return;
                if (c.Full) commands.TryFillBowl(handle, c.CarriedPass == _pass || c.Pinned);
                else commands.TryEmptyBowl(handle, c.CarriedPass == _pass || c.Pinned);
            }
            else if (full != c.Full)
            {
                bool mine = full && (IsLed(c) || _inHand.Contains(c.Handle));
                if (mine && _spill > 0 && Time.unscaledTime < _spillUntil)
                {
                    // The host refused this portion before we had seen it here.
                    _spill--;
                    commands.TryEmptyBowl(handle, c.CarriedPass == _pass);
                    return;
                }
                c.FilledAt = mine ? Time.unscaledTime : 0f;
                c.Full = full;
                if (Session.IsLocalAction) Session.SendWorld(WriteValue(c.Id, Soup, (ushort)(full ? 1 : 0)));
            }
        }

        /// <summary>Host: another player's Wolf Mama roared. Attackers near her stop and run away, as from the host's own.</summary>
        public void Scare(Vector3 position, float radius, float seconds)
        {
            GATSmartCombatBehavior combat = World.gatSmartCombatBehavior;
            if (_gat == null || combat == null) return;
            List<Handle> near = new List<Handle>();
            for (int i = 0; i < _all.Count; i++)
            {
                Creature c = _all[i];
                if (c.Stored || c.Gone || c.Template == _pupTemplate || (c.Position - position).sqrMagnitude > radius * radius) continue;
                Handle handle = ToHandle(c.Handle);
                if (_gat.IsHandleValid(handle) && combat.IsAssigned(handle)) near.Add(handle);
            }
            if (near.Count == 0) return;
            _scared = near.ToArray();
            _scaredBy = position;
            _scaredUntil = Time.unscaledTime + seconds;
            for (int i = 0; i < _scared.Length; i++) combat.PreventAttacker(_scared[i], seconds);
            combat.StopAttacking(_scared);
        }

        // The game turns fleeing animals around every frame.
        private void KeepScared()
        {
            if (_scared == null) return;
            if (Time.unscaledTime > _scaredUntil || _utilities == null)
            {
                _scared = null;
                return;
            }
            int left = 0;
            for (int i = 0; i < _scared.Length; i++) if (_gat.IsHandleValid(_scared[i])) _scared[left++] = _scared[i];
            if (left < _scared.Length) System.Array.Resize(ref _scared, left);
            if (left > 0) _utilities.SetInstancesMoveAwayFromPointImmediate(_scared, _scaredBy);
        }

        /// <summary>How many bowls with soup the local player and the pups on the player's orders have.</summary>
        public int SoupCarried()
        {
            CommandService commands = World.commandService;
            if (commands == null || _bowlTemplate < 0) return 0;
            int count = 0;
            for (int i = 0; i < _all.Count; i++)
            {
                Creature c = _all[i];
                if (c.Template == _bowlTemplate && !c.Stored && !c.Gone && IsLed(c) && commands.BowlHasSoup(ToHandle(c.Handle))) count++;
            }
            return count;
        }

        /// <summary>
        /// Guest: that many portions were gone already when we took them. The bowls filled last are empty again.
        /// </summary>
        public void SpillSoup(int portions)
        {
            CommandService commands = World.commandService;
            float now = Time.unscaledTime;
            if (portions == 0 || commands == null || _gat == null) return;
            for (; portions > 0; portions--)
            {
                Creature last = null;
                for (int i = 0; i < _all.Count; i++)
                {
                    Creature c = _all[i];
                    if (c.Stored || c.Gone || c.FilledAt <= 0f || now - c.FilledAt > SpillSeconds || !commands.BowlHasSoup(ToHandle(c.Handle))) continue;
                    if (last == null || c.FilledAt > last.FilledAt) last = c;
                }
                if (last == null) break;
                last.FilledAt = 0f;
                commands.TryEmptyBowl(ToHandle(last.Handle), last.CarriedPass == _pass); // the next pass tells the others
            }
            _spill = portions;
            _spillUntil = now + SpillSeconds;
            Session.Notify("Somebody else took the last portion.");
        }

        // A tied animal is an item. Only the game that tied it knows which animal it is, until it says so.
        private void ShareTied()
        {
            IDictionary conversions = GameAccess.Conversions;
            if (conversions == null || conversions.Count == 0) return;
            foreach (DictionaryEntry entry in conversions)
            {
                RigidTransform body = (RigidTransform)entry.Key;
                if (_converted.Contains(body) || !body.IsAlive) continue;
                int id = Session.Items.IdOf(body);
                int setting;
                byte health;
                if (id == 0 || !GameAccess.ReadConversion(entry.Value, out setting, out health)) continue;
                _converted.Add(body);
                Session.SendWorld(WriteAnimal(id, setting, health));
            }
        }

        private static ByteWriter WriteAnimal(int item, int setting, byte health)
        {
            return Protocol.Packet(PacketType.ItemAnimal).Int(item).Byte((byte)setting).Byte(health);
        }

        /// <summary>Host: sends a guest again that an item it gets back is a tied animal.</summary>
        public void SendAnimal(int guest, RigidTransform body, int item)
        {
            IDictionary conversions = GameAccess.Conversions;
            int setting;
            byte health;
            if (conversions != null && conversions.Contains(body) && GameAccess.ReadConversion(conversions[body], out setting, out health))
                Session.Send(guest, WriteAnimal(item, setting, health).ToArray());
        }

        private void Exchange()
        {
            float now = Time.unscaledTime;
            FindLed(now);
            TickFamilies(now);
            ShareTied();
            _outgoing.Clear();
            int total = _all.Count;
            bool host = Session.IsHost;
            ByteWriter packet = _packet.Clear().Byte((byte)PacketType.CreatureStates).UShort(0).Int(_readAt);
            for (int i = 0; i < total; i++) if (!_all[i].Stored && !_all[i].Gone) ShareSoup(_all[i]);
            for (int step = 0; step < total && _outgoing.Count < EntriesPerPacket; step++)
            {
                _sendIndex = (_sendIndex + 1) % total;
                Creature c = _all[_sendIndex];
                if (!c.Seen || c.Stored || c.Gone) continue;
                bool led = IsLed(c);
                if (!host && !led) continue;
                bool remote = host && IsControlledByGuest(c);
                // A guest's pup is passed on as it is played here. Its last position would come unevenly.
                bool played = remote && !c.TargetCarried && c.Path != null && c.Path.IsPlaying;
                Vector3 p = played ? c.Path.Played : remote ? c.Target : c.Position;
                bool carried = remote ? c.TargetCarried : c.CarriedPass == _pass;
                ushort x = Quantize((p.x + WorldOffset) * 16f), y = Quantize(p.y * 128f), z = Quantize((p.z + WorldOffset) * 16f);
                byte yaw = (byte)(int)(Mathf.Repeat(played ? c.Path.PlayedYaw : remote ? c.TargetYaw : c.Yaw, 360f) / 360f * 256f);
                // The host's own pups are led anyway. Saying so would only make them cost more.
                int controller = remote ? c.Controller : host && led && (carried || !IsPup(c)) ? Protocol.HostId : 0;
                c.Sending = x | ((ulong)y << 16) | ((ulong)z << 32) | ((ulong)yaw << 48) | ((ulong)(controller & 127) << 56) | (carried ? 1UL << 63 : 0UL);
                // A resting creature is not worth 10 bytes five times a second.
                if (!carried && c.Sending == c.Sent && now - c.SentAt < CreatureRules.Repeat(controller != 0 || !host)) continue;
                _outgoing.Add(c);
                packet.UShort(c.Id).UShort(x).UShort(y).UShort(z).Byte(yaw).Byte((byte)((carried ? 1 : 0) | (controller != 0 ? 2 : 0)));
                if (controller != 0) packet.UShort((ushort)controller);
            }
            if (_outgoing.Count == 0 || !Session.SendWorld(packet.SetUShort(1, (ushort)_outgoing.Count), 0, true)) return;
            for (int i = 0; i < _outgoing.Count; i++)
            {
                _outgoing[i].Sent = _outgoing[i].Sending;
                _outgoing[i].SentAt = now;
            }
        }

        private static ushort Quantize(float value) { return (ushort)Mathf.Clamp(Mathf.RoundToInt(value), 0, 65535); }

        // Friends' pups near the player, every frame. The game animates them by their speed.
        private void WalkPups(float dt)
        {
            float now = Time.unscaledTime;
            int clock = RemotePlayer.Now, walkers = 0;
            ComputeBuffer poses = _gat.GetInstanceMatricesBuffer(), speeds = _gat.GetInstanceVelocityBuffer();
            PlayerInfo me;
            Session.Players.TryGetValue(Session.LocalId, out me);
            for (int i = 0; i < _targets.Count; i++)
            {
                Creature c = _targets[i];
                if (c.Path == null) { c.Smooth = false; continue; }
                c.Path.Play(clock, dt);
                Handle handle = ToHandle(c.Handle);
                c.Smooth = now - c.TargetTime < CreatureRules.ClaimSeconds && !c.Stored && !c.Gone && !c.Pinned && !c.TargetCarried && !IsOwn(c)
                    && !_inHand.Contains(c.Handle) && walkers < WalkersPerFrame && poses != null && speeds != null
                    && (me == null || (me.Position - c.Path.Played).sqrMagnitude < WalkerDistance * WalkerDistance);
                if (!c.Smooth) { c.Path.Stop(); continue; }
                int row = _gat.ResolveHandle(handle);
                if (!c.Seen || row >= _gat.instanceCount || !_gat.IsHandleValid(handle) || !c.Path.Follow(dt, c.Position, c.Yaw)) continue;
                walkers++;
                c.Position = c.Path.Shown;
                c.Yaw = c.Path.Yaw;
                // As GAT.SetInstanceMatrix with everything enabled, without its garbage.
                Matrix4x4 pose = Matrix4x4.TRS(c.Position, Quaternion.Euler(0f, c.Yaw, 0f), Vector3.one);
                pose.m33 = c.Handle;
                _pose[0] = pose;
                poses.SetData(_pose, 0, row, 1);
                // A little down, or the game takes it for a fall.
                _speed[0] = new Vector3(c.Path.Speed.x, -1f, c.Path.Speed.z);
                speeds.SetData(_speed, 0, row, 1);
            }
        }

        private void ApplyTargets(float dt)
        {
            int fixes = 0;
            float now = Time.unscaledTime;
            for (int step = _targets.Count; step > 0 && fixes < FixesPerFrame && _targets.Count > 0; step--)
            {
                _fixIndex = (_fixIndex + 1) % _targets.Count;
                Creature c = _targets[_fixIndex];
                bool active = now - c.TargetTime < CreatureRules.ClaimSeconds && !c.Stored && !c.Gone;
                Handle handle = ToHandle(c.Handle);
                if (c.Pinned && !(active && c.TargetCarried))
                {
                    // Put down: give it back to the simulation.
                    c.Pinned = false;
                    if (!c.Stored && _gat.IsHandleValid(handle)) SetPose(handle, c.Position, c.Yaw, true);
                    fixes++;
                    continue;
                }
                if (!active)
                {
                    c.Targeted = c.Smooth = false;
                    if (c.Path != null) c.Path.Stop();
                    _targets[_fixIndex] = _targets[_targets.Count - 1];
                    _targets.RemoveAt(_targets.Count - 1);
                    continue;
                }
                if (_inHand.Contains(c.Handle) || !_gat.IsHandleValid(handle)) continue;
                if (c.TargetCarried)
                {
                    c.Pinned = true;
                    c.Position = Vector3.Lerp(c.Position, c.Target, 1f - Mathf.Exp(-12f * dt));
                    c.Yaw = c.TargetYaw;
                    SetPose(handle, c.Position, c.Yaw, false);
                    fixes++;
                    continue;
                }
                if (!c.Seen || c.Smooth) continue;
                float error = (c.Target - c.Position).magnitude;
                if (error < 0.4f) continue;
                c.Seen = false; // wait for the next read before correcting again
                SetPose(handle, error > 3f ? c.Target : Vector3.Lerp(c.Position, c.Target, 0.5f), c.TargetYaw, true);
                fixes++;
            }
        }

        private void SetPose(Handle handle, Vector3 position, float yaw, bool simulate)
        {
            _gat.SetInstanceMatrix(handle, Matrix4x4.TRS(position, Quaternion.Euler(0f, yaw, 0f), Vector3.one), simulate, simulate, simulate);
        }

        // ---- Network ----

        private static ByteWriter WriteRemove(ushort id, int number) { return Protocol.Packet(PacketType.CreatureRemove).UShort(id).Int(number); }

        private static ByteWriter WriteValue(ushort id, byte kind, ushort value)
        {
            return Protocol.Packet(PacketType.CreatureHunger).UShort(id).Byte(kind).UShort(value);
        }

        private static ByteWriter WriteCreated(Creature c)
        {
            return Protocol.Packet(PacketType.CreatureCreated).UShort(c.Id).Byte((byte)c.Template).Vector3(c.Position).Float(c.Yaw).Bool(c.Full);
        }

        private static ByteWriter WriteMapped(ushort theirs, ushort id) { return Protocol.Packet(PacketType.CreatureMapped).UShort(theirs).UShort(id); }

        public override bool Handle(PacketType type, int sender, ByteReader reader)
        {
            switch (type)
            {
                case PacketType.CreatureStates: ReadStates(sender, reader); return true;
                case PacketType.CreatureRemove: ReadRemove(sender, reader); return true;
                case PacketType.CreatureHunger: ReadValue(sender, reader); return true;
                case PacketType.CreatureName: ReadName(sender, reader); return true;
                case PacketType.CreatureCreated: ReadCreated(sender, reader); return true;
                case PacketType.CreatureMapped: ReadMapped(reader); return true;
                case PacketType.ItemAnimal: ReadAnimal(sender, reader); return true;
                default: return false;
            }
        }

        private void ReadStates(int sender, ByteReader reader)
        {
            int count = reader.Count(EntryBytes);
            float now = Time.unscaledTime;
            int stamp = reader.Int(), clock = RemotePlayer.Now;
            for (int i = 0; i < count; i++)
            {
                ushort id = reader.UShort();
                Vector3 position = new Vector3(reader.UShort() / 16f - WorldOffset, reader.UShort() / 128f, reader.UShort() / 16f - WorldOffset);
                float yaw = reader.Byte() * 360f / 256f;
                byte flags = reader.Byte();
                bool carried = (flags & 1) != 0;
                int controller = (flags & 2) != 0 ? reader.UShort() : 0;
                Creature c;
                if (_gat == null || !_byId.TryGetValue(id, out c)) continue;
                if (c.Gone)
                {
                    // The host's removal had time to arrive: it is still alive.
                    if (!Session.IsHost && now - c.GoneAt > CreatureRules.ClaimSeconds) Revive(c, position, yaw);
                    continue;
                }
                if (c.Stored) continue;
                if (Session.IsHost)
                {
                    bool other = IsControlledByGuest(c) && c.Controller != sender, mine = c.Controller == sender;
                    if (IsPup(c))
                    {
                        if (_inHand.Contains(c.Handle) || !CreatureRules.MayLeadPup(c.OwnerId == sender, carried, mine && c.TargetCarried, other && c.TargetCarried)) continue;
                    }
                    // The host's own orders win, then the guest who came first.
                    else if (IsLed(c) || other) continue;
                    c.Controller = sender;
                    c.ControlUntil = now + CreatureRules.ClaimSeconds;
                }
                else if (controller == Session.LocalId || (controller == 0 && IsLed(c))) continue;
                else if (_inHand.Contains(c.Handle) && PlayerController.hand != null)
                {
                    // Its owner leads it until the host has heard that we hold it.
                    if (IsPup(c) && !carried) continue;
                    PlayerController.hand.ReleaseCarriedGAT(ToHandle(c.Handle)); // someone else has it
                    _inHand.Remove(c.Handle);
                    c.CarriedPass = 0;
                    c.LedAt = -100f;
                }
                if (!Session.IsHost) c.Controller = controller;
                c.Target = position;
                c.TargetYaw = yaw;
                c.TargetCarried = carried;
                c.TargetTime = now;
                if (carried || !IsPup(c) || IsOwn(c))
                {
                    c.Path = null;
                    c.Smooth = false;
                }
                else
                {
                    if (c.Path == null) c.Path = new PupPath();
                    c.Path.Add(sender, stamp, clock, position, yaw);
                }
                if (c.Targeted) continue;
                c.Targeted = true;
                _targets.Add(c);
            }
        }

        private void Revive(Creature c, Vector3 position, float yaw)
        {
            c.Gone = false;
            c.Handle = _gat.CreateInstance(Matrix4x4.TRS(position, Quaternion.Euler(0f, yaw, 0f), Vector3.one), c.Template, null).stableIndex;
            _byHandle[c.Handle] = c;
            c.Position = position;
            c.FullDue = c.Full;
        }

        private Creature Create(ushort id, int template, Vector3 position, float yaw, bool full)
        {
            yaw = Mathf.Repeat(yaw, 360f); // others refuse a creature that is turned further
            Handle handle = _gat.CreateInstance(Matrix4x4.TRS(position, Quaternion.Euler(0f, yaw, 0f), Vector3.one), template, null);
            Creature c = Add(id == CreatureRules.NoId ? FreeId(handle.stableIndex) : id, handle.stableIndex, template);
            c.Position = position;
            c.Yaw = yaw;
            c.Full = c.FullDue = full;
            return c;
        }

        private void Delete(Creature c)
        {
            bool gone = c.Gone, stored = c.Stored;
            Forget(c); // first, so that our own event is not sent
            if (stored)
            {
                if (!GameAccess.RemoveStoredCreature(c.Template, c.Handle) && _doomed.Count < 256) _doomed.Add(c);
            }
            else if (!gone) _gat.DeleteInstance(ToHandle(c.Handle));
        }

        /// <summary>Host: takes back a creature that a refused action had made.</summary>
        public void Undo(ushort id)
        {
            Creature c;
            if (_gat == null || !_byId.TryGetValue(id, out c)) return;
            Session.Actions.Note(Actions.Key(Actions.Creature, id), 0);
            Session.SendWorld(WriteRemove(id, 0));
            Delete(c);
        }

        /// <summary>Host: a refused action had used this creature up, so everybody gets a new one.</summary>
        public void GiveBack(Actions.UsedCreature used)
        {
            if (_gat == null || !Shared(used.Template)) return;
            Session.SendWorld(WriteCreated(Create(CreatureRules.NoId, used.Template, used.Position, 0f, false)));
        }

        private void ReadRemove(int sender, ByteReader reader)
        {
            ushort id = reader.UShort();
            int number = reader.Int();
            if (_gat == null) return;
            Creature c;
            _byId.TryGetValue(id, out c);
            if (Session.IsHost)
            {
                long key = Actions.Key(Actions.Creature, id);
                Actions.Record record = Session.Actions.Get(sender, number);
                if (c == null)
                {
                    // Somebody else was first, so what the guest got out of it does not count.
                    if (Session.Actions.Taken(key, sender)) Session.Actions.Refuse(record);
                    return;
                }
                if ((IsControlledByGuest(c) && c.Controller != sender && c.TargetCarried) || _inHand.Contains(c.Handle))
                    Session.Actions.Refuse(record);
                if (record.Refused)
                {
                    Session.Send(sender, WriteCreated(c).ToArray());
                    return;
                }
                Session.Actions.Note(key, sender);
                record.Add(new Actions.UsedCreature { Template = c.Template, Position = c.Position });
                Session.SendWorld(WriteRemove(id, number), sender);
            }
            if (c == null) return;
            if (_inHand.Remove(c.Handle) && PlayerController.hand != null) PlayerController.hand.ReleaseCarriedGAT(ToHandle(c.Handle));
            Delete(c);
        }

        private void ReadValue(int sender, ByteReader reader)
        {
            ushort id = reader.UShort();
            byte kind = reader.Byte();
            ushort value = reader.UShort();
            Creature c;
            if (kind > Soup || !_byId.TryGetValue(id, out c)) return;
            if (Session.IsHost) Session.SendWorld(WriteValue(id, kind, value), sender);
            if (kind == Soup)
            {
                c.Full = value != 0;
                c.FullDue = true;
                return;
            }
            short delta = (short)value;
            if (_utilities == null || c.Stored || c.Gone || (delta != 1 && delta != -1)) return;
            ushort handle = c.Handle;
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
            Creature c;
            if (_names == null || !_byId.TryGetValue(id, out c) || c.Stored || c.Gone) return;
            if (Session.IsHost && IsPup(c) && c.OwnerId != sender)
            {
                Session.Send(sender, WriteName(c).ToArray()); // only its owner names a pup
                return;
            }
            _names.SetName(ToHandle(c.Handle), name);
            if (Session.IsHost) Session.SendWorld(Protocol.Packet(PacketType.CreatureName).UShort(id).String(name), sender);
        }

        private ByteWriter WriteName(Creature c)
        {
            string name;
            _names.TryGetName(ToHandle(c.Handle), out name);
            return Protocol.Packet(PacketType.CreatureName).UShort(c.Id).String(name ?? "");
        }

        // The game asks for a name while a pup in the hand is patted. A friend's pup already has somebody who names it.
        private void KeepNames()
        {
            if (_names == null || PlayerController.hand == null) return;
            Handle held = PlayerController.hand.HandCarriedGAT;
            Creature c = held.isNull ? null : _byHandle[held.stableIndex];
            if (c != null && IsPup(c) && !IsOwn(c)) GameAccess.StopNaming(_names);
        }

        private static bool Plausible(Vector3 p, float yaw)
        {
            // Comparisons with NaN are false.
            return p.x > -WorldOffset && p.x < WorldOffset && p.z > -WorldOffset && p.z < WorldOffset && p.y > -64f && p.y < 512f
                && yaw >= -360f && yaw <= 360f;
        }

        // Item rain and litters make many at once, but not without end.
        private bool MayCreate(int sender)
        {
            Vector2 rate;
            float now = Time.unscaledTime;
            if (!_rates.TryGetValue(sender, out rate) || now - rate.x > CreatedWindow) rate = new Vector2(now, 0f);
            rate.y++;
            _rates[sender] = rate;
            return rate.y <= CreatedPerWindow && _gat.instanceCount < MaxInstances;
        }

        // Eating, picking and breeding are not building: creatures are not covered by guests_can_build.
        private void ReadCreated(int sender, ByteReader reader)
        {
            ushort first = reader.UShort();
            int template = reader.Byte();
            Vector3 position = reader.Vector3();
            float yaw = reader.Float();
            bool full = reader.Bool();
            if (!Session.IsHost)
            {
                if (_gat != null && first != CreatureRules.NoId && !_byId.ContainsKey(first) && Shared(template) && Plausible(position, yaw))
                    Create(first, template, position, yaw, full);
                return;
            }
            int number = reader.Int();
            if (_gat == null) return;
            Actions.Record record = Session.Actions.Get(sender, number);
            if (record.Refused || !Shared(template) || !Plausible(position, yaw) || !MayCreate(sender))
            {
                Session.Send(sender, WriteMapped(first, CreatureRules.NoId).ToArray());
                return;
            }
            Creature c = Create(CreatureRules.NoId, template, position, yaw, false);
            record.AddCreature(c.Id);
            Give(c, Session.FamilyOf(sender)); // for example hatched or bought by this player
            Session.Send(sender, WriteMapped(first, c.Id).ToArray());
            Session.SendWorld(WriteCreated(c), sender);
        }

        private void ReadMapped(ByteReader reader)
        {
            ushort mine = reader.UShort(), id = reader.UShort();
            Report report;
            if (_gat == null || Session.IsHost || !_reported.TryGetValue(mine, out report)) return;
            _reported.Remove(mine);
            if (id == CreatureRules.NoId)
            {
                if (!report.Gone) _gat.DeleteInstance(ToHandle(mine)); // refused
                return;
            }
            if (report.Gone)
            {
                Session.SendWorld(WriteRemove(id, report.Removed));
                return;
            }
            Creature copy;
            if (_byId.TryGetValue(id, out copy)) Delete(copy);
            if (_byHandle[mine] == null) Add(id, mine, report.Template);
        }

        private void ReadAnimal(int sender, ByteReader reader)
        {
            int item = reader.Int(), setting = reader.Byte();
            byte health = reader.Byte();
            RigidTransform body = Session.Items.BodyOf(item);
            if (body == null || !body.IsAlive || !GameAccess.SetConversion(body, setting, health)) return;
            _converted.Add(body);
            body.SetFrozen(true); // as the game does when it ties an animal
            if (Session.IsHost) Session.SendWorld(WriteAnimal(item, setting, health), sender);
        }

        /// <summary>Host: a guest left. Its creatures are the host's again.</summary>
        public void ReleaseOwner(int player)
        {
            _rates.Remove(player);
            for (int i = 0; i < _all.Count; i++)
            {
                if (_all[i].Controller != player) continue;
                _all[i].ControlUntil = 0f;
                _all[i].Controller = 0;
                _all[i].TargetTime = -100f;
            }
        }
    }
}
