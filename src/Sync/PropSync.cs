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
        private readonly HashSet<uint> _changed = new HashSet<uint>();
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
        }

        private void OnChanged(uint cell)
        {
            if (Session.IsLocalAction) _changed.Add(cell);
        }

        public override void Tick(float dt)
        {
            _timer += dt;
            if (_timer < Interval || _changed.Count == 0 || _props == null) return;
            _timer = 0f;
            List<uint> cells = new List<uint>(MaxCells);
            foreach (uint cell in _changed)
            {
                cells.Add(cell);
                if (cells.Count == MaxCells) break;
            }
            for (int i = 0; i < cells.Count; i++) _changed.Remove(cells[i]);

            // The event does not say what the cell contains now, so ask the game (a GPU read, a few frames later).
            int generation = _generation;
            _props.GetPropCollisionInstances(cells, delegate (PropChunkManager.PropCollisionInstance[] found)
            {
                if (generation == _generation) SendCells(cells, found);
            }, true, delegate
            {
                if (generation != _generation) return;
                for (int i = 0; i < cells.Count; i++) _changed.Add(cells[i]);
            });
        }

        private void SendCells(List<uint> cells, PropChunkManager.PropCollisionInstance[] found)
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
                packet.UShort((ushort)(short)position.x).UShort((ushort)(short)position.z).Byte((byte)prop); // 0 = empty
            }
            Session.SendWorld(packet);
        }

        public override bool Handle(PacketType type, int sender, ByteReader reader)
        {
            if (type != PacketType.Props) return false;
            int count = reader.Count(5);
            bool allowed = MayBuild(sender);
            ByteWriter relay = Protocol.Packet(type).UShort((ushort)count);
            for (int i = 0; i < count; i++)
            {
                int x = (short)reader.UShort(), z = (short)reader.UShort(), prop = reader.Byte();
                relay.UShort((ushort)(short)x).UShort((ushort)(short)z).Byte((byte)prop);
                if (_props == null || prop > _props.PropMeshes.Count) continue;
                if (!allowed)
                {
                    // Send the guest what is really there.
                    if (Cell.IsCellCoordInBounds(new Vector3Int(x, 0, z))) _changed.Add(Cell.Pack(new Vector3Int(x, 0, z)));
                    continue;
                }
                uint2 cell = new uint2((uint)x, (uint)z);
                if (prop == 0) _props.RemoveProp(cell);
                else _props.AddProp(cell, _props.PropMeshes[prop - 1]);
            }
            if (Session.IsHost && allowed) Session.SendWorld(relay, sender);
            return true;
        }
    }
}
