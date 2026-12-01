using Aion.Protocol.Native;
using Aion.World;
using Xunit;
using Xunit.Abstractions;

namespace Aion.World.Tests;

/// <summary>
/// HQ1102170 Kaisinel's Seal: Illusion Sanctum (Dungeon_L_0004 / map 210004). Gauss is a Monster-template CloseNpc;
/// the client does not open step talk, so proximity fallback must credit the objective before the reward door opens.
/// </summary>
public sealed class Hq1102170IllusionSanctumTests(ITestOutputHelper output)
{
    const long Now = 1_760_310_000_000;
    const int DungeonId = 210004;
    const int FieldMap = 1010;
    const string MapEvent = "Dungeon_L_0004_MapEvent";
    const int GaussNpcId = 2701399;

    static byte[] Loaded() => new PacketWriter().U16(0x3622).I32(1).ToArray();

    static Vector3d PortalAt =>
        WorldObjects.ObjectsOn(FieldMap).Single(o => o.Name == "E_Dungeon_L_0004_EnterPortal_001_1").At;

    static async Task<GameSession> EnterIllusionSanctumAsync(FakeCharacterStore store)
    {
        var session = await GameSessionTestHelpers.EnterFreshSharedWorldAsync(store, Now, race: 1, level: 21, trainingDummy: true);
        await session.QuestCommandAsync("QuestAdd", "HQ1102170", default);
        await session.QuestCommandAsync("QuestSetStep", "HQ1102170", default, 1);
        session.Teleport(FieldMap, PortalAt, Now + 100);
        await session.HandleAsync(Loaded(), Now + 110);
        Assert.NotEmpty(session.EnterDungeonById(DungeonId, Now + 200));
        await session.HandleAsync(Loaded(), Now + 210);
        Assert.Equal(DungeonId, session.MapId);
        session.NoCool = true;
        return session;
    }

    [Fact]
    public async Task HQ1102170_ClearMapEvent_credits_after_dungeon_script_finishes()
    {
        var store = new FakeCharacterStore();
        var session = await EnterIllusionSanctumAsync(store);
        var run = await MapEventScenarioHelpers.WaitForMapEventRunAsync(session, MapEvent, Now + 600, attempts: 24);
        Assert.NotNull(run);

        var t = Now + 1000;
        var finished = await MapEventScenarioHelpers.PlayMapEventScriptAsync(session, run!, t, maxSeconds: 900);
        if (!finished && run!.StageOrder == 4 && run.StepOrder == 9)
        {
            var boss = session.Targets!.Values.FirstOrDefault(n => n.NpcId == GaussNpcId && !n.Dead);
            if (boss is not null)
            {
                await MapEventScenarioHelpers.SyncPositionAsync(session, boss.Position, t + 50_000);
                for (var i = 0; i < 8 && run.Status != MapEventRun.Complete; i++, t += 3500)
                    await session.TickAsync(t);
            }
            finished = await MapEventScenarioHelpers.PlayMapEventScriptAsync(session, run, t + 1000, maxSeconds: 600);
        }
        foreach (var note in session.MapEventNotes) output.WriteLine(note);

        Assert.True(finished || run!.Status == MapEventRun.Complete,
            $"Dungeon_L_0004 should finish (finished={finished}, status={run.Status}, stage={run.StageOrder}, step={run.StepOrder}, goals=[{string.Join(',', run.Goals)}])");

        await MapEventScenarioHelpers.FlushQuestMapEventClearsAsync(session, Now + 500_000);

        var q = session.Quests!.Get("HQ1102170")!;
        Assert.True(q.Goals[0] > 0 || q.Step > 1,
            "ClearMapEvent for Dungeon_L_0004_MapEvent should credit HQ1102170 step 1");
    }

    [Fact]
    public async Task Gauss_CloseNpc_proximity_fallback_fires_on_boss_talk_step()
    {
        var session = await EnterIllusionSanctumAsync(new FakeCharacterStore());
        var run = await MapEventScenarioHelpers.WaitForMapEventRunAsync(session, MapEvent, Now + 600, attempts: 24);
        Assert.NotNull(run);

        long t = Now + 2000;
        for (var i = 0; i < 400 && run!.StageOrder < 4; i++, t += 800)
        {
            await session.TickAsync(t);
            await MapEventScenarioHelpers.PlayMapEventScriptAsync(session, run, t, maxSeconds: 1, capture: null);
            await MapEventScenarioHelpers.KillHostilesOnMapAsync(session, MapEventScenarioHelpers.BasicAttackSkill(session), t);
        }

        Assert.True(run.StageOrder >= 4 || run.Status == MapEventRun.Complete,
            $"expected boss stage (stage={run.StageOrder}, step={run.StepOrder})");

        if (run.Status == MapEventRun.Complete) return;

        var gaussOpen = run.Open.Any(x => x.Objective.Type == "CloseNpc"
            && (x.Objective.Npcs ?? []).Contains(GaussNpcId));
        if (!gaussOpen)
        {
            for (var i = 0; i < 120; i++, t += 800)
            {
                await session.TickAsync(t);
                await MapEventScenarioHelpers.PlayMapEventScriptAsync(session, run, t, maxSeconds: 1, capture: null);
                gaussOpen = run.Open.Any(x => x.Objective.Type == "CloseNpc" && (x.Objective.Npcs ?? []).Contains(GaussNpcId));
                if (gaussOpen || run.Status == MapEventRun.Complete) break;
            }
        }

        if (run.Status == MapEventRun.Complete) return;
        Assert.True(gaussOpen, "Gauss CloseNpc should be open on the boss stage");

        var boss = session.Targets!.Values.FirstOrDefault(n => n.NpcId == GaussNpcId && !n.Dead);
        Assert.NotNull(boss);
        await MapEventScenarioHelpers.SyncPositionAsync(session, boss!.Position, t + 1000);

        var credited = false;
        for (var i = 0; i < 12 && !credited; i++, t += 600)
        {
            await session.TickAsync(t);
            credited = !run.Open.Any(x => x.Objective.Type == "CloseNpc" && (x.Objective.Npcs ?? []).Contains(GaussNpcId));
        }

        Assert.True(credited, "proximity fallback should credit Gauss CloseNpc without client talk UI");
    }
}