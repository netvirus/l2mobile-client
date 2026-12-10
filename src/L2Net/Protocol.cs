using System.Buffers.Binary;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace L2Net;

// Generic packet decoder driven by the packet schema of the server (spec/protocol414.json, exported from the bot's
// protocol_god.json + protocol_fix.py by tools/export_spec.py). Port of L2Bot/l2bot/protocol.py.
//
// Decode(body) gives the packet name and its fields: alias -> value; a loop gives a List of field dictionaries under
// "list:<id>". Ok is false when the definition did not consume exactly the packet (layout mismatch).

public sealed class Packet
{
    public string Opcode = "";
    public string Name = "";
    public Dictionary<string, object> Fields = new();
    public int Size;
    public int Consumed;
    public bool Ok = true;
    public bool Known = true;
    public string Error = "";
    public byte[] Raw = Array.Empty<byte>();   // the whole packet body, opcode included

    public object? Get(string alias) => Fields.TryGetValue(alias, out var v) ? v : null;
    public long Long(string alias, long fallback = 0) => Fields.TryGetValue(alias, out var v) && Protocol.AsLong(v) is long l ? l : fallback;
    public string Str(string alias) => Fields.TryGetValue(alias, out var v) && v is string s ? s : "";
    public double Dbl(string alias) => Fields.TryGetValue(alias, out var v) ? v switch { double d => d, float f => f, _ => Protocol.AsLong(v) ?? 0 } : 0;

    public List<Dictionary<string, object>> List(string loopId) =>
        Fields.TryGetValue("list:" + loopId, out var v) && v is List<Dictionary<string, object>> l ? l : new();

    /// <summary>The first loop of the packet (most packets have one).</summary>
    public List<Dictionary<string, object>> FirstList() =>
        Fields.FirstOrDefault(kv => kv.Key.StartsWith("list:")).Value as List<Dictionary<string, object>> ?? new();
}

internal sealed class Node
{
    public char Type;          // field letter, or '\0' for a block
    public string Alias = "";
    public string? Id;
    public bool Optional;
    public int? Length;
    public string? Loop;       // loop over the count stored under this id
    public int Repeat;         // fixed repeat (> 0)
    public string? Branch;     // id of the value the condition looks at
    public string? Condition;
    public Node[] Body = Array.Empty<Node>();
}

internal sealed class PacketSpec
{
    public string Name = "";
    public byte[] Prefix = Array.Empty<byte>();
    public Node[]? Body;
}

public sealed class Protocol
{
    private readonly Dictionary<string, (long? Low, long? High)[]> _conditions = new();
    private readonly Dictionary<string, PacketSpec> _server = new();
    private readonly Dictionary<string, PacketSpec> _client = new();
    private readonly int[] _prefixLengths;

    public Protocol(Stream json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        foreach (var c in root.GetProperty("conditions").EnumerateObject())
        {
            _conditions[c.Name] = c.Value.EnumerateArray()
                .Select(iv => (Opt(iv[0]), Opt(iv[1]))).ToArray();
        }
        Load(root.GetProperty("server"), _server);
        Load(root.GetProperty("client"), _client);
        _prefixLengths = _server.Values.Select(p => p.Prefix.Length).Distinct().OrderByDescending(n => n).ToArray();
    }

    /// <summary>The schema built into the library.
    /// <paramref name="id"/>: <c>414</c> (GoD, default) or <c>87</c>/<c>gf87</c> (Gracia Final / NetPro).</summary>
    public static Protocol LoadEmbedded(string id = "414")
    {
        var assembly = typeof(Protocol).Assembly;
        string resource = id is "87" or "gf87"
            ? "L2Net.protocol87.json"
            : "L2Net.protocol414.json";
        using var stream = assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException(resource + " is not embedded");
        return new Protocol(stream);
    }

    private static long? Opt(JsonElement e) => e.ValueKind == JsonValueKind.Null ? null : e.GetInt64();

    private static void Load(JsonElement side, Dictionary<string, PacketSpec> into)
    {
        foreach (var p in side.EnumerateObject())
        {
            var prefix = p.Name.Split(' ').Select(x => Convert.ToByte(x, 16)).ToArray();
            var spec = new PacketSpec { Prefix = prefix };
            var v = p.Value;
            spec.Name = v.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String && n.GetString() is { Length: > 0 } name
                ? name
                : v.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "";
            if (v.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.Array) spec.Body = Nodes(body);
            into[Key(prefix)] = spec;
        }
    }

