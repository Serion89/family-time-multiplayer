using System.Collections.Generic;
using GAT;
using Unity.Mathematics;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>
    /// Terrain heights and the ground effects map (bare soil, cut grass). The game applies edits one frame
    /// late and raises the event then, so changes from the network are recognised by their value, not by a flag.
    /// </summary>
    internal sealed class TerrainSync : SyncModule
    {
        private const float SendInterval = 0.1f;
        private const int MaxCells = 500;

        private struct EffectEdit { public float Cull, Mask; }

        private Heightfield _terrain;
        private readonly Dictionary<long, byte> _heights = new Dictionary<long, byte>();
        private readonly Dictionary<long, byte> _expectedHeights = new Dictionary<long, byte>();
        private readonly Dictionary<long, int> _expectedEffects = new Dictionary<long, int>();
        private readonly HashSet<long> _changedEffects = new HashSet<long>();
        private readonly Dictionary<long, EffectEdit> _effects = new Dictionary<long, EffectEdit>();
        private readonly List<long> _keys = new List<long>();
        private float _timer;
        private int _generation;

        public TerrainSync(Session session) : base(session) { }

        public override void Begin()
        {
            _terrain = World.heightfield;
            if (_terrain == null) return;
            _terrain.OnHeightfieldPointModified += OnHeight;
            _terrain.OnEffectsTexturePixelChange += OnEffect;
        }

        public override void End()
        {
            if ((object)_terrain != null)
            {
                _terrain.OnHeightfieldPointModified -= OnHeight;
                _terrain.OnEffectsTexturePixelChange -= OnEffect;
            }
            _terrain = null;
            _generation++;
            _heights.Clear();
            _expectedHeights.Clear();
            _expectedEffects.Clear();
            _changedEffects.Clear();
            _effects.Clear();
        }

        private static long Key(int x, int z) { return ((long)x << 32) | (uint)z; }
        private static int X(long key) { return (int)(key >> 32); }
        private static int Z(long key) { return (int)key; }

        private bool Contains(int x, int z)
        {
            return x >= -_terrain.MapWidth / 2 && z >= -_terrain.MapDepth / 2 && x < _terrain.MapWidth / 2 && z < _terrain.MapDepth / 2;
        }

        private void OnHeight(int2 cell, byte height)
        {
            long key = Key(cell.x, cell.y);
            byte expected;
            if (_expectedHeights.TryGetValue(key, out expected))
            {
                _expectedHeights.Remove(key);
                if (expected == height) return;
            }
            if (Session.IsLocalAction) _heights[key] = height;
        }

        private void OnEffect(int2 cell)
        {
            long key = Key(cell.x, cell.y);
            int count;
            if (_expectedEffects.TryGetValue(key, out count))
            {
                if (count > 1) _expectedEffects[key] = count - 1;
                else _expectedEffects.Remove(key);
                return;
            }
            if (Session.IsLocalAction && _changedEffects.Count < 4096) _changedEffects.Add(key);
        }

        public override void Tick(float dt)
        {
            _timer += dt;
            if (_timer < SendInterval || _terrain == null) return;
            _timer = 0f;
            while (_heights.Count > 0) SendHeights();
            ReadChangedEffects();
            while (_effects.Count > 0) SendEffects();
        }

        private void SendHeights()
        {
            TakeKeys(_heights.Keys);
            ByteWriter packet = Protocol.Packet(PacketType.Heights).UShort((ushort)_keys.Count);
            for (int i = 0; i < _keys.Count; i++)
            {
                packet.UShort((ushort)(short)X(_keys[i])).UShort((ushort)(short)Z(_keys[i])).Byte(_heights[_keys[i]]);
                _heights.Remove(_keys[i]);
            }
            Session.SendWorld(packet);
        }

        // The event only names the cell. Its value has to be read back from the GPU.
        private void ReadChangedEffects()
        {
            if (_changedEffects.Count == 0) return;
            TakeKeys(_changedEffects);
            int generation = _generation, reads = Mathf.Min(_keys.Count, 64);
            for (int i = 0; i < reads; i++)
            {
                long key = _keys[i];
                _changedEffects.Remove(key);
                _terrain.GetEffectsTexturePixel(X(key), Z(key), delegate (bool ok, float cull, float mask)
                {
                    if (ok && generation == _generation) _effects[key] = new EffectEdit { Cull = cull, Mask = mask };
                });
            }
        }

        private void SendEffects()
        {
            TakeKeys(_effects.Keys);
            ByteWriter packet = Protocol.Packet(PacketType.Effects).UShort((ushort)_keys.Count);
            for (int i = 0; i < _keys.Count; i++)
            {
                EffectEdit edit = _effects[_keys[i]];
                packet.UShort((ushort)(short)X(_keys[i])).UShort((ushort)(short)Z(_keys[i])).Float(edit.Cull).Float(edit.Mask);
                _effects.Remove(_keys[i]);
            }
            Session.SendWorld(packet);
        }

        private void TakeKeys(IEnumerable<long> source)
        {
            _keys.Clear();
            foreach (long key in source)
            {
                _keys.Add(key);
                if (_keys.Count == MaxCells) break;
            }
        }

        public override bool Handle(PacketType type, int sender, ByteReader reader)
        {
            if (type != PacketType.Heights && type != PacketType.Effects) return false;
            bool heights = type == PacketType.Heights;
            int size = heights ? 5 : 12;
            int count = reader.Count(size);
            bool allowed = MayBuild(sender);
            ByteWriter relay = Protocol.Packet(type).UShort((ushort)count);
            for (int i = 0; i < count; i++)
            {
                int x = (short)reader.UShort(), z = (short)reader.UShort();
                relay.UShort((ushort)(short)x).UShort((ushort)(short)z);
                if (heights)
                {
                    byte height = reader.Byte();
                    bool valid = _terrain != null && Contains(x, z);
                    byte current = valid ? _terrain.GetRawHeight(x, z) : height;
                    relay.Byte(allowed ? height : current);
                    if (!valid || !allowed || current == height) continue;
                    _expectedHeights[Key(x, z)] = height;
                    _heights.Remove(Key(x, z));
                    _terrain.SetRawHeight(x, z, height);
                }
                else
                {
                    float cull = Mathf.Clamp01(reader.Float()), mask = Mathf.Clamp01(reader.Float());
                    relay.Float(cull).Float(mask);
                    if (!allowed || _terrain == null || !Contains(x, z)) continue;
                    int expected;
                    _expectedEffects.TryGetValue(Key(x, z), out expected);
                    _expectedEffects[Key(x, z)] = expected + 1;
                    _terrain.SetEffectsTexturePixel(x, z, cull, mask);
                }
            }
            if (!Session.IsHost) return true;
            if (allowed) Session.SendWorld(relay, sender);
            else if (heights) Session.Send(sender, relay.ToArray()); // the old heights, which undo the edit
            return true;
        }
    }
}
