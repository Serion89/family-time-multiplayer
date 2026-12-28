using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using GAT;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>
    /// What is inside cauldrons and wells, and doors. The game has no events for the contents, so the small state
    /// tables are compared a few times per second. A guest sends what it changed; the host adds that to its own
    /// state and sends the result, which wins everywhere. The visible part follows from the state, so BuildSync
    /// does not send the swaps of station parts.
    /// </summary>
    internal sealed class StationSync : SyncModule
    {
        public const int Cauldron = 1, Well = 2, Door = 3, DoorGap = 4; // DoorGap: the frame shown while a door swings

        private const float Interval = 0.25f, Reach = 8f;

        private readonly Dictionary<BuildPart, int> _families = new Dictionary<BuildPart, int>();
        private readonly List<DoorBuildPartPair> _doors = new List<DoorBuildPartPair>();
        // What everybody agreed on last.
        private readonly Dictionary<(Vector3Int, BuildPart.Rotation), Pot> _pots = new Dictionary<(Vector3Int, BuildPart.Rotation), Pot>();
        private readonly Dictionary<Vector2Int, byte> _modes = new Dictionary<Vector2Int, byte>();
        private readonly List<(Vector3Int, BuildPart.Rotation)> _gone = new List<(Vector3Int, BuildPart.Rotation)>();
        private float _water, _timer;
        private int _hand;
        private int _soup; // bowls with soup at the last look

        public StationSync(Session session) : base(session) { }

        public override void Begin()
        {
            if (GameAccess.CanShareCauldrons && World.cauldronLogicManager != null)
            {
                foreach (BuildPart part in GameAccess.PotParts()) _families[part] = Cauldron;
                IDictionary pots = GameAccess.Pots;
                if (pots != null)
                    foreach (DictionaryEntry entry in pots)
                        _pots[((Vector3Int, BuildPart.Rotation))entry.Key] = GameAccess.ReadPot(entry.Value);
            }
            if (GameAccess.CanShareWells && World.waterWellLogicManager != null)
            {
                foreach (BuildPart part in GameAccess.WellParts()) _families[part] = Well;
                IDictionary wells = GameAccess.Wells;
                if (wells != null)
                    foreach (DictionaryEntry entry in wells)
                    {
                        Vector3Int cell;
                        byte mode;
                        GameAccess.ReadWell(entry.Value, out cell, out mode);
                        _modes[(Vector2Int)entry.Key] = mode;
                    }
                _water = GameAccess.WellWater;
            }
            _doors.AddRange(GameAccess.Doors());
            foreach (DoorBuildPartPair pair in _doors)
            {
                if (pair.closedState != null) _families[pair.closedState] = Door;
                if (pair.openState != null) _families[pair.openState] = Door;
                if (pair.noDoorState != null) _families[pair.noDoorState] = DoorGap;
            }
            _hand = HandNow();
            _soup = Session.Creatures.SoupCarried();
        }

        public override void End()
        {
            _families.Clear();
            _doors.Clear();
            _pots.Clear();
            _modes.Clear();
            _water = _timer = 0f;
        }

        /// <summary>Which kind of station a part belongs to, 0 for none.</summary>
        public int Family(BuildPart part)
        {
            int family;
            return part != null && _families.TryGetValue(part, out family) ? family : 0;
        }

        /// <summary>The part of a family that stands at a place, in whatever state it is.</summary>
        public BuildPart PartAt(int family, Vector3Int cell, BuildPart.Rotation rotation)
        {
            if (family == 0 || World.buildPartManager == null) return null;
            foreach (KeyValuePair<BuildPart, int> pair in _families)
                if (pair.Value == family && World.buildPartManager.IsBuildPartPlaced(pair.Key, cell, rotation)) return pair.Key;
            return null;
        }

        public override void Tick(float dt)
        {
            _timer += dt;
            if (_timer < Interval) return;
            _timer = 0f;
            if (Session.IsHost && !Session.HasGuests) return;
            bool byHand = HandNow() != _hand;
            TickPots(byHand);
            TickWells(byHand);
            _hand = HandNow();
            _soup = Session.Creatures.SoupCarried();
        }

        // Changes when the player, or a pup on the player's order, put something in or took something out.
        private int HandNow()
        {
            HandService hand = PlayerController.hand;
            if (hand == null) return 0;
            RigidTransform body = hand.HandCarriedRigid;
            int result = body == null ? 0 : RuntimeHelpers.GetHashCode(body);
            Handle creature = hand.HandCarriedGAT;
            if (!creature.isNull)
                result = result * 31 + creature.stableIndex * 2 + (World.commandService != null && World.commandService.BowlHasSoup(creature) ? 1 : 0) + 1;
            Template contents;
            int count;
            if (body != null && World.commandService != null && World.commandService.TryGetItemBucketContents(body, out contents, out count))
                result = result * 31 + count;
            return result * 31 + Session.Creatures.SoupCarried(); // also what the player's pups fetch
        }

        // ---- Cauldrons ----

        private void TickPots(bool byHand)
        {
            IDictionary pots = _families.Count == 0 || !GameAccess.CanShareCauldrons ? null : GameAccess.Pots;
            if (pots == null) return;
            foreach (DictionaryEntry entry in pots)
                Compare(((Vector3Int, BuildPart.Rotation))entry.Key, GameAccess.ReadPot(entry.Value), byHand);
            // A removed cauldron takes its contents with it.
            _gone.Clear();
            foreach ((Vector3Int, BuildPart.Rotation) key in _pots.Keys) if (!pots.Contains(key)) _gone.Add(key);
            for (int i = 0; i < _gone.Count; i++) _pots.Remove(_gone[i]);
        }

        private void Compare((Vector3Int, BuildPart.Rotation) key, Pot now, bool byHand)
        {
            Pot known;
            _pots.TryGetValue(key, out known);
            if (now.Same(known)) return;
            _pots[key] = now;
            if (Session.IsHost)
            {
                Session.SendWorld(WritePot(Start(key), now).Byte(0));
                return;
            }
            PlayerController player = World.playerController;
            bool near = player != null && (player.CachedInstancePosition - (Vector3)key.Item1).sqrMagnitude < Reach * Reach;
            // Pups also fetch soup far away from their player.
            bool served = StationMath.Taken(known, now) > 0 && Session.Creatures.SoupCarried() > _soup;
            bool mine = served || (byHand && near);
            Session.SendWorld(WritePot(WritePot(Start(key).Bool(mine), known), now));
        }

        // Sends what changed here and was not compared yet, before a remote state replaces it.
        private void Flush((Vector3Int, BuildPart.Rotation) key)
        {
            IDictionary pots = GameAccess.Pots;
            if (pots != null && pots.Contains(key)) Compare(key, GameAccess.ReadPot(pots[key]), HandNow() != _hand);
        }

        private static ByteWriter Start((Vector3Int, BuildPart.Rotation) key)
        {
            return Protocol.Packet(PacketType.Cauldron).Int(key.Item1.x).Int(key.Item1.y).Int(key.Item1.z).Byte((byte)key.Item2);
        }

        private static ByteWriter WritePot(ByteWriter writer, Pot pot)
        {
            int count = pot.Counts == null ? 0 : pot.Counts.Length;
            writer.Byte(pot.Recipe).Bool(pot.Water).Bool(pot.Wood).UShort((ushort)Mathf.Clamp(pot.Servings, 0, 65535)).Byte((byte)count);
            for (int i = 0; i < count; i++) writer.UShort((ushort)Mathf.Clamp(pot.Counts[i], 0, 65535));
            return writer;
        }

        private static Pot ReadPot(ByteReader reader)
        {
            Pot pot = new Pot { Recipe = reader.Byte(), Water = reader.Bool(), Wood = reader.Bool(), Servings = reader.UShort() };
            int count = reader.Byte();
            if (count > 16) throw new InvalidDataException("A cauldron has too many ingredients.");
            pot.Counts = new int[count];
            for (int i = 0; i < count; i++) pot.Counts[i] = reader.UShort();
            return pot;
        }

        private void ReadCauldron(int sender, ByteReader reader)
        {
            (Vector3Int, BuildPart.Rotation) key = (new Vector3Int(reader.Int(), reader.Int(), reader.Int()), (BuildPart.Rotation)(reader.Byte() & 3));
            bool additive = Session.IsHost && reader.Bool();
            Pot before = Session.IsHost ? ReadPot(reader) : default(Pot);
            Pot after = ReadPot(reader);
            if (!Session.IsHost) Session.Creatures.SpillSoup(reader.Byte());
            if (!GameAccess.CanShareCauldrons || World.cauldronLogicManager == null || !Cell.IsCellCoordInBounds(key.Item1)) return;
            BuildPart current = PartAt(Cauldron, key.Item1, key.Item2);
            if (current == null) return;
            Flush(key);
            current = PartAt(Cauldron, key.Item1, key.Item2);
            if (current == null) return;
            IDictionary pots = GameAccess.Pots;
            Pot here = pots != null && pots.Contains(key) ? GameAccess.ReadPot(pots[key]) : default(Pot);
            int missing = 0;
            if (Session.IsHost)
            {
                // Two players can take the last portion at the same moment. The host's own and the first guest keep it.
                if (additive) missing = StationMath.Missing(here, before, after);
                // A guest who may not build may still eat: only the portions it took count.
                if (!MayBuild(sender))
                {
                    int taken = before.Recipe == here.Recipe ? StationMath.Taken(before, after) : 0;
                    if (taken == 0)
                    {
                        Session.Send(sender, WritePot(Start(key), here).Byte(0).ToArray());
                        return;
                    }
                    before = after = here;
                    after.Servings = Mathf.Max(0, here.Servings - taken);
                    additive = true;
                }
                int[] need = GameAccess.PotNeeds(StationMath.Recipe(here, before, after));
                if (need == null) return;
                after = StationMath.Merge(here, before, after, additive, need, GameAccess.PotMaxServings(StationMath.Recipe(here, before, after)));
            }
            else
            {
                int[] need = GameAccess.PotNeeds(after.Recipe);
                if (need == null || need.Length != after.Counts.Length) return;
            }
            if (!after.Same(here) && !GameAccess.SetPot(key.Item1, key.Item2, current, after, here)) after = here;
            _pots[key] = after;
            // Everybody, also the sender: its own guess may differ from the result.
            if (!Session.IsHost) return;
            Session.SendWorld(WritePot(Start(key), after).Byte(0), sender);
            Session.Send(sender, WritePot(Start(key), after).Byte((byte)Mathf.Min(missing, 255)).ToArray());
        }

        // ---- Wells ----

        private void TickWells(bool byHand)
        {
            IDictionary wells = _families.Count == 0 || !GameAccess.CanShareWells ? null : GameAccess.Wells;
            if (wells == null) return;
            foreach (DictionaryEntry entry in wells)
            {
                Vector3Int cell;
                byte mode, known;
                GameAccess.ReadWell(entry.Value, out cell, out mode);
                _modes.TryGetValue((Vector2Int)entry.Key, out known);
                if (mode == known) continue;
                _modes[(Vector2Int)entry.Key] = mode; // only a player changes it
                Session.SendWorld(WriteMode(cell, mode));
            }
            float water = GameAccess.WellWater;
            if (Session.IsHost)
            {
                if (Mathf.Abs(water - _water) < 0.05f && water > 0.001f == _water > 0.001f) return;
                _water = water;
                Session.SendWorld(WriteWater(water));
            }
            else if (Mathf.Abs(water - _water) > 0.001f)
            {
                // A bucket takes exactly one portion; smaller differences come from the simulation.
                if (byHand && Mathf.Abs(water - _water) > 0.9f)
                {
                    Session.SendWorld(WriteWater(water - _water));
                    _water = water;
                }
                else GameAccess.SetWellWater(_water); // the host's simulation is the one that counts
            }
        }

        private static ByteWriter WriteMode(Vector3Int cell, byte mode)
        {
            return Protocol.Packet(PacketType.Well).Byte(0).Int(cell.x).Int(cell.y).Int(cell.z).Byte(mode);
        }

        private static ByteWriter WriteWater(float amount) { return Protocol.Packet(PacketType.Well).Byte(1).Float(amount); }

        private void ReadWell(int sender, ByteReader reader)
        {
            bool ready = GameAccess.CanShareWells && World.waterWellLogicManager != null;
            if (reader.Byte() == 1)
            {
                float amount = reader.Float();
                if (!ready || Mathf.Abs(amount) > 10000f) return;
                if (Session.IsHost)
                {
                    if (MayBuild(sender) || amount < 0f) GameAccess.SetWellWater(GameAccess.WellWater + amount);
                    _water = GameAccess.WellWater;
                    Session.SendWorld(WriteWater(_water));
                }
                else
                {
                    GameAccess.SetWellWater(amount);
                    _water = GameAccess.WellWater;
                }
                return;
            }
            Vector3Int cell = new Vector3Int(reader.Int(), reader.Int(), reader.Int());
            byte mode = reader.Byte();
            if (!ready || mode > (byte)WaterWellMode.OUT || !Cell.IsCellCoordInBounds(cell) || !HasWell(cell)) return;
            Vector2Int key = new Vector2Int(cell.x, cell.z);
            if (Session.IsHost && !MayBuild(sender))
            {
                byte mine;
                _modes.TryGetValue(key, out mine);
                Session.Send(sender, WriteMode(cell, mine).ToArray());
                return;
            }
            GameAccess.SetWellMode(cell, mode);
            _modes[key] = mode;
            if (Session.IsHost) Session.SendWorld(WriteMode(cell, mode), sender);
        }

        private bool HasWell(Vector3Int cell)
        {
            for (int i = 0; i < 4; i++) if (PartAt(Well, cell, (BuildPart.Rotation)i) != null) return true;
            return false;
        }

        // ---- Doors ----

        /// <summary>A door of this player finished opening or closing.</summary>
        public void SendDoor(Vector3Int cell, BuildPart.Rotation rotation, int from, int to)
        {
            Session.SendWorld(WriteDoor(cell, rotation, from, to));
        }

        private static ByteWriter WriteDoor(Vector3Int cell, BuildPart.Rotation rotation, int from, int to)
        {
            return Protocol.Packet(PacketType.Door).Int(cell.x).Int(cell.y).Int(cell.z).Byte((byte)rotation).UShort((ushort)from).UShort((ushort)to);
        }

        private void ReadDoor(int sender, ByteReader reader)
        {
            Vector3Int cell = new Vector3Int(reader.Int(), reader.Int(), reader.Int());
            BuildPart.Rotation rotation = (BuildPart.Rotation)(reader.Byte() & 3);
            int from = reader.UShort(), to = reader.UShort();
            BuildPartManager parts = World.buildPartManager;
            if (parts == null || from >= parts.BuildPartTemplates.Count || to >= parts.BuildPartTemplates.Count || !Cell.IsCellCoordInBounds(cell)) return;
            BuildPart was = parts.BuildPartTemplates[from], will = parts.BuildPartTemplates[to];
            DoorBuildPartPair pair = null;
            foreach (DoorBuildPartPair p in _doors)
                if ((p.closedState == was && p.openState == will) || (p.openState == was && p.closedState == will)) pair = p;
            if (pair == null) return;
            // Our own swinging door ends in the right state by itself, and sends it.
            if (!GameAccess.InTransition(cell, rotation))
            {
                BuildPart current = PartAt(Door, cell, rotation);
                if (current == null && Session.IsHost)
                {
                    Session.Build.Tell(sender, PacketType.BuildPart, false, to, cell, rotation); // the door was removed
                    return;
                }
                if (current != will && (current == null ? parts.CreateBuildPart(to, cell, rotation) : parts.TryReplaceBuildPart(current, cell, rotation, will))
                    && World.soundManager != null)
                    World.soundManager.PlayAudioGroup((Vector3)cell, will == pair.openState ? pair.openAudioGroup : pair.closeAudioGroup);
            }
            if (Session.IsHost) Session.SendWorld(WriteDoor(cell, rotation, from, to), sender);
        }

        public override bool Handle(PacketType type, int sender, ByteReader reader)
        {
            switch (type)
            {
                case PacketType.Cauldron: ReadCauldron(sender, reader); return true;
                case PacketType.Well: ReadWell(sender, reader); return true;
                case PacketType.Door: ReadDoor(sender, reader); return true;
                default: return false;
            }
        }
    }
}
