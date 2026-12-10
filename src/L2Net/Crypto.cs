using System.Buffers.Binary;
using System.Numerics;

namespace L2Net;

// Ciphers of the login (AuthGateD) and game (L2Server) connections, ported from L2Bot/l2bot/crypto.py.
// - Blowfish: AuthGateD/src/Blowfish.cpp (standard Blowfish, 32-bit halves loaded little-endian).
// - Init packet obfuscation: CBlowfishWrapper::EncryptPrimary (rolling sum XOR).
// - Checksum: CBlowfishWrapper::EncryptSecondary / DecryptSecondary.
// - RSA modulus scramble: CRSAKeyPool::GetNKey.
// - Game XOR cipher: Shared/src/Socket.cpp CSocket::Encrypt / SetKey / IncreaseKey.

public sealed class Blowfish
{
    private readonly uint[] _p = (uint[])Tables.BfP.Clone();
    private readonly uint[][] _s = new uint[4][];

    public Blowfish(ReadOnlySpan<byte> key)
    {
        for (int i = 0; i < 4; i++)
        {
            _s[i] = new uint[256];
            Array.Copy(Tables.BfS, i * 256, _s[i], 0, 256);
        }
        int n = key.Length, j = 0;
        for (int i = 0; i < 18; i++)
        {
            uint word = ((uint)key[j % n] << 24) | ((uint)key[(j + 1) % n] << 16) | ((uint)key[(j + 2) % n] << 8) | key[(j + 3) % n];
            _p[i] ^= word;
            j = (j + 4) % n;
        }
        uint left = 0, right = 0;
        for (int i = 0; i < 18; i += 2)
        {
            Encrypt(ref left, ref right);
            _p[i] = left;
            _p[i + 1] = right;
        }
        foreach (uint[] box in _s)
        {
            for (int i = 0; i < 256; i += 2)
            {
                Encrypt(ref left, ref right);
                box[i] = left;
                box[i + 1] = right;
            }
        }
    }

    private uint F(uint x) => ((_s[0][x >> 24] + _s[1][(x >> 16) & 0xFF]) ^ _s[2][(x >> 8) & 0xFF]) + _s[3][x & 0xFF];

    private void Encrypt(ref uint left, ref uint right)
    {
        for (int i = 0; i < 16; i++)
        {
            left ^= _p[i];
            right ^= F(left);
            (left, right) = (right, left);
        }
        (left, right) = (right, left);
        right ^= _p[16];
        left ^= _p[17];
    }

    private void Decrypt(ref uint left, ref uint right)
    {
        for (int i = 17; i > 1; i--)
        {
            left ^= _p[i];
            right ^= F(left);
            (left, right) = (right, left);
        }
        (left, right) = (right, left);
        right ^= _p[1];
        left ^= _p[0];
    }

    public byte[] Encrypt(ReadOnlySpan<byte> data) => Transform(data, true);

    public byte[] Decrypt(ReadOnlySpan<byte> data) => Transform(data, false);

    private byte[] Transform(ReadOnlySpan<byte> data, bool encrypt)
    {
        if (data.Length % 8 != 0) throw new ArgumentException("Blowfish data must be a multiple of 8 bytes");
        var output = new byte[data.Length];
        for (int i = 0; i < data.Length; i += 8)
        {
            uint left = BinaryPrimitives.ReadUInt32LittleEndian(data[i..]);
            uint right = BinaryPrimitives.ReadUInt32LittleEndian(data[(i + 4)..]);
            if (encrypt) Encrypt(ref left, ref right); else Decrypt(ref left, ref right);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(i), left);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(i + 4), right);
        }
        return output;
    }
}

public static class LoginCrypt
{
    // AuthGateD CClientSocket::GenerateInitialKey(0x4bd): the classic static Blowfish key.
    // For seed 0x4BD this equals hAuthD BlowfishKey 6B60CB5B82CE90B1CC2B6C556C6C6C6C (Einhasad GF).
    public const int InitSeed = 0x4BD;

    /// <summary>When true, checksum matches Delphi hAuthD (<c>uFunc.s2c</c>): pad to 8, XOR
    /// with the AnsiString off-by-one (<c>move(Pck[I*4])</c> → windows at -1,3,7… with a leading 0),
    /// then 8-byte trailer. AuthGateD / L2Net default uses align(body+4)+8 instead.</summary>
    public static bool UseHAuthDChecksum;

    public static byte[] InitialKey(int seed = InitSeed)
    {
        int low = seed & 0xFF, high = (seed >> 8) & 0xFF, mixed = low ^ high;
        var key = new byte[16];
        for (int i = 0; i < 3; i++)
        {
            uint value = Tables.GenMatrix[(i & 0xFF) ^ mixed] ^ Tables.GenMatrix[low] ^ Tables.GenMatrix[high];
            BinaryPrimitives.WriteUInt32LittleEndian(key.AsSpan(i * 4), value);
        }
        for (int i = 12; i < 16; i++) key[i] = (byte)'l';
        return key;
    }