    private static Node[] Nodes(JsonElement array) => array.EnumerateArray().Select(ParseNode).ToArray();

    private static Node ParseNode(JsonElement e)
    {
        var node = new Node();
        if (e.TryGetProperty("a", out var a) && a.ValueKind == JsonValueKind.String) node.Alias = a.GetString() ?? "";
        if (e.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.Array) node.Body = Nodes(body);
        if (e.TryGetProperty("loop", out var loop)) node.Loop = loop.GetString();
        else if (e.TryGetProperty("repeat", out var repeat)) node.Repeat = repeat.GetInt32();
        else if (e.TryGetProperty("branch", out var branch))
        {
            // NetPro encodes unconditional groups as "branch": null, "cond": null — always decode body.
            node.Branch = branch.ValueKind == JsonValueKind.Null ? "" : (branch.GetString() ?? "");
            node.Condition = e.TryGetProperty("cond", out var cond) && cond.ValueKind != JsonValueKind.Null
                ? (cond.GetString() ?? "")
                : "";
        }
        else
        {
            node.Type = e.GetProperty("t").GetString()![0];
            if (e.TryGetProperty("id", out var id)) node.Id = id.GetString();
            if (e.TryGetProperty("optional", out var opt) && opt.ValueKind == JsonValueKind.True) node.Optional = true;
            if (e.TryGetProperty("len", out var len) && len.ValueKind == JsonValueKind.Number) node.Length = len.GetInt32();
        }
        return node;
    }

    private static string Key(ReadOnlySpan<byte> prefix) => Convert.ToHexString(prefix);

    public static long? AsLong(object? v) => v switch
    {
        sbyte b => b, byte b => b, short s => s, ushort s => s, int i => i, long l => l, _ => null,
    };

    private bool Holds(string condition, object? value)
    {
        if (AsLong(value) is not long v || !_conditions.TryGetValue(condition, out var intervals)) return false;
        foreach (var (low, high) in intervals)
        {
            if ((low is null || v >= low) && (high is null || v <= high)) return true;
        }
        return false;
    }

    public Packet Decode(byte[] body) => Decode(body, _server);

    public Packet DecodeClient(byte[] body) => Decode(body, _client);

    private Packet Decode(byte[] body, Dictionary<string, PacketSpec> table)
    {
        PacketSpec? spec = null;
        foreach (int n in _prefixLengths)
        {
            if (body.Length >= n && table.TryGetValue(Key(body.AsSpan(0, n)), out spec)) break;
        }
        if (spec is null)
        {
            string opcode = body.Length == 0 ? "" : body[0].ToString("X2") + (body[0] == 0xFE && body.Length >= 3 ? $" {body[1]:X2} {body[2]:X2}" : "");
            return new Packet { Opcode = opcode, Name = "unknown", Size = body.Length, Ok = false, Known = false };
        }
        var packet = new Packet
        {
            Raw = body,
            Opcode = string.Join(" ", spec.Prefix.Select(b => b.ToString("X2"))), Name = spec.Name, Size = body.Length,
        };
        if (spec.Body is null)
        {
            packet.Known = false;
            packet.Ok = false;
            return packet;
        }
        var reader = new Cursor(body, spec.Prefix.Length);
        var scopes = new List<Dictionary<string, object>> { new() };
        try
        {
            DecodeBody(spec.Body, reader, scopes, packet.Fields);
            packet.Consumed = reader.Pos;
            packet.Ok = reader.Pos == body.Length;
            if (!packet.Ok) packet.Error = $"left {body.Length - reader.Pos} bytes";
        }
        catch (Exception e)
        {
            packet.Ok = false;
            packet.Consumed = reader.Pos;
            packet.Error = e is EndOfStreamException ? "too short" : e.Message;
        }
        return packet;
    }

    private static object? Lookup(List<Dictionary<string, object>> scopes, string key)
    {
        for (int i = scopes.Count - 1; i >= 0; i--)
        {
            if (scopes[i].TryGetValue(key, out var v)) return v;
        }
        return null;
    }

