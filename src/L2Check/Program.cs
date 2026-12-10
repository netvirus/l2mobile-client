using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using L2Net;

// Checks of the C# network library against the Python bot, and a live console client.
//   L2Check vectors <spec/vectors.json>               crypto equals the Python crypto
//   L2Check capture <capture.bin> <python.txt>        the decoder equals the Python decoder on real traffic
//   L2Check live [seconds]                            log in and stay in the world (account from the environment:
//                                                     L2_HOST, L2_ACCOUNT, L2_PASSWORD, L2_CHAR; never printed)

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = Encoding.UTF8;

return args.FirstOrDefault() switch
{
    "vectors" => Checks.Vectors(args[1]),
    "capture" => Checks.Capture(args[1], args[2]),
    "live" => Checks.Live(args.Length > 1 ? int.Parse(args[1]) : 60),
    "charlist" => Checks.CharList(),
    _ => Usage(),
};

static int Usage()
{
    Console.WriteLine("usage: L2Check vectors <vectors.json> | capture <capture.bin> <python.txt> | live [seconds] | charlist");
    return 2;
}

static class Checks
{
    static int _failures;

    static void Expect(string name, string actual, string expected)
    {
        bool ok = string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
        if (!ok) _failures++;
        Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {name}");
    }

    static string Hex(byte[] b) => Convert.ToHexString(b);

    public static int Vectors(string path)
    {
        var v = JsonDocument.Parse(File.ReadAllText(path)).RootElement;
        byte[] H(string name) => Convert.FromHexString(v.GetProperty(name).GetString()!);
        var sample = Enumerable.Range(0, 64).Select(i => (byte)i).ToArray();

        Expect("initial login key", Hex(LoginCrypt.InitialKey()), Hex(H("initial_login_key")));
        Expect("blowfish static key", Hex(new Blowfish(LoginCrypt.InitialKey()).Encrypt(sample)), Hex(H("bf_static_encrypt")));
        var bf = new Blowfish(H("bf_key16"));
        Expect("blowfish encrypt", Hex(bf.Encrypt(sample)), Hex(H("bf_dynamic_encrypt")));
        Expect("blowfish decrypt", Hex(bf.Decrypt(sample)), Hex(H("bf_dynamic_decrypt")));
        Expect("checksum", Hex(LoginCrypt.AddChecksum(H("checksum_body"))), Hex(H("checksum_out")));
        Expect("checksum verify", LoginCrypt.VerifyChecksum(H("checksum_out")).ToString(), "True");
        Expect("init decode", Hex(LoginCrypt.DecodeInit(H("init_plain"))), Hex(H("init_decoded")));
        var modulus = LoginCrypt.UnscrambleModulus(H("modulus_scrambled"));
        Expect("modulus unscramble", modulus.ToString("x").TrimStart('0'), v.GetProperty("modulus").GetString()!.TrimStart('0'));
        var rsaModulus = BigInteger.Parse("0" + v.GetProperty("rsa_modulus").GetString(), NumberStyles.HexNumber);
        Expect("rsa", Hex(LoginCrypt.RsaEncryptRaw(H("rsa_block"), rsaModulus)), Hex(H("rsa_out")));
        var key = H("game_key");
        var enc = new GameCipher(key);
        var dec = new GameCipher(key);
        var plain = v.GetProperty("game_plain").EnumerateArray().Select(e => Convert.FromHexString(e.GetString()!)).ToList();
        var encrypted = v.GetProperty("game_encrypted").EnumerateArray().Select(e => e.GetString()!).ToList();
        for (int i = 0; i < plain.Count; i++)
        {
            var p = (byte[])plain[i].Clone();
            enc.Encrypt(p);
            Expect($"game encrypt #{i}", Hex(p), encrypted[i]);
            var c = Convert.FromHexString(encrypted[i]);
            dec.Decrypt(c);
            Expect($"game decrypt #{i}", Hex(c), Hex(plain[i]));
        }
        Expect("client key", Hex(GameClient.ClientKey), Hex(H("client_key")));
        Expect("client revision", GameClient.ClientRevision.ToString(), v.GetProperty("client_revision").GetInt32().ToString());
        Console.WriteLine(_failures == 0 ? "vectors: all OK" : $"vectors: {_failures} FAILED");
        return _failures == 0 ? 0 : 1;
    }

    static string Canon(object? v) => v switch
    {
        Dictionary<string, object> d => "{" + string.Join(";", d.Select(kv => kv.Key + "=" + Canon(kv.Value))) + "}",
        List<Dictionary<string, object>> l => "[" + string.Join(",", l.Select(Canon)) + "]",
        List<object> l => "[" + string.Join(",", l.Select(Canon)) + "]",
        byte[] b => Convert.ToHexString(b).ToLowerInvariant(),
        double f => f.ToString("F6", CultureInfo.InvariantCulture),
        null => "None",
        string s => s.Replace("\\", "\\\\").Replace("\n", "\\n").Replace("\r", "\\r"),
        _ => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "",
    };

