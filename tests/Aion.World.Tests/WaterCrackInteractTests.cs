using Aion.Protocol.Native;
using Aion.World;
using Xunit;
using static Aion.World.Tests.GameSessionTestHelpers;

namespace Aion.World.Tests;

/// <summary>HQ1102140 step 3: WaterCrack timed interact must complete on 0x363d after the channel (standing still).</summary>
public sealed class WaterCrackInteractTests
{
    const long Now = 1_761_000_000_000;
    const int WaterCrackEnv = 1200690;
    const int Map = 1010;

    [Fact]
    public async Task Interact_stop_after_channel_completes_quest_objective()
    {
        var store = new FakeCharacterStore();
        var session = await EnterSharedWorldAsync(store, Now, level: 20);
        await session.QuestCommandAsync("QuestAdd", "HQ1102140", default);
        for (var i = 0; i < 4 && session.Quests!.Get("HQ1102140") is { Step: < 3 }; i++)
            await session.QuestCommandAsync("QuestCompleteStep", "HQ1102140", default);
        Assert.Equal(3, session.Quests!.Get("HQ1102140")!.Step);

        var objects = WorldObjects.ObjectsOn(Map);
        var index = objects.ToList().FindIndex(o => o.Env == WaterCrackEnv);
        Assert.True(index >= 0);
        var obj = objects[index];
        var key = WorldObjects.FirstKey + index;
        session.Teleport(Map, obj.At, Now + 10);
        await session.HandleAsync(new PacketWriter().U16(0x3622).I32(1).ToArray(), Now + 10);
        session.SetPositionForTests(obj.At);

        var quest = session.Quests.Get("HQ1102140")!;
        var goal = session.Quests.CurrentStep(quest)!.Objectives.ToList().FindIndex(o => o.Type == "UseEnvObj");
        Assert.Equal(0, quest.Goals[goal]);

        var channelMs = obj.InteractTime > 0 ? obj.InteractTime : 2500;
        await session.HandleAsync(new PacketWriter().U16(0x3636).Varint(key).I64(0).I32(WaterCrackEnv).ToArray(), Now + 20);
        var stop = await session.HandleAsync(new PacketWriter().U16(0x363d).Varint(key).ToArray(), Now + 20 + channelMs);
        Assert.Contains(stop, p => p.SequenceEqual(GamePackets.InteractEnvObjReply(key)));
        Assert.Equal(1, session.Quests.Get("HQ1102140")!.Goals[goal]);
    }
}