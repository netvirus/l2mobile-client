using System.Buffers.Binary;
using System.IO;
using System.Net.Sockets;

namespace L2Net;

// Game connection to L2Server (port 7777) as the GoD Awakening client (revision 414, the server's native layouts).
// Port of L2Bot/l2bot/game.py. Client packets (L2Server/src/UserSocket.cpp L2_BIND_PACKET):
//   0x0e Version "d revision, b[256] client file key, d crc"; 0x2b Login; 0x12 CharacterSelect; 0x11 EnterWorld;
//   0x0f MoveToLocation; 0x1f Action; 0x01 Attack; 0x39 MagicSkillUse; 0x49 Say2; 0xb1 NetPing; 0x3a Appearing.

public sealed class GameException : Exception
{
    public GameException(string message) : base(message) { }
}

/// <summary>A character of the selection screen: appearance and worn items come with the list.</summary>
public sealed record CharacterSlot(int Slot, string Name, int Id, int Level, int Class, int Sex = 0, int Race = 0, int Face = 0,
    int HairStyle = 0, int HairColor = 0, int[]? Items = null, int DeleteTime = 0, double Hp = 0, double MaxHp = 0, double Mp = 0,
    double MaxMp = 0, long Sp = 0, double ExpPercent = 0, int Vitality = 0, int Karma = 0, long Xp = 0);

/// <summary>A class the server lets a new character start with (NewCharacter 0x0D): the race and the stat limits
/// (STR, DEX, CON, INT, WIT, MEN: maximum, recommended, minimum).</summary>
public sealed record ClassTemplate(int Race, int Class, int[] Stats)
{
    public int Recommended(int stat) => Stats[stat * 3 + 1];
}

public sealed class GameClient : IDisposable
{
    /// <summary>Revision sent in VersionCheck. 4140 = the GoD 414 layouts and the mobile client kind on our server
    /// (extra packets such as ExMobileSetEnchant); a server without that kind refuses it and the client retries with
    /// 414 (see <see cref="RevisionRefused"/>). For Gracia Final / NetPro use <c>87</c> via <see cref="ConfigureProtocol"/>.</summary>
    public static int ClientRevision = 4140;
    public const int GodRevision = 414;
    public const int Gf87Revision = 87;

    /// <summary>Active protocol profile: <c>414</c> (GoD) or <c>87</c>/<c>gf87</c> (Gracia Final).</summary>
    public static string ProtocolId { get; private set; } = "414";
    public static bool IsGf87 => ProtocolId is "87" or "gf87";

    /// <summary>CliExt wire (checksum + XOR). Diego: VPS [CliExt] Enabled=0 — leave OFF.</summary>
    public static bool UseCliExt { get; set; }

    /// <summary>Must match ServerExt.ini [CliExt] Version when UseCliExt is on (Diego: v6 worked, v4 did not).</summary>
    public static int CliExtVersion { get; set; } = 6;

    /// <summary>Legacy diagnostic: after GameCipher on C→S, XOR every byte.
    /// Superseded by <see cref="OpcodeObfuscator"/> (KeyPacket seed). Keep 0 unless L2_POST_XOR is set.
    /// The old 0xA6/0x0C “constants” were <c>0x2B ^ encode(0x2B)</c> for that session’s seed — not a cipher key.</summary>
    public static byte PostCryptXor { get; set; }

    /// <summary>GF87 AuthLogin: if true, send PC layout 59B (extra D 0x52). If false, stock SdddddQ 55B.</summary>
    public static bool UsePcAuthLogin59 { get; set; }

