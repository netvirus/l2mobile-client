using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

namespace L2Net;

// Login through AuthGateD / hAuthD (port 2106): Init, GameGuard reply, RSA login, server list, server select.
// Port of L2Bot/l2bot/login.py + hAuthD (D:\Proyectos\1HAUTHD - GF) for GF87.
//   AuthGateD: client 0x07 GG, 0x00 login, 0x01 server list, 0x02 select; server 0x00 Init, 0x0b GG ok, 0x03 LoginOk, 0x04 ServerList, 0x07 PlayOk
//   hAuthD GF (EULA): server list request is 0x05; AboutToPlay is D uid, D sid, D world; checksum is Delphi off-by-one (LoginCrypt.UseHAuthDChecksum).
//   OFF path: AboutToPlay → AuthD↔L2Server → PlayOk async (uMain ProcessPlayOk). Do not send EULA 0x04 (would desync LastID).

public sealed class LoginException : Exception
{
    public LoginException(string message, int reason = 0) : base(message) => Reason = reason;
    public int Reason { get; }
}

public sealed record LoginResult(uint Uid, uint LoginKey, uint OneTimeKey, int ServerId, string GameHost, int GamePort);

public sealed record ServerEntry(int Id, string Ip, int Port);

public sealed class LoginClient : IDisposable
{
    // LoginFail / PlayFail reason codes (retail client messages). 19 = TIME_LEFT_EXPIRED
    // («There is no time left on this account» / «no time server»), not ban.
    private static readonly Dictionary<int, string> Reasons = new()
    {
        [1] = "system error",
        [2] = "wrong password",
        [3] = "wrong login or password",
        [4] = "access denied",
        [5] = "account information incorrect",
        [6] = "access failed",
        [7] = "account already in use",
        [12] = "age restriction",
        [15] = "server overloaded",
        [16] = "server under maintenance",
        [17] = "temporary password must be changed",
        [18] = "usage term expired",
        [19] = "no time left on this account",
        [20] = "system error",
        [21] = "access failed",
        [30] = "weekly usage time finished",
    };

    private readonly TcpClient _tcp;
    private readonly NetworkStream _stream;
    private Blowfish _cipher = new(LoginCrypt.InitialKey());
    private uint _sessionId;

    public LoginClient(string host, int port = 2106, int timeoutMs = 20000)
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

