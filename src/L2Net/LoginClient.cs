using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

namespace L2Net;

// Login through AuthGateD (port 2106): Init, GameGuard reply, RSA login, server list, server select.
// Port of L2Bot/l2bot/login.py. Opcodes (AuthGateD CClientPacket::m_PacketTable and the AuthD replies):
//   client 0x07 GameGuard, 0x00 login, 0x01 server list, 0x02 select server (AboutToPlay)
//   server 0x00 Init, 0x0b GameGuard ok, 0x03 LoginOk, 0x01 LoginFail, 0x02 blocked, 0x04 ServerList, 0x07 PlayOk, 0x06 PlayFail

public sealed class LoginException : Exception
{
    public LoginException(string message, int reason = 0) : base(message) => Reason = reason;
    public int Reason { get; }
}

public sealed record LoginResult(uint Uid, uint LoginKey, uint OneTimeKey, int ServerId, string GameHost, int GamePort);

public sealed record ServerEntry(int Id, string Ip, int Port);

public sealed class LoginClient : IDisposable
{
    private static readonly Dictionary<int, string> Reasons = new()
    {
        [2] = "неверный пароль", [3] = "неверный логин или пароль", [4] = "доступ запрещён", [7] = "аккаунт уже в игре",
    };

    private readonly TcpClient _tcp;
    private readonly NetworkStream _stream;
    private Blowfish _cipher = new(LoginCrypt.InitialKey());
    private uint _sessionId;

    public LoginClient(string host, int port = 2106, int timeoutMs = 15000)
    {
        Host = host;
        _tcp = new TcpClient { ReceiveTimeout = timeoutMs, SendTimeout = timeoutMs, NoDelay = true };
        _tcp.Connect(host, port);
        _stream = _tcp.GetStream();
    }

    public string Host { get; }
    public List<ServerEntry> Servers { get; } = new();

    public void Dispose() => _tcp.Dispose();

    private byte[] Receive()
    {
        var head = Net.ReadExact(_stream, 2);
        int size = BinaryPrimitives.ReadUInt16LittleEndian(head);
        return Net.ReadExact(_stream, size - 2);
    }

    private byte[] ReceivePacket()
    {
        var plain = _cipher.Decrypt(Receive());
        if (!LoginCrypt.VerifyChecksum(plain)) throw new LoginException("bad checksum in a packet from AuthGateD");
        return plain;
    }

    private void Send(byte[] body)
    {
        var data = _cipher.Encrypt(LoginCrypt.AddChecksum(body));
        var frame = new byte[data.Length + 2];
        BinaryPrimitives.WriteUInt16LittleEndian(frame, (ushort)frame.Length);
        data.CopyTo(frame, 2);
        _stream.Write(frame);
    }

    public LoginResult Login(string account, string password, int? serverId = null, string? gameHost = null)
    {
        // Init: static key, then the rolling XOR of EncryptPrimary.
        var init = new PacketReader(LoginCrypt.DecodeInit(_cipher.Decrypt(Receive())));
        if (init.C() != 0x00) throw new LoginException("expected Init from AuthGateD");
        _sessionId = init.UD();
        init.UD(); // auth protocol
        var modulus = LoginCrypt.UnscrambleModulus(init.B(128));
        init.B(16); // GameGuard query (zeros while GameGuard is off)
        var dynamicKey = init.B(16);
        _cipher = new Blowfish(dynamicKey);

        // GameGuard reply (opcode 0x07): optional on our server, the real client sends it.
        Send(new PacketWriter(0x07).D(_sessionId).B(new byte[16]).ToArray());
        var reply = ReceivePacket();
        if (reply[0] != 0x0B) throw new LoginException($"GameGuard reply refused (opcode 0x{reply[0]:x2})");

        // Login: RSA block with the account at 0x5E (14 bytes) and the password at 0x6C (16 bytes).
        var accountBytes = Encoding.ASCII.GetBytes(account);
        var passwordBytes = Encoding.ASCII.GetBytes(password);
        if (accountBytes.Length > 14 || passwordBytes.Length > 16) throw new LoginException("account is limited to 14 and password to 16 characters");
        var block = new byte[128];
        block[0x5B] = 0x24;
        accountBytes.CopyTo(block, 0x5E);
        passwordBytes.CopyTo(block, 0x6C);
        var encrypted = LoginCrypt.RsaEncryptRaw(block, modulus);
        Array.Clear(block);
        Send(new PacketWriter(0x00).B(encrypted).D(_sessionId).B(new byte[16]).D(0).H(0).C(0).ToArray());

        var r = new PacketReader(ReceivePacket());
        int opcode = r.C();
        if (opcode == 0x01)
        {
            int reason = r.C();
            throw new LoginException($"login refused, reason {reason} ({Reasons.GetValueOrDefault(reason, "?")})", reason);
        }
        if (opcode == 0x02) throw new LoginException($"account blocked (reason {r.D()})");
        if (opcode != 0x03) throw new LoginException($"unexpected login reply opcode 0x{opcode:x2}");
        uint uid = r.UD();
        uint loginKey = r.UD();

        // Server list: count, then rows of id, IPv4, port.
        Send(new PacketWriter(0x01).D(uid).D(loginKey).ToArray());
        reply = ReceivePacket();
        if (reply[0] == 0x04)
        {
            r = new PacketReader(reply, 1);
            int count = r.C();
            for (int i = 0; i < count && r.Left >= 9; i++)
            {
                int sid = r.C();
                var ip = r.B(4);
                int port = r.D();
                Servers.Add(new ServerEntry(sid, string.Join('.', ip), port));
            }
        }
        int chosen = serverId ?? (Servers.Count > 0 ? Servers[0].Id : 1);
        string host = gameHost ?? Host;
        int gamePort = 7777;
        foreach (var s in Servers)
        {
            if (s.Id == chosen)
            {
                host = gameHost ?? s.Ip;
                gamePort = s.Port;
            }
        }

        // Select the server (AboutToPlay).
        Send(new PacketWriter(0x02).D(uid).D(loginKey).C(chosen).ToArray());
        r = new PacketReader(ReceivePacket());
        opcode = r.C();
        if (opcode == 0x06) throw new LoginException($"server select refused, reason {r.C()}");
        if (opcode != 0x07) throw new LoginException($"unexpected select reply opcode 0x{opcode:x2}");
        uint oneTimeKey = r.UD();
        return new LoginResult(uid, loginKey, oneTimeKey, chosen, host, gamePort);
    }
}

internal static class Net
{
    public static byte[] ReadExact(Stream stream, int n)
    {
        var data = new byte[n];
        int read = 0;
        while (read < n)
        {
            int got = stream.Read(data, read, n - read);
            if (got <= 0) throw new IOException("the server closed the connection");
            read += got;
        }
        return data;
    }
}