    /// <summary>Select embedded packet schema + handshake revision. Call before connecting.
    /// GF87: hAuthD login checksum. CliExt OFF by default; set L2_CLIEXT=1 for Version=6 diagnostic
    /// (Diego: v4 failed on PC, v6 worked when briefly enabled).</summary>
    public static void ConfigureProtocol(string id)
    {
        id = (id ?? "414").Trim().ToLowerInvariant();
        UseCliExt = Environment.GetEnvironmentVariable("L2_CLIEXT") is "1" or "true" or "yes";
        CliExtVersion = 6;
        if (int.TryParse(Environment.GetEnvironmentVariable("L2_CLIEXT_VERSION"), out int ver) && ver is 4 or 6)
            CliExtVersion = ver;
        PostCryptXor = 0;
        UsePcAuthLogin59 = false;

        if (id is "87" or "gf87")
        {
            ProtocolId = "87";
            ClientRevision = Gf87Revision;
            LoginCrypt.UseHAuthDChecksum = true;
            // Live PC CliExt=0: 59B uid-first + D(0x52). Opcode shuffle from KeyPacket seed (not post-XOR).
            UsePcAuthLogin59 = Environment.GetEnvironmentVariable("L2_AUTH_PC59") is not "0" and not "false";
            PostCryptXor = 0;
            var xorEnv = Environment.GetEnvironmentVariable("L2_POST_XOR");
            if (!string.IsNullOrWhiteSpace(xorEnv))
            {
                if (xorEnv is "0" or "off" or "false") PostCryptXor = 0;
                else if (xorEnv.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                    PostCryptXor = Convert.ToByte(xorEnv, 16);
                else if (byte.TryParse(xorEnv, out byte xb)) PostCryptXor = xb;
            }
            if (Environment.GetEnvironmentVariable("L2_XOR_A6") is "1" or "true" or "yes") PostCryptXor = 0xA6;
        }
        else
        {
            ProtocolId = "414";
            ClientRevision = 4140;
            LoginCrypt.UseHAuthDChecksum = false;
        }
    }

    // XOR-"00000035" blob from GF Engine.dll / l2.exe / L2Server.exe (identical). Stock VersionPacket
    // compares the decoded 256 bytes to g_nClientFileDecryptionKey ("invalid nkey" if mismatch).
    private const string EncryptedClientKey =
        "97df398472ddf737ef0a0cd17e8d172f0fef1661a38a8ae1d6e829bc1c6e4c3cfc19292dda9ef90175e46e7394a18850" +
        "b6417d03be6eea274d3ed1dde5b5d7bde72cc0a0b71d03608655633881793a02c9a67d9ef2b45eb7c08d4be329083ce" +
        "450e68f7867b6749314d40511d09bc5744551baa86a89dc38123dc1668fd72d83";

    public static readonly byte[] ClientKey = EncryptedClientKey.Select((ch, i) => (byte)(ch ^ "00000035"[i % 8])).ToArray();

    /// <summary>Client language sent at login: the server answers with its HTML of that language (8 Russian, 1 English).</summary>
    public static int Language = 1;

    public const int SayAll = 0, SayShout = 1, SayTell = 2, SayParty = 3, SayClan = 4;

    private readonly TcpClient _tcp;
    private readonly NetworkStream _stream;
    private readonly object _sendLock = new();
    private GameCipher? _in, _out;
    private OpcodeObfuscator? _opcodeObf;
    private readonly CliExtWire _cliExt = new();
    private Thread? _reader;
    private volatile bool _running;
    private bool _gfInvLogged, _gfSkillLogged;

    public GameClient(string host, int port, LoginResult login, string account)
    {
        Login = login;
        Account = account;
        // Short SendTimeout: a bad C→S packet must not freeze the Godot main thread for 15s on Write.
        _tcp = new TcpClient { ReceiveTimeout = 30000, SendTimeout = 3000, NoDelay = true };
        _tcp.Connect(host, port);
        _stream = _tcp.GetStream();
    }

    public LoginResult Login { get; }
    public string Account { get; }
    public Protocol Protocol { get; set; } = Protocol.LoadEmbedded(ProtocolId);
    public World World { get; private set; } = new();

    /// <summary>Raised on the reader thread when the server returned to the character selection (after Restart).</summary>
    public event Action? ReturnedToLobby;

    /// <summary>The client's "Перезапуск": back to the character selection on the same connection.</summary>
    public void Restart() => Send(new PacketWriter(0x57).ToArray());
    public List<CharacterSlot> Characters { get; } = new();
    public bool Running => _running;

    /// <summary>Raised on the reader thread for every server packet after the world was updated.</summary>
    public event Action<Packet, byte[]>? PacketReceived;
    public event Action<string>? Disconnected;

    public void Dispose()
    {
        _running = false;
        _tcp.Dispose();
    }

    private byte[] Receive()
    {
        var head = Net.ReadExact(_stream, 2);
        int size = BinaryPrimitives.ReadUInt16LittleEndian(head);
        var body = Net.ReadExact(_stream, size - 2);
        _in?.Decrypt(body);
        return body;
    }

    public void Send(byte[] body)
    {
        lock (_sendLock)
        {
            // CliExt (Enabled=1): checksum + GameCipher + CliExt XOR.
            // GF87 CliExt=0: obfuscate C→S opcodes from KeyPacket seed, then GameCipher.
            // Optional L2_POST_XOR is a legacy wire-equivalent hack (op^X via cipher chain) — leave 0.
            bool cliExt = UseCliExt && _out is not null && body.Length > 0 && body[0] != 0x0E;
            if (cliExt) body = _cliExt.AppendChecksum(body);
            bool gameCrypt = _out is not null;
            if (!cliExt && IsGf87 && gameCrypt && _opcodeObf is { Enabled: true } && body.Length > 0)
                _opcodeObf.EncodeClientPacket(body);
            _out?.Encrypt(body);
            if (cliExt) CliExtWire.Xor(body, CliExtVersion);
            else if (IsGf87 && gameCrypt && PostCryptXor != 0)
            {
                for (int i = 0; i < body.Length; i++) body[i] ^= PostCryptXor;
            }
            var frame = new byte[body.Length + 2];
            BinaryPrimitives.WriteUInt16LittleEndian(frame, (ushort)frame.Length);
            body.CopyTo(frame, 2);
            try { _stream.Write(frame); }
            catch (Exception e) when (_running && e is System.IO.IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
            {
                // the connection dropped (broken pipe): not a crash. Closing the socket ends the reader, which raises Disconnected
                // and starts the automatic reconnect.
                World.DebugLog?.Invoke("send failed: " + e.Message);
                try { _tcp.Close(); } catch (Exception) { }
            }
        }
    }

    /// <summary>Version, key, login: fills Characters (the selection screen).</summary>
    public void Connect()
    {
        // ProtocolVersion 0x0E: d revision + b[256] ClientKey + d crc.
        // PC GF87 trail is LE 0x601F5D11 (wire bytes 11 5D 1F 60); GoD keeps 0.
        int versionTrail = IsGf87 ? unchecked((int)0x601F5D11) : 0;
        Send(new PacketWriter(0x0E).D(ClientRevision).B(ClientKey).D(versionTrail).ToArray());
        PacketReader r;
        try { r = new PacketReader(Receive()); }
        catch (Exception) when (ClientRevision != GodRevision && !IsGf87)
        { throw new RevisionRefused(ClientRevision); }
        catch (Exception e)
        { throw new GameException($"version: connection closed ({e.Message})"); }
        byte verOp = r.C();
        if (verOp != 0x2E) throw new GameException($"version: expected VersionCheck, got 0x{verOp:x2}");
        byte ok = r.C();
        if (ok != 1)
        {
            if (ClientRevision != GodRevision && !IsGf87) throw new RevisionRefused(ClientRevision);
            throw new GameException($"version: server refused revision {ClientRevision}");
        }
        var key = r.B(8);
        _in = new GameCipher(key);
        _out = new GameCipher(key);

        // KeyPacket tail (GF): D(1) D(1) C(0) D(seed). Non-zero seed → client opcode shuffle.
        _opcodeObf = null;
        if (IsGf87)
        {
            try
            {
                r.D(); r.D(); r.C();
                uint seed = unchecked((uint)r.D());
                _opcodeObf = new OpcodeObfuscator(seed);
                if (Environment.GetEnvironmentVariable("L2_DEBUG_PACKETS") == "1")
                    World.DebugLog?.Invoke($"KeyPacket seed=0x{seed:x8} obf={_opcodeObf.Enabled} authOp=0x{_opcodeObf.Encode(0x2B):x2}");
            }
            catch (Exception)
            {
                _opcodeObf = null;
            }
        }

        // RequestLogin 0x2B (AuthLogin).
        // Live PC CliExt=0: SddddddQ 59B uid-first + D(0x52) + Q0; opcode obfuscated then GameCipher.
        // GoD 414: SdddddQd (uid-first + trailing D0).
        string account = Account.Trim().ToLowerInvariant();
        PacketWriter login;
        if (IsGf87)
        {
            login = new PacketWriter(0x2B).S(account)
                .D(Login.Uid).D(Login.OneTimeKey).D(Login.Uid).D(Login.LoginKey)
                .D(Language);
            if (UsePcAuthLogin59) login.D(0x52);
            login.Q(0);
        }
        else
        {
            login = new PacketWriter(0x2B).S(account)
                .D(Login.Uid).D(Login.OneTimeKey).D(Login.Uid).D(Login.LoginKey)
                .D(Language).Q(0).D(0);
        }
        if (Environment.GetEnvironmentVariable("L2_DEBUG_PACKETS") == "1")
        {
            int obfOp = _opcodeObf is { Enabled: true } ? _opcodeObf.Encode(0x2B) : 0x2B;
            World.DebugLog?.Invoke($"AuthLogin 0x2B→0x{obfOp:x2} account={account} gf={(IsGf87 ? (UsePcAuthLogin59 ? "59+0x52" : "55") : "414")} postXor=0x{PostCryptXor:x2} uid={Login.Uid} play={Login.OneTimeKey} sid={Login.LoginKey} len={login.ToArray().Length}");
        }
        Send(login.ToArray());
        try
        {
            var body = WaitAny(30000, 0x09, 0x0A);
            if (body[0] == 0x0A)
            {
                int reason = body.Length > 1 ? body[1] : -1;
                string hint = reason switch
                {
                    1 => "system error",
                    2 => "password mismatch",
                    7 => "account already in use",
                    19 or 0x13 => "no time left on this account",
                    _ => "?",
                };
                throw new GameException($"authlogin refused (0x0A reason {reason} ({hint}))");
            }
            ReadCharacters(Protocol.Decode(body));
        }
        catch (Exception e) when (e is not GameException)
        {
            throw new GameException($"charlist: {e.Message}");
        }
    }

    private void ReadCharacters(Packet list)
    {
        Characters.Clear();
        int slot = 0;
        foreach (var row in list.FirstList())
        {
            int Num(string key) => (int)(Protocol.AsLong(row.GetValueOrDefault(key)) ?? 0);
            double Dbl(string key) => row.GetValueOrDefault(key) is { } v ? (v is double d ? d : Protocol.AsLong(v) ?? 0) : 0;
            var items = row.GetValueOrDefault("Paperdoll") is List<object> worn
                ? worn.Select(v => (int)(Protocol.AsLong(v) ?? 0)).Where(i => i > 0).ToArray() : Array.Empty<int>();
            long xp = Protocol.AsLong(row.GetValueOrDefault("XP")) ?? 0;
            int level = Num("Level");
            double pct = Dbl("Level percent");
            if (pct > 0 && pct <= 1.0) pct *= 100;
            else if (pct <= 0) pct = ExpCurve.Percent(level, xp);
            Characters.Add(new CharacterSlot(slot++, row.GetValueOrDefault("Name") as string ?? "", Num("Character ID"), level,
                Num("Class"), Num("Sex"), Num("Race"), Num("Face"), Num("Hair style"), Num("Hair color"), items, Num("Deletion time"),
                Dbl("HP"), Dbl("Max HP"), Dbl("MP"), Dbl("Max MP"), Protocol.AsLong(row.GetValueOrDefault("SP")) ?? 0, pct, Num("Vitality"), Num("Karma"), xp));
        }
        MaxCharacters = (int)list.Long("Max character count", 7);
        if (!list.Ok) throw new GameException($"CharacterSelectionInfo layout mismatch: {list.Error}");
    }

    /// <summary>Character slots of the account (from the selection list).</summary>
    public int MaxCharacters { get; private set; } = 7;
    /// <summary>The classes a new character can start with (RequestTemplates).</summary>
    public List<ClassTemplate> Templates { get; } = new();

    private byte[] WaitAny(int timeoutMs, params int[] opcodes)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            var body = Receive();
            if (body.Length > 0 && Array.IndexOf(opcodes, body[0]) >= 0) return body;
            if (body.Length > 0 && body[0] == 0xD9) Pong(body);
        }
        throw new GameException("timeout waiting for the server");
    }

