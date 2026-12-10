using System.Buffers.Binary;
using System.Text;

namespace L2Net;

// Packet builder and reader with the server's Assemble/Disassemble letters (L2Bot/l2bot/packets.py):
// c = byte, h = int16, d = int32, Q = int64, f = double, S = UTF-16LE string ending with 0, b = raw bytes.

public sealed class PacketWriter
{
    private readonly MemoryStream _buffer = new();

    public PacketWriter(int? opcode = null)
    {
        if (opcode is int op) C(op);
    }

    public PacketWriter C(int v) { _buffer.WriteByte((byte)v); return this; }

    public PacketWriter H(int v)
    {
        Span<byte> b = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)v);
        _buffer.Write(b);
        return this;
    }

    public PacketWriter D(long v)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, (uint)v);
        _buffer.Write(b);
        return this;
    }

    public PacketWriter Q(long v)
    {
        Span<byte> b = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(b, v);
        _buffer.Write(b);
        return this;
    }

    public PacketWriter F(double v)
    {
        Span<byte> b = stackalloc byte[8];
        BinaryPrimitives.WriteDoubleLittleEndian(b, v);
        _buffer.Write(b);
        return this;
    }

    public PacketWriter S(string text)
    {
        _buffer.Write(Encoding.Unicode.GetBytes(text));
        _buffer.WriteByte(0);
        _buffer.WriteByte(0);
        return this;
    }

    public PacketWriter B(ReadOnlySpan<byte> data) { _buffer.Write(data); return this; }

    public byte[] ToArray() => _buffer.ToArray();
}

public sealed class PacketReader
{
    private readonly byte[] _data;

    public PacketReader(byte[] data, int position = 0)
    {
        _data = data;
        Position = position;
    }

    public int Position { get; set; }
    public int Left => _data.Length - Position;

    private ReadOnlySpan<byte> Take(int n)
    {
        if (n < 0 || Position + n > _data.Length) throw new EndOfStreamException("packet too short");
        var span = _data.AsSpan(Position, n);
        Position += n;
        return span;
    }

    public byte C() => Take(1)[0];
    public short H() => BinaryPrimitives.ReadInt16LittleEndian(Take(2));
    public int D() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
    public uint UD() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
    public long Q() => BinaryPrimitives.ReadInt64LittleEndian(Take(8));
    /// <summary>NetPro `f`: float64. Use <see cref="E"/> for L2J writeF float32.</summary>
    public double F() => BinaryPrimitives.ReadDoubleLittleEndian(Take(8));
    /// <summary>L2J writeF / CharInfo collision: IEEE float32.</summary>
    public float E() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));
    public byte[] B(int n) => Take(n).ToArray();
    public void Skip(int n) => Take(n);

    public string S()
    {
        int end = Position;
        while (true)
        {
            if (end + 1 >= _data.Length) throw new EndOfStreamException("unterminated string");
            if (_data[end] == 0 && _data[end + 1] == 0) break;
            end += 2;
        }
        string text = Encoding.Unicode.GetString(_data, Position, end - Position);
        Position = end + 2;
        return text;
    }
}
