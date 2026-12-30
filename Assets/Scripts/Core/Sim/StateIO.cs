// StateIO.cs 
// Manual deserialization for save states
// Byte order and field order are fixed so the state can always produce the same bytes

using System;

namespace DFIR.Core.Sim
{
    internal sealed class StateWriter
    {
        byte[] buffer; 
        int length; 
        public StateWriter(int capacity = 1024) {buffer = new byte [capacity];}
        public byte[] Buffer => buffer; 
        public int Length => length; 
        public void Reset() {length = 0;}

        void Ensure(int n)
        {
            if (length + n <= buffer.Length) return; 
            int size = Math.Max(16, buffer.Length * 2);
            while (size < length + n) size *= 2;
            Array.Resize(ref buffer, size);
        }

        public void Byte(byte v) { Ensure(1); buffer[length++] = v; }
        public void Bool(bool v) { Byte (v ? (byte)1 : (byte)0); }

        public void UShort(ushort v)
        {
            Ensure(2); 
            buffer[length++] = (byte)v; 
            buffer[length++] = (byte)(v >> 8);
        }

        public void Int(int v)
        {
            Ensure(4);
            buffer[length++] = (byte)v; 
            buffer[length++] = (byte)(v >> 8); 
            buffer[length++] = (byte)(v >> 16); 
            buffer[length++] = (byte)(v >> 24); 
        }

        public void UInt(uint v) { Int((int)v);}

        public byte[] ToArray()
        {
            var r = new byte[length];
            System.Buffer.BlockCopy(buffer, 0, r, 0, length);
            return r; 
        }
    }

    internal sealed class StateReader
    {
        readonly byte[] data; 
        int pos; 

        public StateReader(byte[] data) {this.data = data ?? throw new ArgumentNullException(nameof(data)); }

        void Need(int n)
        {
            if (pos + n > data.Length) throw new FormatException("Save state is truncated");
        }
        
        public byte Byte() { Need(1); return data[pos++]; }

        public bool Bool()
        {
            byte b = Byte();
            if (b > 1) throw new FormatException("Invalid bool in save state");
            return b == 1; 
        }

        public ushort UShort()
        {
            Need(2); 
            int v = data[pos] | (data[pos + 1] << 8);
            pos += 2; 
            return (ushort)v;
        }

        public int Int()
        {
            Need(4);
            int v = data[pos] | (data[pos + 1] << 8) | (data[pos + 2] << 16) | (data[pos + 3] << 24);
            pos += 4;
            return v; 
        }

        public uint UInt() { return (uint)Int();}

        public void ExpectEnd()
        {
            if (pos != data.Length) throw new FormatException("Save state has trailing data");
        }
    }
}