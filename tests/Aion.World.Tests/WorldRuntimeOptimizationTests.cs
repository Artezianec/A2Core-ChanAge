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
        foreach (var opcode in new ushort[] { 0x3601, 0x3602, 0x3651, 0xFFA0, 0xFFA1, 0xFFB3 })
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

    static byte[] MovePacket(ushort opcode, int size = 16)
    {
        var body = new byte[size];
        body[0] = (byte)opcode;
        body[1] = (byte)(opcode >> 8);
        return body;
    }

    [Fact]
    public void Outbox_sheds_movement_under_pressure_without_overflow_or_disconnect()
    {
        var session = MakeSession();
        var player = MakePlayer(session, 100_020, Vector3d.Zero);
        player.MaxOutboxPackets = 8;
        player.MaxOutboxBytes = 1_000_000;

        for (var i = 0; i < 6; i++) player.Send(MovePacket(0x3720));   // 6 > 75% of 8: moves shed from here on
        Assert.Equal(6, player.QueuedPackets);

        player.Send(MovePacket(0x371d));
        player.Send(MovePacket(0x371c));
        Assert.Equal(6, player.QueuedPackets);
        Assert.Equal(2, player.DroppedOutboxPackets);
        Assert.False(player.OutboxOverflowed);
        Assert.Null(session.CloseReason);
    }

    [Fact]
    public void Outbox_keeps_stop_and_disappear_packets_under_pressure()
    {
        var session = MakeSession();
        var player = MakePlayer(session, 100_021, Vector3d.Zero);
        player.MaxOutboxPackets = 8;
        player.MaxOutboxBytes = 1_000_000;

        for (var i = 0; i < 6; i++) player.Send(MovePacket(0x3720));
        player.Send(MovePacket(0x371a));     // MoveStop is not a shed movement packet
        player.Send(MovePacket(0x3647));     // CharDisappear
        Assert.Equal(8, player.QueuedPackets);
        Assert.Equal(0, player.DroppedOutboxPackets);
        Assert.False(player.OutboxOverflowed);
    }

    [Fact]
    public void Outbox_overflows_on_non_droppable_packets_past_the_hard_cap_and_logs_context()
    {
        var session = MakeSession();
        var logged = new List<string>();
        session.ConnectionLog = logged.Add;
        var player = MakePlayer(session, 100_022, Vector3d.Zero);
        player.Name = "Overflow";
        player.MaxOutboxPackets = 4;
        player.MaxOutboxBytes = 1_000_000;

        for (var i = 0; i < 4; i++) player.Send(MovePacket(0x3647));
        player.Send(MovePacket(0x3720));     // a non-movement overflow of the hard cap: 4 queued, 5th refused
        player.Send(MovePacket(0x3647));

        Assert.True(player.OutboxOverflowed);
        Assert.Equal("outbox_overflow", session.CloseReason);
        Assert.Equal(4, player.QueuedPackets);
        var line = Assert.Single(logged);
        Assert.Contains("player=100022", line);
        Assert.Contains("name=Overflow", line);
        Assert.Contains("queued_packets=4/4", line);
        Assert.Contains("dropped_movement=0", line);
        Assert.Contains("opcode=0x3720", line);
    }

    [Fact]
    public void Outbox_clears_overflow_flag_on_clear_outbox()
    {
        var session = MakeSession();
        var player = MakePlayer(session, 100_023, Vector3d.Zero);
        player.MaxOutboxPackets = 1;
        player.MaxOutboxBytes = 1_000_000;

        player.Send(MovePacket(0x3647));
        player.Send(MovePacket(0x3647));
        Assert.True(player.OutboxOverflowed);

        player.ClearOutbox();
        Assert.False(player.OutboxOverflowed);
        Assert.Equal(0, player.QueuedPackets);
    }

    [Fact]
    public void Outbox_limits_from_game_session_options_default_and_propagate()
    {
        Assert.Equal(WorldPlayer.DefaultMaxOutboxPackets, new GameSessionOptions().MaxOutboxPackets);
        Assert.Equal(WorldPlayer.DefaultMaxOutboxBytes, new GameSessionOptions().MaxOutboxBytes);

        var options = new GameSessionOptions { MaxOutboxPackets = 7, MaxOutboxBytes = 9_000 };
        Assert.Equal(7, options.MaxOutboxPackets);
        Assert.Equal(9_000, options.MaxOutboxBytes);
    }

    [Fact]
    public void Outbox_limits_of_zero_or_less_fall_back_to_defaults()
    {
        var session = MakeSession();
        var player = MakePlayer(session, 100_024, Vector3d.Zero);
        player.MaxOutboxPackets = 0;
        player.MaxOutboxBytes = -1;
        Assert.Equal(WorldPlayer.DefaultMaxOutboxPackets, player.MaxOutboxPackets);
        Assert.Equal(WorldPlayer.DefaultMaxOutboxBytes, player.MaxOutboxBytes);
    }

    [Fact]
    public async Task UpdateVisibility_stays_consistent_under_concurrent_turns_on_one_map()
    {
        var world = new SharedWorld(GameData.Embedded);
        var map = world.Map(1000);
        const int playerCount = 12;
        var players = new List<WorldPlayer>();
        for (var i = 0; i < playerCount; i++)
        {
            var s = MakeSession();
            var p = MakePlayer(s, 100_100 + i, new Vector3d(i * 1500, (i % 3) * 1500, 0));
            p.MaxOutboxPackets = 1_000_000;
            players.Add(p);
        }

        var errors = new List<Exception>();
        var tasks = new List<Task>();
        var ct = CancellationToken.None;
        for (var worker = 0; worker < 4; worker++)
        {
            var mine = players.Where((_, idx) => idx % 4 == worker).ToList();
            var seed = worker;
            tasks.Add(Task.Run(async () =>
            {
                var turn = new WorldTurn(world);
                var rnd = new Random(seed);
                try
                {
                    for (var iter = 0; iter < 200; iter++)
                    {
                        await turn.EnterMapAsync(map, ct);
                        try
                        {
                            var p = mine[rnd.Next(mine.Count)];
                            p.Position = new Vector3d(rnd.Next(0, 20_000), rnd.Next(0, 6_000), 0);
                            map.UpdateVisibility(p, refresh: iter % 5 == 0);
                        }
                        finally { turn.Exit(); }
                    }
                }
                catch (Exception error) { lock (errors) errors.Add(error); }
            }));
        }

        tasks.Add(Task.Run(async () =>
        {
            var turn = new WorldTurn(world);
            try
            {
                for (var iter = 0; iter < 20; iter++)
                {
                    await turn.EnterWorldAsync(ct);
                    try
                    {
                        foreach (var p in players) map.UpdateVisibility(p);
                    }
                    finally { turn.Exit(); }
                }
            }
            catch (Exception error) { lock (errors) errors.Add(error); }
        }));

        await Task.WhenAll(tasks);
        Assert.Empty(errors);

        foreach (var p in players)
        {
            map.UpdateVisibility(p);
        }

        foreach (var viewer in players)
        {
            foreach (var seenKey in viewer.Seeing)
            {
                var seen = players.Single(x => x.Key == seenKey);
                Assert.Contains(viewer, seen.SeenBy);
            }
            foreach (var seer in viewer.SeenBy)
                Assert.Contains(viewer.Key, seer.Seeing);
        }
    }
}
