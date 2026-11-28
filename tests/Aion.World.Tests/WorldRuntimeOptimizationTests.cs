using Aion.Protocol.Native;
using Aion.World;
using Xunit;

namespace Aion.World.Tests;

public sealed class WorldRuntimeOptimizationTests
{
    static GameSession MakeSession() => new(GameData.Embedded, new GameSessionOptions(), new Random(1));

    static WorldPlayer MakePlayer(GameSession session, int key, Vector3d pos) =>
        new(session, key)
        {
            Name = $"P{key}",
            Position = pos,
            Appear = () => PlayerPackets.CharAppear(new OtherCharacter { Key = key, Name = $"P{key}", Position = pos }),
        };

    [Fact]
    public async Task WorldLock_supports_concurrent_shared_readers_and_exclusive_writers_without_deadlock()
    {
        var gate = new WorldLock();
        var activeReaders = 0;
        var activeWriters = 0;
        var violations = 0;

        var tasks = new List<Task>();
        for (var i = 0; i < 8; i++)
        {
            var isWriter = i < 2;
            tasks.Add(Task.Run(async () =>
            {
                for (var iter = 0; iter < 50; iter++)
                {
                    if (isWriter)
                    {
                        await gate.EnterExclusiveAsync(CancellationToken.None);
                        try
                        {
                            var w = Interlocked.Increment(ref activeWriters);
                            if (w != 1 || Volatile.Read(ref activeReaders) != 0) Interlocked.Increment(ref violations);
                            await Task.Yield();
                        }
                        finally
                        {
                            Interlocked.Decrement(ref activeWriters);
                            gate.ExitExclusive();
                        }
                    }
                    else
                    {
                        await gate.EnterSharedAsync(CancellationToken.None);
                        try
                        {
                            Interlocked.Increment(ref activeReaders);
                            if (Volatile.Read(ref activeWriters) != 0) Interlocked.Increment(ref violations);
                            await Task.Yield();
                        }
                        finally
                        {
                            Interlocked.Decrement(ref activeReaders);
                            gate.ExitShared();
                        }
                    }
                }
            }));
        }

        await Task.WhenAll(tasks);
        Assert.Equal(0, violations);
        Assert.Equal(0, activeReaders);
        Assert.Equal(0, activeWriters);
    }

    [Fact]
    public void IsMapRequest_includes_session_local_silent_telemetry_opcodes()
    {
        foreach (var opcode in new ushort[] { 0x3601, 0x3602, 0x3651, 0xFFA0, 0xFFA1, ModernPackets.ClientKeyBindingInfoRt })
        {
            var packet = PacketWriter.Opcode(opcode).I32(0).ToArray();
            Assert.True(GameSession.IsMapRequest(packet), $"0x{opcode:X4} should run under shared map lock");
        }
    }

    [Fact]
    public void SpatialGrid_aoi_tracks_enter_leave_cell_crossing_teleport_and_broadcast()
    {
        var world = new SharedWorld(GameData.Embedded);
        var map = world.Map(1000);
        var s1 = MakeSession();
        var s2 = MakeSession();
        var s3 = MakeSession();

        var p1 = MakePlayer(s1, 100_001, new Vector3d(1000, 1000, 0));
        var p2 = MakePlayer(s2, 100_002, new Vector3d(2000, 1000, 0));      // within 8000 cm
        var p3 = MakePlayer(s3, 100_003, new Vector3d(50_000, 50_000, 0));  // far cell

        map.Join(p1);
        map.Join(p2);
        map.Join(p3);

        Assert.Contains(p2.Key, p1.Seeing);
        Assert.Contains(p1.Key, p2.Seeing);
        Assert.DoesNotContain(p3.Key, p1.Seeing);
        Assert.DoesNotContain(p1.Key, p3.Seeing);

        // Broadcast from p1 reaches p2 but NOT p3.
        p2.ClearOutbox();
        p3.ClearOutbox();
        var msg = PacketWriter.Opcode(0x371B).Varint(p1.Key).ToArray();
        map.Broadcast(p1, [msg]);
        Assert.Equal(1, p2.QueuedPackets);
        Assert.Equal(0, p3.QueuedPackets);

        // Teleport p1 next to p3: p2 receives CharDisappear, p3 receives CharAppear.
        p1.ClearOutbox();
        p2.ClearOutbox();
        p3.ClearOutbox();
        p1.Position = new Vector3d(51_000, 50_000, 0);
        map.UpdateVisibility(p1);

        Assert.DoesNotContain(p2.Key, p1.Seeing);
        Assert.DoesNotContain(p1.Key, p2.Seeing);
        Assert.Contains(p3.Key, p1.Seeing);
        Assert.Contains(p1.Key, p3.Seeing);

        Assert.True(p2.TryDequeueOutbox(out var p2Msg));
        Assert.Equal(0x3647, BitConverter.ToUInt16(p2Msg!, 0));   // CharDisappear_NT

        Assert.True(p3.TryDequeueOutbox(out var p3Msg));
        Assert.Equal(0x3645, BitConverter.ToUInt16(p3Msg!, 0));   // CharAppear_NT

        // Leave cleans up reverse index and notifies p3.
        p3.ClearOutbox();
        map.Leave(p1);
        Assert.DoesNotContain(p1.Key, p3.Seeing);
        Assert.True(p3.TryDequeueOutbox(out var leaveMsg));
        Assert.Equal(0x3647, BitConverter.ToUInt16(leaveMsg!, 0));
    }

    [Fact]
    public void Bounded_outbox_tracks_counts_bytes_and_closes_session_on_overflow()
    {
        var session = MakeSession();
        var player = MakePlayer(session, 100_010, Vector3d.Zero);
        player.MaxOutboxPackets = 4;
        player.MaxOutboxBytes = 64;

        var pkt = new byte[10];
        player.Send(pkt);
        player.Send(pkt);
        Assert.Equal(2, player.QueuedPackets);
        Assert.Equal(20, player.QueuedBytes);
        Assert.False(player.OutboxOverflowed);
        Assert.Null(session.CloseReason);

        Assert.True(player.TryDequeueOutbox(out _));
        Assert.Equal(1, player.QueuedPackets);
        Assert.Equal(10, player.QueuedBytes);

        // Push past packet limit (4): 5th packet overflows and triggers disconnect.
        for (var i = 0; i < 4; i++) player.Send(pkt);
        Assert.True(player.OutboxOverflowed);
        Assert.Equal("outbox_overflow", session.CloseReason);
        Assert.Equal(4, player.QueuedPackets);
        Assert.Equal(40, player.QueuedBytes);

        player.ClearOutbox();
        Assert.Equal(0, player.QueuedPackets);
        Assert.Equal(0, player.QueuedBytes);
    }

    [Fact]
    public void Bounded_outbox_enforces_byte_limit()
    {
        var session = MakeSession();
        var player = MakePlayer(session, 100_011, Vector3d.Zero);
        player.MaxOutboxPackets = 100;
        player.MaxOutboxBytes = 32;

        player.Send(new byte[20]);
        Assert.False(player.OutboxOverflowed);

        player.Send(new byte[20]);   // 40 > 32 -> overflow
        Assert.True(player.OutboxOverflowed);
        Assert.Equal("outbox_overflow", session.CloseReason);
        Assert.Equal(1, player.QueuedPackets);
        Assert.Equal(20, player.QueuedBytes);
    }
}
