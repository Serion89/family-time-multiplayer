using System;
using System.IO;
using System.Text;
using Unity.Mathematics;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>Growable little-endian byte writer used for every packet.</summary>
    public sealed class ByteWriter
    {
        private byte[] _buffer = new byte[64];

        public int Length { get; private set; }

        private void Reserve(int count)
        {
            int needed = Length + count;
            if (needed <= _buffer.Length) return;
            int size = _buffer.Length * 2;
            while (size < needed) size *= 2;
            byte[] bigger = new byte[size];
            Buffer.BlockCopy(_buffer, 0, bigger, 0, Length);
            _buffer = bigger;
        }

        public ByteWriter Byte(byte value)
        {
            Reserve(1);
            _buffer[Length++] = value;
            return this;
        }

        public ByteWriter Bool(bool value) { return Byte(value ? (byte)1 : (byte)0); }

        public ByteWriter UShort(ushort value) { return Byte((byte)value).Byte((byte)(value >> 8)); }

        public ByteWriter Int(int value)
        {
            Reserve(4);
            _buffer[Length++] = (byte)value;
            _buffer[Length++] = (byte)(value >> 8);
            _buffer[Length++] = (byte)(value >> 16);
            _buffer[Length++] = (byte)(value >> 24);
            return this;
        }

        public ByteWriter Long(long value) { return Int((int)value).Int((int)(value >> 32)); }

        public ByteWriter Float(float value) { return Int((int)math.asuint(value)); }

        public ByteWriter String(string value)
        {
            byte[] raw = Encoding.UTF8.GetBytes(value ?? "");
            int length = Math.Min(raw.Length, 65535);
            UShort((ushort)length);
            return Bytes(raw, 0, length);
        }

        public ByteWriter Vector3(Vector3 v) { return Float(v.x).Float(v.y).Float(v.z); }

        public ByteWriter Quaternion(Quaternion q) { return Float(q.x).Float(q.y).Float(q.z).Float(q.w); }

        /// <summary>Raw bytes without a length prefix.</summary>
        public ByteWriter Bytes(byte[] data, int offset, int count)
        {
            Reserve(count);
            Buffer.BlockCopy(data, offset, _buffer, Length, count);
            Length += count;
            return this;
        }

        /// <summary>Bytes with a 4-byte length prefix. Read back with <see cref="ByteReader.Blob"/>.</summary>
        public ByteWriter Blob(byte[] data)
        {
            int count = data == null ? 0 : data.Length;
            Int(count);
            return count == 0 ? this : Bytes(data, 0, count);
        }

        public byte[] ToArray()
        {
            byte[] result = new byte[Length];
            Buffer.BlockCopy(_buffer, 0, result, 0, Length);
            return result;
        }
    }

    /// <summary>Bounds-checked reader. Malformed input throws <see cref="InvalidDataException"/>, never reads out of range.</summary>
    public sealed class ByteReader
    {
        private readonly byte[] _data;
        private int _position;

        public ByteReader(byte[] data, int offset = 0)
        {
            _data = data ?? new byte[0];
            _position = offset;
        }

        public int Remaining { get { return _data.Length - _position; } }

        private int Take(int count)
        {
            if (count < 0 || count > Remaining) throw new InvalidDataException("Packet is truncated.");
            int start = _position;
            _position += count;
            return start;
        }

        public byte Byte() { return _data[Take(1)]; }

        public bool Bool() { return Byte() != 0; }

        public ushort UShort()
        {
            int i = Take(2);
            return (ushort)(_data[i] | (_data[i + 1] << 8));
        }

        public int Int()
        {
            int i = Take(4);
            return _data[i] | (_data[i + 1] << 8) | (_data[i + 2] << 16) | (_data[i + 3] << 24);
        }

        public long Long()
        {
            uint low = (uint)Int();
            return ((long)Int() << 32) | low;
        }

        /// <summary>Reads a finite float. NaN and infinity are rejected because they corrupt physics and transforms.</summary>
        public float Float()
        {
            float value = math.asfloat((uint)Int());
            if (float.IsNaN(value) || float.IsInfinity(value)) throw new InvalidDataException("Packet contains an invalid number.");
            return value;
        }

        public string String()
        {
            int count = UShort();
            return Encoding.UTF8.GetString(_data, Take(count), count);
        }

        public Vector3 Vector3()
        {
            float x = Float(), y = Float(), z = Float();
            return new Vector3(x, y, z);
        }

        /// <summary>A velocity, limited to a speed the physics can handle.</summary>
        public Vector3 Velocity()
        {
            Vector3 v = Vector3();
            float speed = v.magnitude;
            return speed > 100f ? v * (100f / speed) : v;
        }

        public Quaternion Quaternion()
        {
            float x = Float(), y = Float(), z = Float(), w = Float();
            float length = x * x + y * y + z * z + w * w;
            if (length < 0.5f || length > 1.5f) return UnityEngine.Quaternion.identity;
            return new Quaternion(x, y, z, w);
        }

        public byte[] Bytes(int count)
        {
            int start = Take(count);
            byte[] result = new byte[count];
            Buffer.BlockCopy(_data, start, result, 0, count);
            return result;
        }

        public byte[] Blob() { return Bytes(Int()); }

        /// <summary>Reads an element count and checks that the packet is long enough to hold that many elements.</summary>
        public int Count(int bytesPerElement)
        {
            int count = UShort();
            if (count * bytesPerElement > Remaining) throw new InvalidDataException("Packet count is too large.");
            return count;
        }
    }
}