    /// <summary>NewCharacter (0x13): the classes and stat limits of a new character (answer 0x0D: "cd" count, then per class
    /// "dd" race, class and 18 stats: STR DEX CON INT WIT MEN as maximum, recommended, minimum).</summary>
    public void RequestTemplates()
    {
        Send(new PacketWriter(0x13).ToArray());
        var body = WaitAny(15000, 0x0D, 0x0E);
        if (body[0] == 0x0E) throw new GameException("the server does not allow creating characters now");
        var r = new PacketReader(body, 1);
        int count = r.D();
        Templates.Clear();
        for (int i = 0; i < count; i++)
        {
            int race = r.D(), cls = r.D();
            var stats = new int[18];
            for (int k = 0; k < 18; k++) stats[k] = r.D();
            Templates.Add(new ClassTemplate(race, cls, stats));
        }
    }

    /// <summary>CharacterCreate (0x0C). Returns 0 when created (the list Characters is renewed) or the server's reason:
    /// 1 too many characters, 2 the name is taken, 3 too long, 4 forbidden characters, 5 creation is closed, 7 mixed
    /// alphabets, 8 no free slot, 0 anything else.</summary>
    public int CreateCharacter(string name, int race, int sex, int cls, int hairStyle, int hairColor, int face, ClassTemplate t)
    {
        // the server takes the recommended stats of the class itself; the fields must be inside the limits
        Send(new PacketWriter(0x0C).S(name).D(race).D(sex).D(cls).D(t.Recommended(3)).D(t.Recommended(0)).D(t.Recommended(2))
            .D(t.Recommended(5)).D(t.Recommended(1)).D(t.Recommended(4)).D(hairStyle).D(hairColor).D(face).ToArray());
        var body = WaitAny(30000, 0x0F, 0x10);
        if (body[0] == 0x10) return body.Length >= 5 ? new PacketReader(body, 1).D() : 0;
        ReadCharacters(Protocol.Decode(WaitAny(30000, 0x09)));
        return 0;
    }

    /// <summary>CharacterDelete (0x0D): the server answers 0x1D and sends the list again, or 0x1E.</summary>
    public bool DeleteCharacter(int slot)
    {
        Send(new PacketWriter(0x0D).D(slot).ToArray());
        var body = WaitAny(30000, 0x1D, 0x1E);
        if (body[0] == 0x1E) return false;
        ReadCharacters(Protocol.Decode(WaitAny(30000, 0x09)));
        return true;
    }

