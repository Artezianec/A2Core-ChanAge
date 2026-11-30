using Aion.Protocol.Native;
using Aion.World;
using Xunit;
using static Aion.World.Tests.GameSessionTestHelpers;

namespace Aion.World.Tests;

/// <summary>Chunk E: early 0x363d cancel releases interaction; capsule reach for out-of-range F-use.</summary>
public sealed class QuestInteractStopTests
{
    const long Now = 1_761_100_000_000;
    const int WaterCrackEnv = 1200690;
    const int Map = 1010;

    static byte[] Use(int key) => new PacketWriter().U16(0x3636).U8(1).Varint((uint)key).I64(0).I32(0).ToArray();
    static byte[] Stop(int key) => new PacketWriter().U16(0x363d).Varint((uint)key).ToArray();

    static async Task<(GameSession Session, int Index, WorldObject Obj, int Key, int Goal)> WaterCrackReadyAsync(long now)
    {
        var store = new FakeCharacterStore();
        var session = await EnterSharedWorldAsync(store, now, level: 20);
        await session.QuestCommandAsync("QuestAdd", "HQ1102140", default);
        for (var i = 0; i < 4 && session.Quests!.Get("HQ1102140") is { Step: < 3 }; i++)
            await session.QuestCommandAsync("QuestCompleteStep", "HQ1102140", default);
        Assert.Equal(3, session.Quests!.Get("HQ1102140")!.Step);

        var objects = WorldObjects.ObjectsOn(Map);
        var index = objects.ToList().FindIndex(o => o.Env == WaterCrackEnv);
        Assert.True(index >= 0);
        var obj = objects[index];
        var key = WorldObjects.FirstKey + index;
        session.Teleport(Map, obj.At, now + 10);
        await session.HandleAsync(new PacketWriter().U16(0x3622).I32(1).ToArray(), now + 20);
        session.SetPositionForTests(obj.At);

        var quest = session.Quests.Get("HQ1102140")!;
        var goal = quest.Goals[session.Quests.CurrentStep(quest)!.Objectives.ToList().FindIndex(o => o.Type == "UseEnvObj")];
        return (session, index, obj, key, goal);
    }

    [Fact]
    public async Task Early_stop_sends_finish_and_available_without_completing()
    {
        var (session, _, obj, key, goalBefore) = await WaterCrackReadyAsync(Now);
        var channelMs = obj.InteractTime > 0 ? obj.InteractTime : 2500;
        var startAt = Now + 100;
        await session.HandleAsync(Use(key), startAt);
        var stop = await session.HandleAsync(Stop(key), startAt + 500);
        Assert.Contains(stop, p => Op(p) == 0x363e);
        Assert.Contains(stop, p => Op(p) == 0x8d6d);
        Assert.Contains(stop, p => Op(p) == 0x363b);
        Assert.DoesNotContain(stop, p => Op(p) == 0x363a);

        var quest = session.Quests!.Get("HQ1102140")!;
        var goalIdx = session.Quests.CurrentStep(quest)!.Objectives.ToList().FindIndex(o => o.Type == "UseEnvObj");
        Assert.Equal(goalBefore, quest.Goals[goalIdx]);

        var restart = await session.HandleAsync(Use(key), startAt + 600);
        Assert.Contains(restart, p => Op(p) == 0x3638);
    }

    [Fact]
    public async Task Stop_after_channel_due_still_completes()
    {
        var (session, _, obj, key, _) = await WaterCrackReadyAsync(Now + 10_000);
        var channelMs = obj.InteractTime > 0 ? obj.InteractTime : 2500;
        var startAt = Now + 10_100;
        await session.HandleAsync(Use(key), startAt);
        var stop = await session.HandleAsync(Stop(key), startAt + channelMs);
        Assert.Contains(stop, p => p.SequenceEqual(GamePackets.InteractEnvObjReply(key)));
    }

    [Fact]
    public async Task Duplicate_use_mid_channel_does_not_extend_timer()
    {
        var (session, _, obj, key, _) = await WaterCrackReadyAsync(Now + 20_000);
        var channelMs = obj.InteractTime > 0 ? obj.InteractTime : 2500;
        var startAt = Now + 20_100;
        await session.HandleAsync(Use(key), startAt);
        await session.HandleAsync(Use(key), startAt + 200);
        var earlyStop = await session.HandleAsync(Stop(key), startAt + 500);
        Assert.DoesNotContain(earlyStop, p => Op(p) == 0x363a);
        await session.HandleAsync(Use(key), startAt + 600);
        var lateStop = await session.HandleAsync(Stop(key), startAt + 600 + channelMs);
        Assert.Contains(lateStop, p => Op(p) == 0x363a);
    }

    [Fact]
    public async Task Out_of_range_refusal_includes_available_state()
    {
        var store = new FakeCharacterStore();
        var session = await EnterSharedWorldAsync(store, Now + 30_000, level: 20);
        var objects = WorldObjects.ObjectsOn(Map);
        var index = objects.ToList().FindIndex(o => o.Env == WaterCrackEnv);
        var obj = objects[index];
        var key = WorldObjects.FirstKey + index;
        var far = obj.At with { X = obj.At.X + obj.InteractRange + WorldObjects.InteractSlack + 500 };
        session.Teleport(Map, far, Now + 30_010);
        await session.HandleAsync(new PacketWriter().U16(0x3622).I32(1).ToArray(), Now + 30_020);
        session.SetPositionForTests(far);
        var refused = await session.HandleAsync(Use(key), Now + 30_030);
        Assert.Contains(refused, p => Op(p) == 0x3637);
        Assert.Contains(refused, p => Op(p) == 0x363b);
    }

    [Fact]
    public async Task Capsule_reach_refuses_xy_close_but_vertically_separated()
    {
        var store = new FakeCharacterStore();
        var session = await EnterSharedWorldAsync(store, Now + 40_000, level: 20);
        var objects = WorldObjects.ObjectsOn(Map);
        var index = objects.ToList().FindIndex(o => o.Env == WaterCrackEnv);
        var obj = objects[index];
        var key = WorldObjects.FirstKey + index;
        var tooHigh = obj.At with { Z = obj.At.Z + 600 };
        session.Teleport(Map, tooHigh, Now + 40_010);
        await session.HandleAsync(new PacketWriter().U16(0x3622).I32(1).ToArray(), Now + 40_020);
        session.SetPositionForTests(tooHigh);
        var refused = await session.HandleAsync(Use(key), Now + 40_030);
        Assert.Contains(refused, p => Op(p) == 0x3637);
        Assert.Contains(refused, p => Op(p) == 0x363b);

        session.Teleport(Map, obj.At, Now + 40_100);
        session.SetPositionForTests(obj.At);
        var ok = await session.HandleAsync(Use(key), Now + 40_110);
        Assert.Contains(ok, p => Op(p) == 0x3638);
    }
}