    /// <summary>Undo EncryptPrimary on an already Blowfish-decrypted Init packet. Returns the packet body.</summary>
    public static byte[] DecodeInit(ReadOnlySpan<byte> plain)
    {
        var data = plain.ToArray();
        int aligned = data.Length - 8;
        int words = aligned / 4;
        uint rolling = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(aligned));
        for (int i = words - 1; i > 0; i--)
        {
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(i * 4)) ^ rolling;
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(i * 4), value);
            rolling -= value;
        }
        return data[..aligned];
    }

    /// <summary>Checksum before Blowfish. AuthGateD: pad to fit body+4, XOR aligned region, +8 trailer.
    /// hAuthD: pad body to 8, XOR with Delphi off-by-one windows, +8 trailer.</summary>
    public static byte[] AddChecksum(ReadOnlySpan<byte> body) =>
        UseHAuthDChecksum ? AddChecksumHAuthD(body) : AddChecksumAuthGateD(body);

    public static bool VerifyChecksum(ReadOnlySpan<byte> plain) =>
        UseHAuthDChecksum ? VerifyChecksumHAuthD(plain) : VerifyChecksumAuthGateD(plain);

    private static byte[] AddChecksumAuthGateD(ReadOnlySpan<byte> body)
    {
        int aligned = (body.Length + 4 + 7) & ~7;
        var data = new byte[aligned + 8];
        body.CopyTo(data);
        uint checksum = 0;
        for (int i = 0; i < aligned; i += 4) checksum ^= BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(i));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(aligned), checksum);
        return data;
    }

    private static bool VerifyChecksumAuthGateD(ReadOnlySpan<byte> plain)
    {
        int words = (plain.Length - 8) / 4;
        uint checksum = 0;
        for (int i = 0; i < words; i++) checksum ^= BinaryPrimitives.ReadUInt32LittleEndian(plain[(i * 4)..]);
        return BinaryPrimitives.ReadUInt32LittleEndian(plain[(words * 4)..]) == checksum;
    }

    /// <summary>hAuthD <c>uFunc.s2c</c> checksum (Delphi AnsiString <c>Pck[I*4]</c> off-by-one).</summary>
    private static byte[] AddChecksumHAuthD(ReadOnlySpan<byte> body)
    {
        int pad = (8 - (body.Length % 8)) % 8;
        int payload = body.Length + pad;
        var data = new byte[payload + 8];
        body.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(payload), ChecksumHAuthD(data.AsSpan(0, payload)));
        return data;
    }

    private static bool VerifyChecksumHAuthD(ReadOnlySpan<byte> plain)
    {
        if (plain.Length < 8 || plain.Length % 8 != 0) return false;
        int payload = plain.Length - 8;
        uint sum = ChecksumHAuthD(plain[..payload]);
        return BinaryPrimitives.ReadUInt32LittleEndian(plain[payload..]) == sum;
    }

    /// <summary>XOR of 4-byte windows at offsets -1,3,7,… with a synthetic leading 0x00
    /// (Delphi <c>move(Pck[I*4])</c> on a 1-based AnsiString).</summary>
    private static uint ChecksumHAuthD(ReadOnlySpan<byte> payload)
    {
        uint checksum = 0;
        int words = payload.Length / 4;
        for (int i = 0; i < words; i++)
        {
            int src = i * 4 - 1;
            uint y = 0;
            for (int b = 0; b < 4; b++)
            {
                int idx = src + b;
                byte v = idx < 0 ? (byte)0 : payload[idx];
                y |= (uint)v << (8 * b);
            }
            checksum ^= y;
        }
        return checksum;
    }

    public static BigInteger UnscrambleModulus(ReadOnlySpan<byte> scrambled)
    {
        var b = scrambled.ToArray();
        for (int i = 0x40; i < 0x80; i++) b[i] ^= b[i - 0x40];
        for (int i = 0; i < 4; i++) b[0x0D + i] ^= b[0x34 + i];
        for (int i = 0; i < 0x40; i++) b[i] ^= b[i + 0x40];
        for (int i = 0; i < 4; i++) (b[i], b[0x4D + i]) = (b[0x4D + i], b[i]);
        return new BigInteger(b, isUnsigned: true, isBigEndian: true);
    }

    /// <summary>Raw RSA (no padding) as CRSAKeyPool::Decrypt expects: 128 bytes in, 128 bytes out.</summary>
    public static byte[] RsaEncryptRaw(ReadOnlySpan<byte> block, BigInteger modulus, int exponent = 65537)
    {
        var value = BigInteger.ModPow(new BigInteger(block, isUnsigned: true, isBigEndian: true), exponent, modulus);
        var raw = value.ToByteArray(isUnsigned: true, isBigEndian: true);
        var output = new byte[128];
        raw.CopyTo(output, 128 - raw.Length);
        return output;
    }
}

/// <summary>CSocket XOR cipher. The 8-byte key comes from VersionCheck (server 0x2e).</summary>
public sealed class GameCipher
{
    private static readonly byte[] Static = { 0xC8, 0x27, 0x93, 0x01, 0xA1, 0x6C, 0x31, 0x97 };
    private readonly byte[] _key = new byte[16];

    public GameCipher(ReadOnlySpan<byte> key8)
    {
        key8[..8].CopyTo(_key);
        Static.CopyTo(_key, 8);
    }

    private void Advance(int length)
    {
        ulong position = BinaryPrimitives.ReadUInt64LittleEndian(_key.AsSpan(8));
        BinaryPrimitives.WriteUInt64LittleEndian(_key.AsSpan(8), position + (ulong)length);
    }

    public void Encrypt(Span<byte> data)
    {
        if (data.Length > 0)
        {
            data[0] ^= _key[0];
            for (int i = 1; i < data.Length; i++) data[i] ^= (byte)(_key[i & 15] ^ data[i - 1]);
        }
        Advance(data.Length);
    }

    public void Decrypt(Span<byte> data)
    {
        byte previous = 0;
        for (int i = 0; i < data.Length; i++)
        {
            byte encrypted = data[i];
            data[i] = (byte)(encrypted ^ _key[i & 15] ^ (i > 0 ? previous : 0));
            previous = encrypted;
        }
        Advance(data.Length);
    }
}