    private static void Put(Dictionary<string, object> output, string alias, object value)
    {
        string key = alias.Length > 0 ? alias : "_";
        if (output.ContainsKey(key))
        {
            int n = 2;
            while (output.ContainsKey($"{key}#{n}")) n++;
            key = $"{key}#{n}";
        }
        output[key] = value;
    }

    private void DecodeBody(Node[] nodes, Cursor r, List<Dictionary<string, object>> scopes, Dictionary<string, object> output)
    {
        foreach (var node in nodes)
        {
            if (node.Loop is not null)
            {
                long count = AsLong(Lookup(scopes, node.Loop)) ?? 0;
                if (count < 0 || count > 100000) throw new InvalidDataException($"bad loop count {count}");
                var items = new List<Dictionary<string, object>>((int)count);
                for (long i = 0; i < count; i++)
                {
                    var item = new Dictionary<string, object>();
                    scopes.Add(new());
                    try { DecodeBody(node.Body, r, scopes, item); }
                    finally { scopes.RemoveAt(scopes.Count - 1); }
                    items.Add(item);
                }
                Put(output, "list:" + node.Loop, items);
            }
            else if (node.Repeat > 0)
            {
                var values = new List<object>(node.Repeat);
                for (int i = 0; i < node.Repeat; i++)
                {
                    var item = new Dictionary<string, object>();
                    DecodeBody(node.Body, r, scopes, item);
                    values.Add(item.Values.First());
                }
                Put(output, node.Alias, values);
            }
            else if (node.Branch is not null)
            {
                // Empty branch = unconditional nested body (NetPro null branch/cond).
                if (node.Branch.Length == 0 || Holds(node.Condition!, Lookup(scopes, node.Branch)))
                    DecodeBody(node.Body, r, scopes, output);
            }
            else
            {
                if (node.Optional && r.Pos >= r.Data.Length) continue;
                object value = node.Type switch
                {
                    'S' => r.String(),
                    'b' => r.Raw(node.Length ?? r.Data.Length - r.Pos),
                    'c' => (sbyte)r.Take(1)[0],
                    'C' => r.Take(1)[0],
                    'h' => BinaryPrimitives.ReadInt16LittleEndian(r.Take(2)),
                    'H' => BinaryPrimitives.ReadUInt16LittleEndian(r.Take(2)),
                    'd' => BinaryPrimitives.ReadInt32LittleEndian(r.Take(4)),
                    'q' => BinaryPrimitives.ReadInt64LittleEndian(r.Take(8)),
                    // NetPro `f` = IEEE float64 (CharacterSelectionInfo HP/MP are doubles on Vanganth GF).
                    // L2J writeF float32 fields (CharInfo collision…) are handled by GfWire / type 'e'.
                    'f' => BinaryPrimitives.ReadDoubleLittleEndian(r.Take(8)),
                    'e' => BinaryPrimitives.ReadSingleLittleEndian(r.Take(4)),
                    _ => throw new InvalidDataException($"unknown field type {node.Type}"),
                };
                if (node.Id is not null) scopes[^1][node.Id] = value;
                Put(output, node.Alias, value);
            }
        }
    }

    private sealed class Cursor
    {
        public readonly byte[] Data;
        public int Pos;

        public Cursor(byte[] data, int pos) { Data = data; Pos = pos; }

        public ReadOnlySpan<byte> Take(int n)
        {
            if (Pos + n > Data.Length) throw new EndOfStreamException();
            var span = Data.AsSpan(Pos, n);
            Pos += n;
            return span;
        }

        public byte[] Raw(int n)
        {
            if (n < 0 || Pos + n > Data.Length) throw new EndOfStreamException();
            var value = Data.AsSpan(Pos, n).ToArray();
            Pos += n;
            return value;
        }

        public string String()
        {
            int end = Pos;
            while (true)
            {
                if (end + 1 >= Data.Length) throw new EndOfStreamException();
                if (Data[end] == 0 && Data[end + 1] == 0) break;
                end += 2;
            }
            string text = Encoding.Unicode.GetString(Data, Pos, end - Pos);
            Pos = end + 2;
            return text;
        }
    }
}
