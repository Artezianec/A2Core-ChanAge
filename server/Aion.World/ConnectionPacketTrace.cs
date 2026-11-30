using System.Linq;
using System.Text;

namespace Aion.World;

/// <summary>Ring buffer of the last client and server game opcodes on one connection (for disconnect forensics).</summary>
public sealed class ConnectionPacketTrace
{
    const int Capacity = 40;
    readonly (bool Outbound, ushort Opcode, int Length, long Ms)[] ring = new (bool, ushort, int, long)[Capacity];
    int count;
    int next;

    readonly List<(ushort Opcode, long Ms)> unansweredClient = [];

    public void RecordClient(ushort opcode, int length, long nowMs) => Push(false, opcode, length, nowMs);

    public void RecordServer(ushort opcode, int length, long nowMs) => Push(true, opcode, length, nowMs);

    /// <summary>Client requests handled with an empty reply list (for disconnect forensics).</summary>
    public void RecordUnansweredClient(ushort opcode, long nowMs)
    {
        unansweredClient.Add((opcode, nowMs));
        if (unansweredClient.Count > 64) unansweredClient.RemoveRange(0, unansweredClient.Count - 64);
    }

    public string FormatUnansweredBefore(long disconnectMs, long windowMs = 30_000)
    {
        var recent = unansweredClient.Where(u => { var delta = disconnectMs - u.Ms; return delta >= 0 && delta <= windowMs; })
            .Select(u => u.Opcode).Distinct().ToList();
        return recent.Count == 0
            ? "(none in last 30s)"
            : string.Join(", ", recent.ConvertAll(o => $"0x{o:x4}"));
    }

    void Push(bool outbound, ushort opcode, int length, long nowMs)
    {
        ring[next] = (outbound, opcode, length, nowMs);
        next = (next + 1) % Capacity;
        if (count < Capacity) count++;
    }

    public string FormatRecent()
    {
        if (count == 0) return "(no packets recorded)";
        var sb = new StringBuilder();
        var start = count < Capacity ? 0 : next;
        for (var i = 0; i < count; i++)
        {
            var slot = (start + i) % Capacity;
            var (outbound, opcode, length, ms) = ring[slot];
            sb.Append(outbound ? "S" : "C").Append(' ').Append(ms).Append("ms 0x").Append(opcode.ToString("x4"))
                .Append(' ').Append(length).Append("B");
            if (i + 1 < count) sb.Append(" | ");
        }
        return sb.ToString();
    }
}
