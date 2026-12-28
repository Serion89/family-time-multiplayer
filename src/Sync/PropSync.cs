using System.Collections.Generic;
using GAT;
using Unity.Mathematics;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>Trees, bushes, rocks and planted seeds. One prop per terrain cell.</summary>
    internal sealed class PropSync : SyncModule
    {
        private const float Interval = 0.1f;
        private const int MaxCells = 256;

        private PropChunkManager _props;
        private readonly Dictionary<uint, int> _changed = new Dictionary<uint, int>(); // cell, action number
        private readonly HashSet<uint> _reading = new HashSet<uint>();
        private float _timer;
        private int _generation;

        public PropSync(Session session) : base(session) { }

        public override void Begin()
        {
            _props = World.propChunkManager;
            if (_props != null) _props.onPropChanged += OnChanged;
        }

        public override void End()
        {
            if ((object)_props != null) _props.onPropChanged -= OnChanged;
            _props = null;
            _generation++;
            _changed.Clear();
            _reading.Clear();
        }

        private void OnChanged(uint cell)
        {
            if (!Session.IsLocalAction) return;
            _changed[cell] = Session.Actions.Current;
            Session.Actions.Forget(Actions.Key(Actions.Prop, cell));
        }

        public override void Tick(float dt)
        {
            _timer += dt;
            if (_timer < Interval || _changed.Count == 0 || _props == null) return;
            _timer = 0f;
            List<uint> cells = new List<uint>(MaxCells);
            List<int> numbers = new List<int>(MaxCells);
            foreach (KeyValuePair<uint, int> pair in _changed)
            {
                cells.Add(pair.Key);
                numbers.Add(pair.Value);
                if (cells.Count == MaxCells) break;
            }
            for (int i = 0; i < cells.Count; i++)
            {
                _changed.Remove(cells[i]);
                _reading.Add(cells[i]);
            }

            // The event does not say what the cell contains now, so ask the game (a GPU read, a few frames later).
            int generation = _generation;
            _props.GetPropCollisionInstances(cells, delegate (PropChunkManager.PropCollisionInstance[] found)
            {
                if (generation != _generation) return;
                for (int i = 0; i < cells.Count; i++) _reading.Remove(cells[i]);
                SendCells(cells, numbers, found);
            }, true, delegate
            {
                if (generation != _generation) return;
                for (int i = 0; i < cells.Count; i++)
                {
                    _reading.Remove(cells[i]);
                    if (!_changed.ContainsKey(cells[i])) _changed[cells[i]] = numbers[i];
                }
            });
        }

        private void SendCells(List<uint> cells, List<int> numbers, PropChunkManager.PropCollisionInstance[] found)
        {
            Dictionary<uint, int> types = new Dictionary<uint, int>();
            for (int i = 0; i < found.Length; i++)
                types[Cell.Pack(new Vector3Int(found[i].worldX, 0, found[i].worldZ))] = found[i].typeIndex;
            ByteWriter packet = Protocol.Packet(PacketType.Props).UShort((ushort)cells.Count);
            for (int i = 0; i < cells.Count; i++)
            {
                Vector3Int position = Cell.Unpack(cells[i]);
                int prop;
                types.TryGetValue(Cell.Pack(new Vector3Int(position.x, 0, position.z)), out prop);
                // Number 0 marks a correction, which is nobody's doing.
                if (Takes(prop) && numbers[i] != 0) Session.Actions.Note(Actions.Key(Actions.Prop, cells[i]), Session.LocalId);
                Write(packet, position.x, position.z, prop, numbers[i]);
            }
            Session.SendWorld(packet);
        }

        // Something was taken from the cell: it is empty now, or a bush has lost its berries.
        private bool Takes(int prop)
        {
            return prop == 0 || (prop <= _props.PropMeshes.Count && GameAccess.FullBush(_props.PropMeshes[prop - 1]) != null);
        }

        // A guest who may not build may still pick berries, but only from a bush that has them.
        private void Pick(int sender, uint cell, int prop, int number)
        {
            EnvironmentMesh bush = GameAccess.FullBush(_props.PropMeshes[prop - 1]);
            int full = 0;
            for (int i = 0; full == 0 && i < _props.PropMeshes.Count; i++) if (_props.PropMeshes[i] == bush) full = i + 1;
            int generation = _generation;
            _props.GetPropCollisionInstances(new List<uint> { cell }, delegate (PropChunkManager.PropCollisionInstance[] found)
            {
                if (generation != _generation) return;
                Actions.Record record = Session.Actions.Get(sender, number);
                Vector3Int position = Cell.Unpack(cell);
                for (int i = 0; full > 0 && !record.Refused && i < found.Length; i++)
                {
                    if (found[i].typeIndex != full || found[i].worldX != position.x || found[i].worldZ != position.z) continue;
                    Session.Actions.Note(Actions.Key(Actions.Prop, cell), sender);
                    _props.AddProp(new uint2((uint)position.x, (uint)position.z), _props.PropMeshes[prop - 1]);
                    ByteWriter relay = Protocol.Packet(PacketType.Props).UShort(1);
                    Write(relay, position.x, position.z, prop, number);
                    Session.SendWorld(relay, sender);
                    return;
                }
                Session.Actions.Refuse(record);
                _changed[cell] = 0; // send the truth
            }, true);
        }

        private static void Write(ByteWriter packet, int x, int z, int prop, int number)
        {
            packet.UShort((ushort)(short)x).UShort((ushort)(short)z).Byte((byte)prop).Int(number); // prop 0 = empty
        }

        public override bool Handle(PacketType type, int sender, ByteReader reader)
        {
            if (type != PacketType.Props) return false;
            int count = reader.Count(9);
            bool allowed = MayBuild(sender);
            ByteWriter relay = Protocol.Packet(type).UShort(0);
            int relayed = 0;
            for (int i = 0; i < count; i++)
            {
                int x = (short)reader.UShort(), z = (short)reader.UShort(), prop = reader.Byte(), number = reader.Int();
                Vector3Int position = new Vector3Int(x, 0, z);
                if (_props == null || prop > _props.PropMeshes.Count || !Cell.IsCellCoordInBounds(position)) continue;
                uint packed = Cell.Pack(position);
                if (Session.IsHost)
                {
                    long key = Actions.Key(Actions.Prop, packed);
                    Actions.Record record = Session.Actions.Get(sender, number);
                    // The host is changing this cell right now, or somebody else has just emptied it.
                    bool takes = Takes(prop);
                    bool late = _changed.ContainsKey(packed) || _reading.Contains(packed) || (takes && Session.Actions.Taken(key, sender));
                    if (!allowed && !late && !record.Refused && prop > 0 && takes)
                    {
                        Pick(sender, packed, prop, number);
                        continue;
                    }
                    if (!allowed || late || record.Refused)
                    {
                        // Only a removal that came too late takes the rest of the action with it: what grows on its
                        // own changes on every machine and must not cost anybody anything.
                        if (!allowed || record.Refused || takes) Session.Actions.Refuse(record);
                        if (!_reading.Contains(packed) && !_changed.ContainsKey(packed)) _changed[packed] = 0; // send the truth
                        continue;
                    }
                    if (takes) Session.Actions.Note(key, sender);
                    else Session.Actions.Forget(key);
                    Write(relay, x, z, prop, number);
                    relayed++;
                }
                uint2 cell = new uint2((uint)x, (uint)z);
                if (prop == 0) _props.RemoveProp(cell);
                else _props.AddProp(cell, _props.PropMeshes[prop - 1]);
            }
            if (relayed > 0) Session.SendWorld(relay.SetUShort(1, (ushort)relayed), sender);
            return true;
        }
    }
}