    public static int Capture(string capturePath, string pythonPath)
    {
        var protocol = Protocol.LoadEmbedded();
        var expected = File.ReadAllLines(pythonPath);
        var data = File.ReadAllBytes(capturePath);
        int pos = 0, n = 0, same = 0, bad = 0;
        var mismatches = new Dictionary<string, int>();
        while (pos + 10 <= data.Length && n < expected.Length)
        {
            int size = BitConverter.ToUInt16(data, pos + 8);
            if (pos + 10 + size > data.Length) break;
            var body = data.AsSpan(pos + 10, size).ToArray();
            pos += 10 + size;
            var p = protocol.Decode(body);
            string line = $"{p.Name}|{(p.Ok ? 1 : 0)}|{p.Consumed}|{body.Length}|{(p.Ok ? Canon(p.Fields) : "")}";
            if (line == expected[n]) same++;
            else
            {
                bad++;
                mismatches[p.Name] = mismatches.GetValueOrDefault(p.Name) + 1;
                if (bad <= 3) Console.WriteLine($"diff #{n} {p.Name}: C# {line[..Math.Min(160, line.Length)]}\n          py {expected[n][..Math.Min(160, expected[n].Length)]}");
            }
            n++;
        }
        Console.WriteLine($"capture: {n} packets, {same} identical to the Python decoder, {bad} different");
        foreach (var kv in mismatches.OrderByDescending(kv => kv.Value).Take(10)) Console.WriteLine($"  {kv.Key}: {kv.Value}");
        return bad == 0 ? 0 : 1;
    }

    public static int CharList()
    {
        string host = Environment.GetEnvironmentVariable("L2_HOST") ?? "135.148.136.157";
        string protocol = Environment.GetEnvironmentVariable("L2_PROTOCOL") ?? "87";
        string account = Environment.GetEnvironmentVariable("L2_ACCOUNT") ?? throw new InvalidOperationException("L2_ACCOUNT is not set");
        string password = Environment.GetEnvironmentVariable("L2_PASSWORD") ?? throw new InvalidOperationException("L2_PASSWORD is not set");
        GameClient.ConfigureProtocol(protocol);
        Console.WriteLine($"charlist smoke host={host} protocol={GameClient.ProtocolId} cliext={GameClient.UseCliExt}");
        LoginResult login;
        using (var lc = new LoginClient(host))
        {
            login = lc.Login(account, password, gameHost: host);
            Console.WriteLine($"auth OK uid={login.Uid} playKey={login.OneTimeKey} sid={login.LoginKey} -> {login.GameHost}:{login.GamePort}");
        }
        using var game = new GameClient(login.GameHost, login.GamePort, login, account);
        game.Connect();
        Console.WriteLine($"CHARLIST OK count={game.Characters.Count} max={game.MaxCharacters}: " +
            string.Join(", ", game.Characters.Select(c => $"{c.Name}(lv{c.Level})")));
        return 0;
    }

    public static int Live(int seconds)
    {
        string host = Environment.GetEnvironmentVariable("L2_HOST") ?? "127.0.0.1";
        string account = Environment.GetEnvironmentVariable("L2_ACCOUNT") ?? throw new InvalidOperationException("L2_ACCOUNT is not set");
        string password = Environment.GetEnvironmentVariable("L2_PASSWORD") ?? throw new InvalidOperationException("L2_PASSWORD is not set");
        string? wanted = Environment.GetEnvironmentVariable("L2_CHAR");
        if (Environment.GetEnvironmentVariable("L2_PROTOCOL") is { Length: > 0 } proto)
            GameClient.ConfigureProtocol(proto);

        LoginResult login;
        using (var lc = new LoginClient(host))
        {
            login = lc.Login(account, password, gameHost: host);
            Console.WriteLine($"login OK, servers: {string.Join(", ", lc.Servers.Select(s => $"{s.Id} {s.Ip}:{s.Port}"))}");
        }
        using var game = new GameClient(login.GameHost == "127.0.0.1" ? host : login.GameHost, login.GamePort, login, account);
        game.Connect();
        Console.WriteLine($"characters: {string.Join(", ", game.Characters.Select(c => $"{c.Name} (lv {c.Level})"))}");
        var slot = game.Characters.FirstOrDefault(c => wanted is null || string.Equals(c.Name, wanted, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("character not found");
        var seen = new Dictionary<string, int>();
        int mismatched = 0;
        game.PacketReceived += (p, _) =>
        {
            lock (seen) seen[p.Name] = seen.GetValueOrDefault(p.Name) + 1;
            if (!p.Ok && p.Known) Interlocked.Increment(ref mismatched);
        };
        string? lost = null;
        game.Disconnected += reason => lost = reason;
        game.EnterWorld(slot.Slot);
        var me = game.World.Me;
        Console.WriteLine($"in world: {me.Name}, level {me.Level}, HP {me.Hp}/{me.MaxHp}, at {me.X} {me.Y} {me.Z}");
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end && lost is null) Thread.Sleep(1000);
        lock (game.World.Sync)
        {
            var npcs = game.World.Objects.Values.Where(o => o.Kind == ObjectKind.Npc).ToList();
            var players = game.World.Objects.Values.Count(o => o.Kind == ObjectKind.Player);
            Console.WriteLine($"around: {npcs.Count} NPC, {players} players; nearest: " +
                string.Join(", ", npcs.OrderBy(o => Math.Abs(o.X - me.X) + Math.Abs(o.Y - me.Y)).Take(5).Select(o => $"{o.Name}#{o.Template}")));
        }
        lock (seen) Console.WriteLine($"packets: {seen.Values.Sum()} of {seen.Count} kinds, layout mismatches: {mismatched}");
        Console.WriteLine(lost is null ? $"connection held {seconds} s" : $"connection lost: {lost}");
        game.Logout();
        return lost is null ? 0 : 1;
    }
}