    private byte[] ReceivePacket(string stage)
    {
        byte[] enc;
        try { enc = Receive(); }
        catch (Exception e) when (e is IOException or SocketException)
        {
            throw new LoginException($"{stage}: connection closed ({e.Message})");
        }
        var plain = _cipher.Decrypt(enc);
        if (!LoginCrypt.VerifyChecksum(plain))
            throw new LoginException($"{stage}: bad checksum in a packet from login server");
        // Drop the 8-byte checksum trailer for readers.
        return plain.AsSpan(0, plain.Length - 8).ToArray();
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
        bool hauth = LoginCrypt.UseHAuthDChecksum;

        // Init: static key, then EncodePrimary / InitXOR trailer (DecodeInit).
        byte[] initRaw;
        try { initRaw = Receive(); }
        catch (Exception e) when (e is IOException or SocketException)
        {
            throw new LoginException($"init: connection closed ({e.Message})");
        }
        var init = new PacketReader(LoginCrypt.DecodeInit(_cipher.Decrypt(initRaw)));
        if (init.C() != 0x00) throw new LoginException("init: expected Init opcode 0x00");
        _sessionId = init.UD();
        init.UD(); // auth protocol ($0000C621 on hAuthD)
        var modulus = LoginCrypt.UnscrambleModulus(init.B(128));
        init.B(16); // GameGuard query
        var dynamicKey = init.B(16);
        _cipher = new Blowfish(dynamicKey);

        // GameGuard reply (0x07).
        Send(new PacketWriter(0x07).D(_sessionId).B(new byte[16]).ToArray());
        var reply = ReceivePacket("gameguard");
        if (reply[0] != 0x0B) throw new LoginException($"gameguard: refused (opcode 0x{reply[0]:x2})");

        // RequestAuthLogin (0x00): RSA block — account at 0x5E (14), password at 0x6C (16); hAuthD reads last 34 bytes.
        var accountBytes = Encoding.ASCII.GetBytes(account);
        var passwordBytes = Encoding.ASCII.GetBytes(password);
        if (accountBytes.Length > 14 || passwordBytes.Length > 16)
            throw new LoginException("account is limited to 14 and password to 16 characters");
        var block = new byte[128];
        block[0x5B] = 0x24;
        accountBytes.CopyTo(block, 0x5E);
        passwordBytes.CopyTo(block, 0x6C);
        var encrypted = LoginCrypt.RsaEncryptRaw(block, modulus);
        Array.Clear(block);
        Send(new PacketWriter(0x00).B(encrypted).D(_sessionId).B(new byte[16]).D(0).H(0).C(0).ToArray());

        var r = new PacketReader(ReceivePacket("auth"));
        int opcode = r.C();
        if (opcode == 0x01)
        {
            // LoginFail: retail writeC(0x01)+writeD(reason); hAuthD may send a single byte — take low byte either way.
            int reason = r.Left >= 4 ? (int)(r.UD() & 0xFF) : r.C();
            throw new LoginException($"auth: login refused, reason {reason} ({Reasons.GetValueOrDefault(reason, "?")})", reason);
        }
        if (opcode == 0x02) throw new LoginException($"auth: account blocked (reason {r.D()})");
        if (opcode != 0x03) throw new LoginException($"auth: unexpected opcode 0x{opcode:x2}");
        uint uid = r.UD();
        // hAuthD EULA LoginOk second dword is session id (uMain.pas); AuthGateD uses a separate login key.
        uint loginKey = r.UD();
        if (hauth) loginKey = _sessionId;

        // Server list: AuthGateD 0x01; hAuthD 0x05 after LoginOk (do NOT send EULA 0x04 — desyncs LastID).
        Send(new PacketWriter(hauth ? 0x05 : 0x01).D(uid).D(loginKey).ToArray());
        reply = ReceivePacket("serverlist");
        if (reply[0] == 0x04)
        {
            if (hauth) ReadServerListHAuthD(reply);
            else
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
        }
        else throw new LoginException($"serverlist: unexpected opcode 0x{reply[0]:x2}");

        if (Servers.Count == 0) throw new LoginException("serverlist: empty (no worlds)");

        int chosen = serverId ?? Servers[0].Id;
        string host = gameHost ?? Host;
        int gamePort = 7777;
        foreach (var s in Servers)
        {
            if (s.Id == chosen)
            {
                // Prefer the public host the app was configured with; ServerList often advertises 127.0.0.1 / LAN.
                host = gameHost ?? (IsLoopbackOrPrivate(s.Ip) ? Host : s.Ip);
                gamePort = s.Port > 0 ? s.Port : 7777;
            }
        }
        if (gameHost is { Length: > 0 }) host = gameHost;
        else if (IsLoopbackOrPrivate(host)) host = Host;

        // AboutToPlay. hAuthD OFF: D uid, D sid, D worldId → AuthD waits for L2Server Key then PlayOk.
        if (hauth) Send(new PacketWriter(0x02).D(uid).D(_sessionId).D(chosen).ToArray());
        else Send(new PacketWriter(0x02).D(uid).D(loginKey).C(chosen).ToArray());
        r = new PacketReader(ReceivePacket("playok"));
        opcode = r.C();
        if (opcode == 0x06)
        {
            int reason = r.C();
            throw new LoginException($"playok: server select refused, reason {reason} ({Reasons.GetValueOrDefault(reason, "?")})", reason);
        }
        if (opcode != 0x07) throw new LoginException($"playok: unexpected opcode 0x{opcode:x2}");
        uint oneTimeKey = r.UD(); // Key from L2Server (hAuthD ProcessPlayOk)
        if (r.Left >= 4) r.UD(); // uid echo
        return new LoginResult(uid, loginKey, oneTimeKey, chosen, host, gamePort);
    }

    private static bool IsLoopbackOrPrivate(string ip)
    {
        if (ip is "127.0.0.1" or "localhost" or "0.0.0.0") return true;
        if (ip.StartsWith("10.", StringComparison.Ordinal)) return true;
        if (ip.StartsWith("192.168.", StringComparison.Ordinal)) return true;
        if (ip.StartsWith("169.254.", StringComparison.Ordinal)) return true;
        if (ip.StartsWith("172.", StringComparison.Ordinal) && System.Net.IPAddress.TryParse(ip, out var addr))
        {
            var b = addr.GetAddressBytes();
            return b.Length == 4 && b[1] is >= 16 and <= 31;
        }
        return false;
    }

    /// <summary>hAuthD SendServerList: C count, C lastWorld, then rows C id, D ip, D port, c c, H cur, H max, C status, D 0, C 0.</summary>
    private void ReadServerListHAuthD(byte[] reply)
    {
        var r = new PacketReader(reply, 1);
        int count = r.C();
        if (r.Left > 0) r.C(); // lastWorld
        for (int i = 0; i < count && r.Left >= 9; i++)
        {
            int sid = r.C();
            var ip = r.B(4);
            int port = r.D();
            if (r.Left >= 2) r.B(2);
            if (r.Left >= 2) r.H();
            if (r.Left >= 2) r.H();
            if (r.Left >= 1) r.C();
            if (r.Left >= 4) r.D();
            if (r.Left >= 1) r.C();
            Servers.Add(new ServerEntry(sid, string.Join('.', ip), port));
        }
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
