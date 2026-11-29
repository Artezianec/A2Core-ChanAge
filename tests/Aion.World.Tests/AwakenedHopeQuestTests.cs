using Aion.Protocol.Native;
using Aion.World;
using Xunit;

namespace Aion.World.Tests;

/// <summary>
/// HQ1102120 Awakened Hope: Caelid in Caelid's office (World_L_Barracks_04_MapEvent on Dawn barracks layer 101001).
/// </summary>
public sealed class AwakenedHopeQuestTests
{
    const long Now = 1_760_010_200_000;
    const string BarracksEvent = "World_L_Barracks_04_MapEvent";

    static async Task AdvanceToStepAsync(GameSession session, string code, int step)
    {
        if (session.Quests!.Get(code) is null)
            await session.QuestCommandAsync("QuestAdd", code, default);
        for (var guard = 0; guard < 12 && session.Quests!.Get(code) is { Status: QuestLog.Incomplete, Step: var s } && s < step; guard++)
            await session.QuestCommandAsync("QuestCompleteStep", code, default);
        Assert.True(session.Quests!.Get(code)!.Step >= step, $"expected {code} step>={step}");
    }

    static async Task EnterDawnBarracksViaDoorAsync(GameSession session, long now)
    {
        var moved = session.EnterDungeonById(2, now);
        Assert.NotEmpty(moved);
        await session.HandleAsync(new PacketWriter().U16(0x3622).I32(1).ToArray(), now + 30);
        await session.TickAsync(now + 40);
        Assert.Equal(101001, session.MapId);
        Assert.NotEqual(0, session.InstanceKey);
    }

    [Fact]
    public async Task Step_1_starts_Barracks_04_and_spawns_Caelid_on_first_entry()
    {
        var store = new FakeCharacterStore();
        var session = await GameSessionTestHelpers.EnterSharedWorldAsync(store, Now, level: 18);
        await AdvanceToStepAsync(session, "HQ1102120", 1);

        await EnterDawnBarracksViaDoorAsync(session, Now + 100);

        var run = await MapEventScenarioHelpers.WaitForMapEventRunAsync(session, BarracksEvent, Now + 200);
        Assert.NotNull(run);
        _ = session.QuestWorldGatingForTests(Now + 250);
        Assert.Contains(session.Targets!.Values, t => t.Name == "N_Kalid_L1_02" && t.NpcId == 2930005 && !t.Dead && !t.CorpseRemoved);
    }

    [Fact]
    public async Task Step_1_spawns_Caelid_after_reusing_vacated_barracks_copy()
    {
        var store = new FakeCharacterStore();
        var session = await GameSessionTestHelpers.EnterSharedWorldAsync(store, Now + 50_000, level: 18);
        await AdvanceToStepAsync(session, "HQ1102120", 1);

        await EnterDawnBarracksViaDoorAsync(session, Now + 50_100);
        Assert.NotNull(await MapEventScenarioHelpers.WaitForMapEventRunAsync(session, BarracksEvent, Now + 50_200));

        await session.HandleAsync(new PacketWriter().U16(0x4004).ToArray(), Now + 50_300);
        await session.HandleAsync(new PacketWriter().U16(0x3622).I32(1).ToArray(), Now + 50_350);
        Assert.Equal(0, session.InstanceKey);

        await EnterDawnBarracksViaDoorAsync(session, Now + 50_500);

        var run = await MapEventScenarioHelpers.WaitForMapEventRunAsync(session, BarracksEvent, Now + 50_600);
        Assert.NotNull(run);
        _ = session.QuestWorldGatingForTests(Now + 50_650);
        Assert.Contains(session.Targets!.Values, t => t.Name == "N_Kalid_L1_02" && !t.Dead && !t.CorpseRemoved);
    }
}