namespace L2Net;

/// <summary>
/// GF client opcode shuffle (MSVC LCG + Fisher–Yates) seeded by KeyPacket's trailing dword.
/// When the seed is non-zero, C→S opcodes are remapped before GameCipher. Equivalent wire to the
/// mistaken "post-crypt XOR constant" model for single-byte opcodes, because GC chaining makes
/// <c>encrypt([op^X|rest]) == encrypt([op|rest]) XOR X_all</c>.
/// </summary>
public sealed class OpcodeObfuscator
{
    // Classic GF/H5 sizes from public OpcodeObfuscator dumps (L2Tower / l2packets).
    public const int Size1 = 208;
    public const int Size2 = 0x68;
    public const int Size3 = 6;

    private readonly int[] _decode1;
    private readonly int[] _encode1;
    private readonly int[] _decode2;
    private readonly int[] _encode2;
    private uint _seed;

    public bool Enabled { get; }
    public uint Seed { get; }

    public OpcodeObfuscator(uint seed, int size1 = Size1, int size2 = Size2, int size3 = Size3,
        params int[] protect)
    {
        Seed = seed;
        if (seed == 0)
        {
            Enabled = false;
            _decode1 = _encode1 = _decode2 = _encode2 = Array.Empty<int>();
            return;
        }

        // Official GF / L2Tower / our PC AuthLogin wire: only CharacterSelect (0x12) and
        // NetPing (0xB1) stay identity. EnterWorld (0x11) and Ex (0xD0) MUST be shuffled —
        // forcing 0x11 identity makes the server decode it as another opcode (silent fail /
        // no UserInfo), while AuthLogin 0x2B still matched because protect-swaps rarely touch it.
        if (protect is null || protect.Length == 0)
            protect = new[] { 0x12, 0xB1 };

        _decode1 = Identity(size1);
        _decode2 = Identity(size2);
        var decode3 = Identity(size3);
        _seed = seed;
        Shuffle(_decode1);
        Shuffle(_decode2);
        Shuffle(decode3);
        foreach (int prot in protect)
        {
            if ((uint)prot <= (uint)size1)
                ProtectIdentity(_decode1, prot);
        }

        _encode1 = Invert(_decode1);
        _encode2 = Invert(_decode2);
        Enabled = true;
    }

    private static int[] Identity(int size)
    {
        var t = new int[size + 1];
        for (int i = 0; i <= size; i++) t[i] = i;
        return t;
    }

    private static int[] Invert(int[] decode)
    {
        var enc = new int[decode.Length];
        for (int i = 0; i < decode.Length; i++) enc[decode[i]] = i;
        return enc;
    }

    private static void ProtectIdentity(int[] table, int prot)
    {
        int loc = Array.IndexOf(table, prot);
        if (loc < 0 || loc == prot) return;
        (table[loc], table[prot]) = (table[prot], table[loc]);
    }

    private void Shuffle(int[] table)
    {
        for (int i = 1; i < table.Length; i++)
        {
            int k = PseudoRand() % (i + 1);
            (table[k], table[i]) = (table[i], table[k]);
        }
    }

    private int PseudoRand()
    {
        _seed = unchecked(_seed * 214013u + 2531011u);
        return (int)((_seed >> 16) & 0x7FFF);
    }

    public int Encode(int opcode)
    {
        if (!Enabled || (uint)opcode >= (uint)_encode1.Length) return opcode;
        return _encode1[opcode];
    }

    public int EncodeEx(int exOpcode)
    {
        if (!Enabled || (uint)exOpcode >= (uint)_encode2.Length) return exOpcode;
        return _encode2[exOpcode];
    }

    /// <summary>Mutate a C→S body in place: first byte, and for 0xD0 the following ushort LE.</summary>
    public void EncodeClientPacket(Span<byte> body)
    {
        if (!Enabled || body.Length == 0) return;
        byte op = body[0];
        if (op == 0x0E) return; // ProtocolVersion never obfuscated
        body[0] = (byte)Encode(op);
        if (op == 0xD0 && body.Length >= 3)
        {
            ushort ex = (ushort)(body[1] | (body[2] << 8));
            ushort enc = (ushort)EncodeEx(ex);
            body[1] = (byte)(enc & 0xFF);
            body[2] = (byte)(enc >> 8);
        }
    }
}
