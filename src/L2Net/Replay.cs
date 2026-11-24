namespace L2Net;

/// <summary>
/// Plays a capture of server packets (the Python bot's format: double time, uint16 size, body) into a World at the
/// recorded pace, for checking the client without a server or an account.
/// </summary>
public sealed class Replay
{
    private readonly List<(double Time, byte[] Body)> _packets = new();
    private readonly Protocol _protocol = Protocol.LoadEmbedded();
    private int _next;
    private double _start = -1;

    public Replay(string path, int skipPackets = 0)
    {
        var data = File.ReadAllBytes(path);
        int pos = 0;
        while (pos + 10 <= data.Length)
        {
            double time = BitConverter.ToDouble(data, pos);
            int size = BitConverter.ToUInt16(data, pos + 8);
            if (pos + 10 + size > data.Length) break;
            _packets.Add((time, data.AsSpan(pos + 10, size).ToArray()));
            pos += 10 + size;
        }
        _next = Math.Min(skipPackets, _packets.Count);
        // Packets before the skip point still build the state (who is around), without the pacing.
        for (int i = 0; i < _next; i++) World.OnPacket(_protocol.Decode(_packets[i].Body));
    }

    public World World { get; } = new();
    public int Count => _packets.Count;
    public int Position => _next;

    /// <summary>Apply every packet up to `elapsed` seconds after the start (times speed).</summary>
    public void Advance(double elapsed, double speed = 1.0)
    {
        if (_next >= _packets.Count) return;
        if (_start < 0) _start = _packets[_next].Time;
        double until = _start + elapsed * speed;
        while (_next < _packets.Count && _packets[_next].Time <= until)
        {
            World.OnPacket(_protocol.Decode(_packets[_next].Body));
            _next++;
        }
    }
}