    /// <summary>Select a character and enter the world; the reader thread starts and UserInfo fills World.Me.</summary>
    public void EnterWorld(int slot, int timeoutMs = 30000)
    {
        // NetPro RequestGameStart: d slot, h0, d0, d0, d0 (19B). Opcode 0x12 is identity in the GF shuffle.
        Send(new PacketWriter(0x12).D(slot).H(0).D(0).D(0).D(0).ToArray());
        var selectedRaw = WaitFor(0x0B);
        var selected = Protocol.Decode(selectedRaw);
        World.Me.Name = selected.Str("Name");
        World.Me.ObjectId = (int)selected.Long("Character ID");
        World.Me.X = (int)selected.Long("Location X");
        World.Me.Y = (int)selected.Long("Location Y");
        World.Me.Z = (int)selected.Long("Location Z");
        if (World.Me.ObjectId == 0)
            throw new GameException("CharacterSelected charId=0 (select failed)");

        // OFF GF: KeyInit AND CharacterSelected both carry the opcode-shuffle seed at the tail.
        // After 0x0B the server re-inits its decode table; without re-applying here, encode(0x11)
        // lands on a wrong handler (CacheD RequestDeletePet / charId 0 / account_id 0).
        if (IsGf87)
            MaybeReseedObfuscationFromCharacterSelected(selectedRaw);

        // EnterWorld body: empty is accepted by stock OFF when CliExt=0; 104B tracert+GG via L2_ENTERWORLD_104=1.
        var enter = new PacketWriter(0x11);
        if (Environment.GetEnvironmentVariable("L2_ENTERWORLD_104") is "1" or "true" or "yes")
            enter.B(new byte[104]);
        if (Environment.GetEnvironmentVariable("L2_DEBUG_PACKETS") == "1")
            World.DebugLog?.Invoke($"CharacterSelected len={selectedRaw.Length} id={World.Me.ObjectId} enc11=0x{_opcodeObf?.Encode(0x11) ?? 0x11:x2} enterBody={enter.ToArray().Length - 1}");
        Send(enter.ToArray());
        _tcp.ReceiveTimeout = 0;
        _running = true;
        string? disconnectReason = null;
        void OnDisc(string r) => disconnectReason = r;
        Disconnected += OnDisc;
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = "l2net-reader" };
        _reader.Start();
        try
        {
            if (!World.InWorld.Wait(timeoutMs))
                throw new GameException(disconnectReason is { Length: > 0 }
                    ? $"no UserInfo after EnterWorld (disconnected: {disconnectReason})"
                    : "no UserInfo within 30 s after EnterWorld");
            // GF87: re-ask bag/skills in case the first S→C lists arrived before handlers were ready
            // or were dropped on a previous layout mismatch.
            if (IsGf87)
            {
                try { RequestItemList(); } catch (Exception) { }
                try { RequestSkillList(); } catch (Exception) { }
            }
        }
        finally { Disconnected -= OnDisc; }
    }

    /// <summary>Re-build the C→S opcode shuffle from CharacterSelected's trailing dword when it looks like a seed.</summary>
    private void MaybeReseedObfuscationFromCharacterSelected(byte[] selectedRaw)
    {
        if (selectedRaw.Length < 5) return;
        uint seed = BinaryPrimitives.ReadUInt32LittleEndian(selectedRaw.AsSpan(selectedRaw.Length - 4));
        uint prev = _opcodeObf?.Seed ?? 0;
        // Trailing 0 = stock GF padding after Class — keep KeyPacket table.
        // Accept same-as-KeyPacket, or a wide random seed (class ids are << 0x10000).
        bool lookLikeSeed = seed != 0 && (seed == prev || seed > 0x10000);
        if (!lookLikeSeed)
        {
            if (Environment.GetEnvironmentVariable("L2_DEBUG_PACKETS") == "1")
                World.DebugLog?.Invoke($"CharacterSelected tail=0x{seed:x8} (keep KeyPacket seed=0x{prev:x8})");
            return;
        }
        _opcodeObf = new OpcodeObfuscator(seed);
        if (Environment.GetEnvironmentVariable("L2_DEBUG_PACKETS") == "1")
            World.DebugLog?.Invoke($"CharacterSelected reseed 0x{prev:x8}→0x{seed:x8} enc11=0x{_opcodeObf.Encode(0x11):x2}");
    }

    private byte[] WaitFor(int opcode, int timeoutMs = 30000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            var body = Receive();
            if (body.Length > 0 && body[0] == opcode) return body;
            if (body.Length > 0 && body[0] == 0xD9) Pong(body);
        }
        throw new GameException($"timeout waiting for opcode 0x{opcode:x2}");
    }

    private void ReadLoop()
    {
        string reason = "closed";
        try
        {
            while (_running)
            {
                var body = Receive();
                if (body.Length == 0) continue;
                Dispatch(body);
            }
        }
        catch (Exception e)
        {
            reason = e.Message;
        }
        finally
        {
            bool wasRunning = _running;
            _running = false;
            if (wasRunning) Disconnected?.Invoke(reason);
        }
    }

    private void Dispatch(byte[] body)
    {
        // debug: every packet for a while after a test action (L2_ACTION)
        if (World.TraceUntil > DateTime.Now) World.AttackLog?.Invoke($"{DateTime.Now:HH:mm:ss.fff} trace {Convert.ToHexString(body.AsSpan(0, Math.Min(body.Length, 48)))} len={body.Length}");
        // ExMobileSetEnchant (FE 0F01, 'chdd': player object id, armor set enchant), sent only to the mobile client
        // kind (revision 4140): the set glow of other players
        if (body.Length >= 11 && body[0] == 0xFE && body[1] == 0x01 && body[2] == 0x0F)
        {
            int oid = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(3)), set = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(7));
            lock (World.Sync) { World.SetEnchants[oid] = set; if (World.Objects.TryGetValue(oid, out var who)) who.SetEnchant = set; }
            return;
        }
        if (body[0] == 0x33) { try { World.OnHfAttack(body); return; } catch (Exception) { } }
        if (body[0] == 0xB6) { try { World.OnHfPetStatus(body); return; } catch (Exception) { } }
        if (body[0] == 0xB7) { try { World.OnPetDelete(body); return; } catch (Exception) { } }
        // skill enchanting (414): FE 2A / FE 5E / FE A7. In GF87 FE:A7 is ExBR_GamePoint — do not decode as enchant.
        if (body.Length >= 4 && body[0] == 0xFE && body[2] == 0x00 && body[1] is 0x2A or 0x5E)
        { try { World.OnEnchantSkill(body); return; } catch (Exception) { } }
        if (!IsGf87 && body.Length >= 4 && body[0] == 0xFE && body[2] == 0x00 && body[1] == 0xA7)
        { try { World.OnEnchantSkill(body); return; } catch (Exception) { } }
        // FE F9 ExAcquirableSkillListByClass: GoD skill tab; often absent on GF — skip hard-decode on GF87
        if (!IsGf87 && body.Length >= 7 && body[0] == 0xFE && body[1] == 0xF9 && body[2] == 0x00) { try { World.OnLearnableSkills(body); return; } catch (Exception) { } }
        if (body[0] == 0xA6) { try { World.OnTutorial(body); return; } catch (Exception) { } }   // TutorialShowHtml: .premium and the other voiced commands' windows
        if (body[0] == 0xF3) { try { World.OnConfirmDlg(body); return; } catch (Exception e) { World.AttackLog?.Invoke($"confirm fail {e.Message} raw={Convert.ToHexString(body)}"); } }
        if (body[0] == 0x62) { try { World.OnSystemMessage(body); return; } catch (Exception e) { World.AttackLog?.Invoke($"sysmsg fail {e.Message} raw={Convert.ToHexString(body)}"); } }
        // GF87: ItemList / InventoryUpdate / NpcHtml — try chronicle layouts before GoD schema.
        if (IsGf87 && body[0] is 0x11 or 0x21)
        {
            try
            {
                if (GfWire.TryParseItems(body, inventoryUpdate: body[0] == 0x21) is { } parsed)
                {
                    GfWire.ApplyItemList(World, parsed.Rows, replace: body[0] == 0x11);
                    int eq = parsed.Rows.Count(r => r.Equipped != 0);
                    // Log once per session for ItemList (InventoryUpdate is frequent — never spam chat).
                    if (body[0] == 0x11 && !_gfInvLogged)
                    {
                        _gfInvLogged = true;
                        World.DebugLog?.Invoke($"GF ItemList layout={parsed.Layout} {parsed.Detail} equipped={eq}");
                        lock (World.Sync)
                        {
                            World.Chat.Add(new ChatLine(DateTime.Now, -1, "", $"[GF] Inventario: {parsed.Rows.Count} ítems ({eq} equipados)", "#7fc8ff"));
                            if (World.Chat.Count > 200) { World.Chat.RemoveAt(0); World.ChatRemoved++; }
                        }
                    }
                    else
                        World.DebugLog?.Invoke($"GF {((body[0] == 0x11) ? "ItemList" : "InvUpd")} layout={parsed.Layout} {parsed.Detail} equipped={eq}");
                    PacketReceived?.Invoke(new Packet { Opcode = $"0x{body[0]:X2}", Name = body[0] == 0x11 ? "ItemList" : "InventoryUpdate", Ok = true, Raw = body }, body);
                    return;
                }
                // Do NOT fall through to GoD schema — partial decode clears the bag to (0/80).
                string hex = Convert.ToHexString(body.AsSpan(0, Math.Min(body.Length, 64)));
                World.DebugLog?.Invoke($"GF ItemList/InvUpd no layout fit len={body.Length} hex={hex}");
                try
                {
                    string dump = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "L2Mobile", body[0] == 0x11 ? "gf_itemlist.bin" : "gf_invupd.bin");
                    Directory.CreateDirectory(Path.GetDirectoryName(dump)!);
                    File.WriteAllBytes(dump, body);
                    World.DebugLog?.Invoke($"GF wrote {dump}");
                }
                catch (Exception) { }
                if (body[0] == 0x11)
                {
                    lock (World.Sync)
                    {
                        World.Chat.Add(new ChatLine(DateTime.Now, -1, "", $"[GF] ItemList sin layout len={body.Length} — mirá packets.log", "#ff7c7c"));
                        if (World.Chat.Count > 200) { World.Chat.RemoveAt(0); World.ChatRemoved++; }
                    }
                }
                PacketReceived?.Invoke(new Packet { Opcode = $"0x{body[0]:X2}", Name = body[0] == 0x11 ? "ItemList" : "InventoryUpdate", Ok = false, Error = "gf layout miss", Raw = body }, body);
                return;
            }
            catch (Exception e) { World.DebugLog?.Invoke($"GF ItemList fail {e.Message}"); }
        }
        if (IsGf87 && body[0] == 0x4A)
        {
            try
            {
                if (GfWire.TryParseSay2(body) is { } say)
                {
                    string sender = say.Sender;
                    string text = say.Text;
                    string color = "#b09b79";
                    if (say.SysMsgId > 0 && text.Length == 0)
                    {
                        var (resolved, c) = World.FormatSystemMessage?.Invoke(say.SysMsgId, new List<object>()) ?? ($"#{say.SysMsgId}", "#b09b79");
                        text = resolved;
                        color = c;
                    }
                    lock (World.Sync)
                    {
                        if (say.Oid != 0 && sender.Length == 0 && World.Objects.TryGetValue(say.Oid, out var talker))
                            sender = talker.Name;
                        // L2OFF GM "HTML: grabner001.htm" path spam — drop always.
                        if (!sender.Equals("HTML", StringComparison.OrdinalIgnoreCase))
                        {
                            World.Chat.Add(new ChatLine(DateTime.Now, say.Chat, sender, text, color));
                            if (World.Chat.Count > 200) { World.Chat.RemoveAt(0); World.ChatRemoved++; }
                        }
                    }
                    World.DebugLog?.Invoke($"GF Say2 type={say.Chat} from '{sender}' sm={say.SysMsgId}: {text}");
                    PacketReceived?.Invoke(new Packet { Opcode = "0x4A", Name = "Say2", Ok = true, Raw = body }, body);
                    return;
                }
            }
            catch (Exception e) { World.DebugLog?.Invoke($"GF Say2 fail {e.Message}"); }
        }
        // GF MagicSkillUse 0x48: hard-parse so skill FX still fire when the schema leftover-fails.
        if (IsGf87 && body[0] == 0x48)
        {
            try
            {
                if (GfWire.TryParseMagicSkillUse(body) is { } msu)
                {
                    lock (World.Sync)
                    {
                        World.Actions.Add((msu.Caster, msu.Skill, msu.HitMs, 0, msu.Target));
                        if (World.Objects.TryGetValue(msu.Caster, out var caster) && msu.Target != msu.Caster)
                            caster.Target = msu.Target;
                        if (msu.Caster == World.Me.ObjectId && msu.Reuse > 0)
                            World.SkillReady[msu.Skill] = DateTime.Now.AddMilliseconds(msu.Reuse);
                    }
                    World.AttackLog?.Invoke($"{DateTime.Now:HH:mm:ss.fff} gf-msu skill={msu.Skill} caster={msu.Caster} target={msu.Target} hit={msu.HitMs}");
                    PacketReceived?.Invoke(new Packet { Opcode = "0x48", Name = "MagicSkillUse", Ok = true, Raw = body }, body);
                    return;
                }
            }
            catch (Exception e) { World.DebugLog?.Invoke($"GF MagicSkillUse fail {e.Message}"); }
        }
        if (IsGf87 && body[0] == 0x19)
        {
            try
            {
                if (GfWire.TryParseNpcHtml(body) is { } html)
                {
                    lock (World.Sync) World.Dialog = (html.NpcOid, html.Html, World.Dialog.Version + 1);
                    World.DebugLog?.Invoke($"GF NpcHtml npc={html.NpcOid} htmlLen={html.Html.Length}");
                    PacketReceived?.Invoke(new Packet { Opcode = "0x19", Name = "NpcHtmlMessage", Ok = true, Raw = body }, body);
                    return;
                }
                World.DebugLog?.Invoke($"GF NpcHtml no fit len={body.Length} hex={Convert.ToHexString(body.AsSpan(0, Math.Min(body.Length, 48)))}");
            }
            catch (Exception e) { World.DebugLog?.Invoke($"GF NpcHtml fail {e.Message}"); }
        }
        if (IsGf87 && body[0] == 0x5F)
        {
            try
            {
                if (GfWire.TryParseSkillList(body) is { } skills)
                {
                    GfWire.ApplySkillList(World, skills);
                    World.DebugLog?.Invoke($"GF SkillList n={skills.Count}");
                    if (!_gfSkillLogged)
                    {
                        _gfSkillLogged = true;
                        lock (World.Sync)
                        {
                            World.Chat.Add(new ChatLine(DateTime.Now, -1, "", $"[GF] Skills: {skills.Count}", "#7fc8ff"));
                            if (World.Chat.Count > 200) { World.Chat.RemoveAt(0); World.ChatRemoved++; }
                        }
                    }
                    PacketReceived?.Invoke(new Packet { Opcode = "0x5F", Name = "SkillList", Ok = true, Raw = body }, body);
                    return;
                }
                World.DebugLog?.Invoke($"GF SkillList no layout len={body.Length} hex={Convert.ToHexString(body.AsSpan(0, Math.Min(body.Length, 48)))}");
                try
                {
                    string dump = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "L2Mobile", "gf_skilllist.bin");
                    Directory.CreateDirectory(Path.GetDirectoryName(dump)!);
                    File.WriteAllBytes(dump, body);
                }
                catch (Exception) { }
                lock (World.Sync)
                {
                    World.Chat.Add(new ChatLine(DateTime.Now, -1, "", $"[GF] SkillList sin layout len={body.Length}", "#ff7c7c"));
                    if (World.Chat.Count > 200) { World.Chat.RemoveAt(0); World.ChatRemoved++; }
                }
                PacketReceived?.Invoke(new Packet { Opcode = "0x5F", Name = "SkillList", Ok = false, Error = "gf layout miss", Raw = body }, body);
                return; // avoid GoD schema wiping / partial garbage
            }
            catch (Exception e) { World.DebugLog?.Invoke($"GF SkillList fail {e.Message}"); }
        }
        if (body[0] == 0x21) World.AttackLog?.Invoke($"{DateTime.Now:HH:mm:ss.fff} invupd raw={Convert.ToHexString(body)}");
        if (body[0] is 0xA2 or 0xBF or 0xE1 && body.Length >= 7) { try { World.OnStoreMsg(body, 1); return; } catch (Exception) { } }
        if (body.Length >= 9 && body[0] == 0xFE && body[1] == 0x80 && body[2] == 0x00) { try { World.OnStoreMsg(body, 3); return; } catch (Exception) { } }
        // FE 84 bookmarks is a 414-era layout; on GF87 leave it to the schema (name-only / unknown)
        if (!IsGf87 && body.Length >= 15 && body[0] == 0xFE && body[1] == 0x84 && body[2] == 0x00) { try { World.OnBookmarks(body); return; } catch (Exception) { } }
        if (body[0] == 0x9C && body.Length >= 9) { try { World.OnPartyRooms(body); return; } catch (Exception) { } }
        // ExAskCoupleAction (FE BB 'dd'): a couple social (dance for two...) asked of me: action, who asks
        if (!IsGf87 && body.Length >= 11 && body[0] == 0xFE && body[1] == 0xBB && body[2] == 0x00)
        {
            int action = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(3)), asker = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(7));
            lock (World.Sync) World.Invite = ($"couple:{action}:{asker}", World.Objects.TryGetValue(asker, out var who) ? who.Name : "?", World.Invite.Version + 1);
            return;
        }
        if (body[0] == 0x54) { try { World.OnSkillLaunched(body); return; } catch (Exception e) { World.AttackLog?.Invoke($"launched fail {e.Message} raw={Convert.ToHexString(body)}"); } }
        if (body[0] == 0xB2)
        {
            // PetInfo comes in the HF form, which the 414 table misreads (shifted fields): read it by the server's format
            try { World.OnHfPetInfo(body); return; } catch (Exception) { }
        }
        var packet = Protocol.Decode(body);
        World.OnPacket(packet);
        switch (body[0])
        {
            case 0xD9:
                Pong(body);
                break;
            case 0x09: // CharacterSelectionInfo after Restart: leave the world, the selection is shown again
                ReadCharacters(packet);
                _running = false;
                World = new World();
                ReturnedToLobby?.Invoke();
                return;
            case 0x22: // TeleportToLocation of me: show the character at the new place.
                if (packet.Long("Actor OID") == World.Me.ObjectId) Send(new PacketWriter(0x3A).ToArray());
                break;
        }
        PacketReceived?.Invoke(packet, body);
    }

    private void Pong(byte[] body) => Send(new PacketWriter(0xB1).D(new PacketReader(body, 1).D()).D(0).D(0).ToArray());

    // ------------------------------------------------------------------ actions
    public void MoveTo(int x, int y, int z) =>
        Send(new PacketWriter(0x0F).D(x).D(y).D(z).D(World.Me.X).D(World.Me.Y).D(World.Me.Z).D(1).ToArray());

    public void Say(string text, int type = SayAll) => Send(new PacketWriter(0x49).S(text).D(type).ToArray());

    public void Tell(string target, string text) => Send(new PacketWriter(0x49).S(text).D(SayTell).S(target).ToArray());

    /// <summary>Select (first click) or interact / attack (second click).</summary>
    public void Action(int objectId, bool shift = false) =>
        Send(new PacketWriter(0x1F).D(objectId).D(World.Me.X).D(World.Me.Y).D(World.Me.Z).C(shift ? 1 : 0).ToArray());

    public void Attack(int objectId, bool force = false) =>
        Send(new PacketWriter(0x01).D(objectId).D(World.Me.X).D(World.Me.Y).D(World.Me.Z).C(force ? 1 : 0).ToArray());

    public void UseSkill(int skillId, bool ctrl = false, bool shift = false) =>
        Send(new PacketWriter(0x39).D(skillId).D(ctrl ? 1 : 0).C(shift ? 1 : 0).ToArray());

    /// <summary>NPC shop: buy (RequestBuyItem 0x40: d token, d n, rows d item, Q count), sell (0x37: d token, d n, rows d oid, d item,
    /// Q count), buy back (D0 75: d token, d n, d index each), close the window (D0 76).</summary>
    public void ShopBuy(int token, IReadOnlyList<(int Item, long Count)> rows)
    {
        var w = new PacketWriter(0x40).D(token).D(rows.Count);
        foreach (var (item, count) in rows) w.D(item).Q(count);
        Send(w.ToArray());
    }

    public void ShopSell(int token, IReadOnlyList<(int ObjectId, int Item, long Count)> rows)
    {
        var w = new PacketWriter(0x37).D(token).D(rows.Count);
        foreach (var (oid, item, count) in rows) w.D(oid).D(item).Q(count);
        Send(w.ToArray());
    }

    public void ShopRefund(int token, IReadOnlyList<int> indices)
    {
        var w = new PacketWriter(0xD0).H(0x75).D(token).D(indices.Count);
        foreach (int i in indices) w.D(i);
        Send(w.ToArray());
    }

    public void ShopClose()
    {
        // Classic BuyList/SellList has no Ex close; D0 76 is only for ExBuySellList (FE B7).
        if (World.Market.ShopClassic) return;
        Send(new PacketWriter(0xD0).H(0x76).ToArray());
    }

    /// <summary>RequestMultiSellChoose 0xB0: pick an exchange from MultiSellList (amount + empty enchant/aug/elem trailer).</summary>
    public void MultiSellChoose(int listId, int exchangeId, long amount, int enchant = 0)
    {
        var w = new PacketWriter(0xB0).D(listId).D(exchangeId).Q(amount)
            .H(enchant).D(0).D(0) // aug
            .H(-2).H(0) // attack element none
            .H(0).H(0).H(0).H(0).H(0).H(0); // def elements
        Send(w.ToArray());
    }

    public void UseItem(int itemObjectId) => Send(new PacketWriter(0x19).D(itemObjectId).D(0).ToArray());

    /// <summary>RequestExTryToPutEnchantTargetItem D0 4C: put a weapon/armor under the open enchant scroll.</summary>
    public void PutEnchantTarget(int itemObjectId) => Send(new PacketWriter(0xD0).H(0x4C).D(itemObjectId).ToArray());

    /// <summary>RequestEnchantItem 0x5F: confirm enchant (supportOid 0 when none).</summary>
    public void RequestEnchantItem(int itemObjectId, int supportObjectId = 0) =>
        Send(new PacketWriter(0x5F).D(itemObjectId).D(supportObjectId).ToArray());

    /// <summary>RequestExCancelEnchantItem D0 4E.</summary>
    public void CancelItemEnchant() => Send(new PacketWriter(0xD0).H(0x4E).ToArray());

    /// <summary>C_ICON_ACTION: 0 sit/stand, 1 walk/run.</summary>
    public void BasicAction(int actionId, bool ctrl = false, bool shift = false) => Send(new PacketWriter(0x56).D(actionId).D(ctrl ? 1 : 0).C(shift ? 1 : 0).ToArray());

    /// <summary>Exchange with a player (RequestTrade), and the answer to a player's exchange request.</summary>
    /// <summary>RequestDestroyQuest (0x63 'd'): gives the quest up; the server sends the new quest list.</summary>
    /// <summary>RequestQuestNPCLogList (D0:7D 'd'): the monsters a quest counts kills of; the answer is ExQuestNpcLogList (FE:C5).</summary>
    /// <summary>RequestItemList (0x14): the server sends the whole bag again, ItemList and the quest items' own ExQuestItemList.</summary>
    public void RequestItemList() => Send(new PacketWriter(0x14).ToArray());
    /// <summary>RequestSkillList (0x50): GF/CT2 refreshes SkillList after enter when the first push was missed.</summary>
    public void RequestSkillList() => Send(new PacketWriter(0x50).ToArray());
    public void QuestNpcLog(int quest) => Send(new PacketWriter(0xD0).H(0x7D).D(quest).ToArray());
    public void DestroyQuest(int quest) => Send(new PacketWriter(0x63).D(quest).ToArray());

    public void RequestTrade(int objectId) => Send(new PacketWriter(0x1A).D(objectId).ToArray());
    /// <summary>DlgAnswer (0xC6): the answer to a ConfirmDlg question - its message id, 1 yes / 0 no, and the one who asked.</summary>
    public void AnswerConfirm(int message, bool yes, int requester) => Send(new PacketWriter(0xC6).D(message).D(yes ? 1 : 0).D(requester).ToArray());
    public void AnswerTrade(bool accept) => Send(new PacketWriter(0x55).D(accept ? 1 : 0).ToArray());
    /// <summary>An item into the trade (C_TRADE_ADD: d count, rows d oid, Q count) and the trade's OK / cancel.</summary>
    public void TradeAdd(int objectId, long count) => Send(new PacketWriter(0x1B).D(1).D(objectId).Q(count).ToArray());
    public void TradeConfirm(bool ok) => Send(new PacketWriter(0x1C).D(ok ? 1 : 0).ToArray());

    /// <summary>My sell store (C_PRIVATE_STORE_LIST_SET: d package, d count, rows d oid, Q count, Q price), its title,
    /// closing it.</summary>
    public void StoreSell(bool package, IReadOnlyList<(int ObjectId, long Count, long Price)> rows)
    {
        var w = new PacketWriter(0x31).D(package ? 1 : 0).D(rows.Count);
        foreach (var (oid, count, price) in rows) w.D(oid).Q(count).Q(price);
        Send(w.ToArray());
    }
    public void StoreSellTitle(string text) => Send(new PacketWriter(0x97).S(text).ToArray());
    public void StoreSellQuit() => Send(new PacketWriter(0x96).ToArray());

    /// <summary>My buy store (C_PRIVATE_STORE_BUY_LIST_SET: d count, rows d item, h enchant, h 0, Q count, Q price,
    /// d d variation, 8h attribute, d shape shift).</summary>
    public void StoreBuy(IReadOnlyList<(int Item, int Enchant, long Count, long Price)> rows)
    {
        var w = new PacketWriter(0x9A).D(rows.Count);
        foreach (var (item, enchant, count, price) in rows)
        {
            w.D(item).H(enchant).H(0).Q(count).Q(price).D(0).D(0);
            for (int i = 0; i < 8; i++) w.H(0);
            w.D(0);
        }
        Send(w.ToArray());
    }
    public void StoreBuyTitle(string text) => Send(new PacketWriter(0x9D).S(text).ToArray());
    public void StoreBuyQuit() => Send(new PacketWriter(0x9C).ToArray());

    /// <summary>Buying from a seller's store (C_PRIVATE_STORE_BUY_LIST_SEND: d seller, d count, rows d oid, Q count,
    /// Q price).</summary>
    public void BuyFromStore(int seller, IReadOnlyList<(int ObjectId, long Count, long Price)> rows)
    {
        var w = new PacketWriter(0x83).D(seller).D(rows.Count);
        foreach (var (oid, count, price) in rows) w.D(oid).Q(count).Q(price);
        Send(w.ToArray());
    }

    /// <summary>Selling to a buyer's store (C_PRIVATE_STORE_BUY_BUY_LIST_SEND: d buyer, d count, rows d order,
    /// d item, h enchant, h 0, Q count, Q price, d d variation, d shape shift, c c ensoul).</summary>
    public void SellToStore(int buyer, IReadOnlyList<(int Order, int Item, int Enchant, long Count, long Price)> rows)
    {
        var w = new PacketWriter(0x9F).D(buyer).D(rows.Count);
        foreach (var (order, item, enchant, count, price) in rows) w.D(order).D(item).H(enchant).H(0).Q(count).Q(price).D(0).D(0).D(0).C(0).C(0);
        Send(w.ToArray());
    }

    /// <summary>NPC/HTML bypass (RequestBypassToServer 0x23): community board, dialog links, <c>-h …</c>.</summary>
    public void Bypass(string command) => Send(new PacketWriter(0x23).S(command).ToArray());

    /// <summary>Official client GM //command packet (SendBypassBuildCmd 0x74 on GF/HF). Payload is the text
    /// after <c>//</c> — e.g. <c>hide off</c>, <c>gmspeed 1</c>. Not RequestBypassToServer; not L2J <c>admin_*</c>.</summary>
    public void SendBuildCmd(string command) => Send(new PacketWriter(0x74).S(command).ToArray());

    /// <summary>Chat <c>//cmd</c> → SendBypassBuildCmd. L2OFF builder cmds (<c>hide</c>, <c>gmspeed</c>, …).
    /// Note: L2OFF has no L2J <c>//admin</c> HTML panel; Alt+G is the PC GM UI.</summary>
    public void AdminBypass(string slashCommand)
    {
        string cmd = slashCommand.Trim();
        if (cmd.StartsWith("//")) cmd = cmd[2..].Trim();
        if (cmd.StartsWith("admin_", StringComparison.OrdinalIgnoreCase)) cmd = cmd["admin_".Length..].Trim();
        if (cmd.Length == 0) return;
        SendBuildCmd(cmd);
    }
    public void LinkHtml(string file) => Send(new PacketWriter(0x22).S(file).ToArray());
    /// <summary>The links of a tutorial window (.premium...): "link x" is TutorialLinkHtml 0x85, a command TutorialPassCmdToServer 0x86.</summary>
    public void TutorialLink(string link) => Send(new PacketWriter(0x85).D(1).S(link).ToArray());   // 414: a window type dword before the link
    public void TutorialPass(string command) => Send(new PacketWriter(0x86).S(command).ToArray());

    /// <summary>Puts a shortcut into a bar slot (slot = page * 12 + index): type 1 item object, 2 skill, 3 action, 4 macro.</summary>
    public void RegisterShortcut(int type, int slot, int id, int level) =>
        // 414 form 'ddddddd': type, slot, id, level, character type (the server subtracts 1: 1 = the character), 0, 0.
        Send(new PacketWriter(0x3D).D(type).D(slot).D(id).D(level).D(1).D(0).D(0).ToArray());
    public void DeleteShortcut(int slot) => Send(new PacketWriter(0x3F).D(slot).ToArray());

    // Party: invite by name (item distribution 0 = finders keepers), answer an invitation, leave, oust, hand over.
    public void InviteParty(string name) => Send(new PacketWriter(0x42).S(name).D(0).ToArray());
    public void AnswerParty(bool accept) => Send(new PacketWriter(0x43).D(accept ? 1 : 0).ToArray());
    public void LeaveParty() => Send(new PacketWriter(0x44).ToArray());
    public void OustParty(string name) => Send(new PacketWriter(0x45).S(name).ToArray());

    /// <summary>Opens the community board on the server's own home page (teleports, shop...): the bypass
    /// "_bbshome" (ServerFeatures::OpenMenu). The server answers with ONE ShowBoard packet whose page has no
    /// "101/102/103" part prefix (send mode 2). The HTML link check is off on this server (l2server.ini).</summary>
    public void OpenBoard() => Bypass("_bbshome");

    /// <summary>Learning a skill at a trainer (the server checks the trainer's talk): the info, then the learning.</summary>
    public void AcquireSkillInfo(int skill, int level, int type) => Send(new PacketWriter(0x73).D(skill).D(level).D(type).ToArray());
    /// <summary>The skill enchant requests (D0 0E info, D0 46 detail of a route step, D0 0F enchant; HF levels: 101 = route 1 step 1).</summary>
    public void EnchantSkillInfo(int skill, int level) => Send(new PacketWriter(0xD0).H(0x0E).D(skill).D(level).ToArray());
    public void EnchantSkillDetail(int skill, int level, int type = 0) => Send(new PacketWriter(0xD0).H(0x46).D(type).D(skill).D(level).ToArray());
    /// <summary>D0 0F is the normal enchant, D0 32 the safe (blessed) one.</summary>
    public void EnchantSkill(int skill, int level, bool safe = false) => Send(new PacketWriter(0xD0).H(safe ? 0x32 : 0x0F).D(skill).D(level).ToArray());
    public void AcquireSkill(int skill, int level, int type) => Send(new PacketWriter(0x7C).D(skill).D(level).D(type).ToArray());

    /// <summary>RequestDropItem (0x17 'dqddd'): throws an item (or part of a stack) on the ground at a point.</summary>
    public void DropItem(int objectId, long count, int x, int y, int z) => Send(new PacketWriter(0x17).D(objectId).Q(count).D(x).D(y).D(z).ToArray());
    /// <summary>RequestDestroyItem (0x60 'dq'): throws an item (or part of a stack) away for good.</summary>
    public void DestroyItem(int objectId, long count) => Send(new PacketWriter(0x60).D(objectId).Q(count).ToArray());
    /// <summary>RequestCrystallizeItem (0x2F 'dq'): a dwarf breaks gear into crystals.</summary>
    public void CrystallizeItem(int objectId, long count) => Send(new PacketWriter(0x2F).D(objectId).Q(count).ToArray());

    /// <summary>My workshop: its message (0xBA 'S'), the list made for a fee (0xBB 'd' n, 'dQ' recipe, fee), quit (0xBC).</summary>
    public void WorkshopMessage(string text) => Send(new PacketWriter(0xBA).S(text).ToArray());
    public void WorkshopList(IReadOnlyList<(int Recipe, long Price)> rows)
    {
        var w = new PacketWriter(0xBB).D(rows.Count);
        foreach (var (r, p) in rows) w.D(r).Q(p);
        Send(w.ToArray());
    }
    public void WorkshopQuit() => Send(new PacketWriter(0xBC).ToArray());

    /// <summary>Party matching: the list of rooms (0x7F 'ddd' page, location -1 all / -2 near, level 0 mine / 1 all),
    /// make / change a room (0x80 'dddddS' room 0 new, max members, min level, max level, routing, title), join
    /// (0x81 'dddd' room, location, level, page).</summary>
    public void ListPartyRooms(int page, int location = -1, int level = 1) => Send(new PacketWriter(0x7F).D(page).D(location).D(level).ToArray());
    public void MakePartyRoom(int room, int maxMembers, int minLevel, int maxLevel, string title) =>
        Send(new PacketWriter(0x80).D(room).D(maxMembers).D(minLevel).D(maxLevel).D(1).S(title).ToArray());
    public void JoinPartyRoom(int room) => Send(new PacketWriter(0x81).D(room).D(-1).D(1).D(1).ToArray());

    /// <summary>C_EX_ANSWER_COUPLE_ACTION (D0:7A 'ddd'): action, 1 yes / 0 no, the one who asked.</summary>
    public void AnswerCouple(int action, bool yes, int asker) => Send(new PacketWriter(0xD0).H(0x7A).D(action).D(yes ? 1 : 0).D(asker).ToArray());

    /// <summary>C_EX_HAND_OVER_PARTY_MASTER (D0:0C 'S'): the party leader hands the party over to a member.</summary>
    public void HandOverPartyLeader(string name) => Send(new PacketWriter(0xD0).H(0x0C).S(name).ToArray());
    /// <summary>C_EX_ASK_JOIN_MPCC (D0:06 'S'): invites a party leader into my command channel.</summary>
    public void InviteCommandChannel(string name) => Send(new PacketWriter(0xD0).H(0x06).S(name).ToArray());
    /// <summary>C_EX_USER_BOOKMARK (D0:51 'd' action): 0 list, 1 save here ('SdS' title, icon, icon text),
    /// 3 delete ('d' slot), 4 teleport ('d' slot).</summary>
    public void BookmarkList() => Send(new PacketWriter(0xD0).H(0x51).D(0).ToArray());
    public void BookmarkSave(string title, int icon, string iconText) => Send(new PacketWriter(0xD0).H(0x51).D(1).S(title).D(icon).S(iconText).ToArray());
    public void BookmarkDelete(int slot) => Send(new PacketWriter(0xD0).H(0x51).D(3).D(slot).ToArray());
    public void BookmarkTeleport(int slot) => Send(new PacketWriter(0xD0).H(0x51).D(4).D(slot).ToArray());

    /// <summary>Takes off what is worn in the body part (paperdoll mask of the item).</summary>
    public void UnequipItem(long bodyPart) { World.DebugLog?.Invoke($"unequip mask 0x{bodyPart:X}"); Send(new PacketWriter(0x16).D((int)bodyPart).ToArray()); }

    /// <summary>Automatic use of a soulshot / spiritshot item (item id), as the client's long press on the shortcut.</summary>
    public void AutoShot(int itemId, bool enable) => Send(new PacketWriter(0xD0).H(0x0D).D(itemId).D(enable ? 1 : 0).ToArray());

    // Clan: invite the target (unit 0 = the main clan), answer an invitation, oust a member, leave, ask for the list.
    public void InvitePledge(int objectId) => Send(new PacketWriter(0x26).D(objectId).D(0).ToArray());
    public void AnswerPledge(bool accept) => Send(new PacketWriter(0x27).D(accept ? 1 : 0).ToArray());
    public void OustPledge(string name) => Send(new PacketWriter(0x29).S(name).ToArray());
    public void LeavePledge() => Send(new PacketWriter(0x28).ToArray());
    public void PledgeMemberList() => Send(new PacketWriter(0x4D).ToArray());
    // Ranks and privileges, moving a member to a unit, the crests (DDS DXT1 16x12 clan, 8x12 alliance).
    public void PledgeGradeList() => Send(new PacketWriter(0xD0).H(0x13).ToArray());
    public void PledgeSetMemberGrade(string name, int rank) => Send(new PacketWriter(0xD0).H(0x15).S(name).D(rank).ToArray());
    public void PledgeGradePower(int rank) => Send(new PacketWriter(0xCC).D(rank).D(1).ToArray());
    public void PledgeSetGradePower(int rank, int privileges) => Send(new PacketWriter(0xCC).D(rank).D(2).D(privileges).ToArray());
    public void PledgeMoveMember(string name, int unit) => Send(new PacketWriter(0xD0).H(0x2C).D(1).S(name).D(unit).S("").ToArray());
    public void SetPledgeCrest(byte[] dds) => Send(new PacketWriter(0x09).D(dds.Length).B(dds).ToArray());
    public void SetAllyCrest(byte[] dds) => Send(new PacketWriter(0x91).D(dds.Length).B(dds).ToArray());

    // Friends: invite by name, answer, delete, ask for the list.
    public void InviteFriend(string name) => Send(new PacketWriter(0x77).S(name).ToArray());
    public void AnswerFriend(bool accept) => Send(new PacketWriter(0x78).D(accept ? 1 : 0).ToArray());
    public void DeleteFriend(string name) => Send(new PacketWriter(0x7A).S(name).ToArray());
    public void FriendList() => Send(new PacketWriter(0x79).ToArray());

    // Mail (HF/GoD post, D0 65+): on GF87 those opcodes are RequestBR_* — never send 414 mail here.
    private void Post(int sub, Action<PacketWriter>? body = null)
    {
        if (IsGf87 && sub >= 0x65)
        {
            World.DebugLog?.Invoke($"GF87: blocked D0:{sub:X2} (414 mail / GF BR remap)");
            return;
        }
        var w = new PacketWriter(0xD0).H(sub);
        body?.Invoke(w);
        Send(w.ToArray());
    }
    public void MailInbox() => Post(0x67);
    public void MailSentList() => Post(0x6C);
    public void MailRead(int id) => Post(0x69, w => w.D(id));
    public void MailReadSent(int id) => Post(0x6E, w => w.D(id));
    /// <summary>RequestSendPost (WritePost: 'SdSSd' + 'dQ' per item + 'Q' price): recipient, normal letter, subject,
    /// text, up to 8 attached items (object id, count), no payment request.</summary>
    public void MailSend(string to, string subject, string text, IReadOnlyList<(int ObjectId, long Count)>? items = null, long codPrice = 0) => Post(0x66, w =>
    {
        // type 1 = cash on delivery: the receiver pays codPrice adena to take the attachments
        w.S(to).D(codPrice > 0 ? 1 : 0).S(subject).S(text).D(items?.Count ?? 0);
        if (items is not null) foreach (var (oid, count) in items) w.D(oid).Q(count);
        w.Q(codPrice);
    });
    public void MailDelete(int id) => MailDelete(new[] { id });
    public void MailDeleteSent(int id) => MailDeleteSent(new[] { id });
    /// <summary>Delete received / sent letters (D0:68 / D0:6D: 'd' count + 'd' per letter).</summary>
    public void MailDelete(IReadOnlyCollection<int> ids) => Post(0x68, w => { w.D(ids.Count); foreach (int id in ids) w.D(id); });
    public void MailDeleteSent(IReadOnlyCollection<int> ids) => Post(0x6D, w => { w.D(ids.Count); foreach (int id in ids) w.D(id); });
    public void MailTakeItems(int id) => Post(0x6A, w => w.D(id));
    public void MailCancelSent(int id) => Post(0x6F, w => w.D(id));
    /// <summary>RequestRejectPost (D0:6B 'd'): refuses a cash-on-delivery letter, it goes back to the sender.</summary>
    public void MailReject(int id) => Post(0x6B, w => w.D(id));

    // Augmentation (the client's VariationWnd; the server needs no NPC): weapon, life stone, gemstones, make;
    // removal: put the item, confirm.
    public void AugmentPutItem(int item) => Post(0x26, w => w.D(item));
    public void AugmentPutStone(int item, int stone) => Post(0x27, w => w.D(item).D(stone));
    public void AugmentPutGems(int item, int stone, int gem, long count) => Post(0x28, w => w.D(item).D(stone).D(gem).Q(count));
    public void AugmentMake(int item, int stone, int gem, long count) => Post(0x41, w => w.D(item).D(stone).D(gem).Q(count));
    public void AugmentPutCancel(int item) => Post(0x42, w => w.D(item));
    public void AugmentCancel(int item) => Post(0x43, w => w.D(item));

    public void CancelTarget() => Send(new PacketWriter(0x48).H(0).ToArray());

    public void RestartPoint(int point = 0) => Send(new PacketWriter(0x7D).D(point).ToArray());

    public void Logout()
    {
        _running = false;
        try { Send(new PacketWriter(0x00).ToArray()); Thread.Sleep(300); } catch (Exception) { }
        _tcp.Dispose();
    }
}

/// <summary>The server does not know the mobile revision: connect again with the GoD one.</summary>
public sealed class RevisionRefused(int revision) : Exception($"server refused client revision {revision}");
