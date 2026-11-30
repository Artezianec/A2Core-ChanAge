using Aion.Protocol.Native;
using Aion.World;
using Xunit;

namespace Aion.World.Tests;

/// <summary>
/// Shared Notos Legion office door (dungeon 87): concurrent Caelid-office quests, early exit, and instanceReturn.
/// Quest codes HQ1102600, HQ1102920, DQ1202036 (step 1 ClearMapEvent on office layers).
/// </summary>
public sealed class CaelidOfficeDoorTests
{
    const long Now = 1_761_200_000_000;
    const int FieldMap = 1010;
    const int OfficeLayerMap = 101022;
    const int OfficeDungeonId = 87;
    const string EnterDoorName = "E_L1_ZumionVillage_NortosLegionOffice_LayerEnterDoor_001";

    static byte[] Loaded() => new PacketWriter().U16(0x3622).I32(1).ToArray();
    static byte[] Use(int key) => new PacketWriter().U16(0x3636).U8(1).Varint((uint)key).I64(0).I32(0).ToArray();

    static (int Index, WorldObject Door, int Key) FieldEnterDoor()
    {
        var objects = WorldObjects.ObjectsOn(FieldMap);
        var index = objects.ToList().FindIndex(o => o.Name == EnterDoorName);
        Assert.True(index >= 0, EnterDoorName);
        return (index, objects[index], WorldObjects.FirstKey + index);
    }


    static async Task AdvanceToStepAsync(GameSession session, string code, int step)
    {
        if (session.Quests!.Get(code) is null)
            await session.QuestCommandAsync("QuestAdd", code, default);
        for (var guard = 0; guard < 12 && session.Quests!.Get(code) is { Status: QuestLog.Incomplete, Step: var s } && s < step; guard++)
            await session.QuestCommandAsync("QuestCompleteStep", code, default);
        Assert.True(session.Quests!.Get(code)!.Step >= step, $"{code} step>={step}");
    }

    static int ClearMapEventGoal(GameSession session, string code)
    {
        var quest = session.Quests!.Get(code)!;
        var step = session.Quests!.CurrentStep(quest)!;
        var idx = step.Objectives.ToList().FindIndex(o => o.Type == "ClearMapEvent");
        Assert.True(idx >= 0, $"{code} ClearMapEvent objective");
        return quest.Goals[idx];
    }

    static async Task<GameSession> AtFieldDoorAsync(long now, int level = 40)
    {
        var store = new FakeCharacterStore();
        var session = await GameSessionTestHelpers.EnterSharedWorldAsync(store, now, level);
        var (_, door, _) = FieldEnterDoor();
        session.Teleport(FieldMap, door.At, now + 10);
        await session.HandleAsync(Loaded(), now + 20);
        session.SetPositionForTests(door.At);
        return session;
    }

    static async Task EnterOfficeViaDoorAsync(GameSession session, long now)
    {
        var (_, door, key) = FieldEnterDoor();
        session.SetPositionForTests(door.At);
        var use = await session.HandleAsync(Use(key), now);
        Assert.Contains(use, p => GameSessionTestHelpers.Op(p) == 0x3621);
        await session.HandleAsync(Loaded(), now + 30);
        Assert.Equal(OfficeLayerMap, session.MapId);
        Assert.NotEqual(0, session.InstanceKey);
    }

    [Fact]
    public async Task Two_concurrent_office_quests_both_enter_through_shared_door()
    {
        var session = await AtFieldDoorAsync(Now);
        await AdvanceToStepAsync(session, "HQ1102600", 1);
        await AdvanceToStepAsync(session, "HQ1102920", 1);
        await EnterOfficeViaDoorAsync(session, Now + 100);
    }

    [Fact]
    public async Task After_one_office_quest_finishes_the_other_still_enters()
    {
        var session = await AtFieldDoorAsync(Now + 10_000);
        await AdvanceToStepAsync(session, "HQ1102600", 1);
        await AdvanceToStepAsync(session, "HQ1102920", 1);
        await session.QuestCommandAsync("QuestComplete", "HQ1102600", default);
        Assert.True(session.Quests!.Get("HQ1102600")!.Status is QuestLog.Complete or QuestLog.Rewarded);

        await EnterOfficeViaDoorAsync(session, Now + 10_200);
        var run = session.MapEventRuns.FirstOrDefault(r =>
            r.Name.Equals("World_L_A_Layer_ZumionVillage_NortosLegionOffice_02_MapEvent", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(run);
    }

    [Fact]
    public async Task Early_exit_before_clear_does_not_credit_ClearMapEvent_or_rewards()
    {
        var session = await AtFieldDoorAsync(Now + 20_000);
        await AdvanceToStepAsync(session, "HQ1102600", 1);
        var entryAt = session.Position!.Value;
        var goalBefore = ClearMapEventGoal(session, "HQ1102600");
        await EnterOfficeViaDoorAsync(session, Now + 20_100);

        var leave = await session.HandleAsync(new PacketWriter().U16(0x4004).ToArray(), Now + 20_210);
        Assert.Contains(leave, p => GameSessionTestHelpers.Op(p) == 0x3621);
        await session.HandleAsync(Loaded(), Now + 20_250);
        Assert.Equal(FieldMap, session.MapId);
        Assert.Equal(0, session.InstanceKey);
        Assert.Equal(goalBefore, ClearMapEventGoal(session, "HQ1102600"));
        Assert.Equal(QuestLog.Incomplete, session.Quests!.Get("HQ1102600")!.Status);
        var pos = session.Position!.Value;
        Assert.True(Math.Abs(pos.X - entryAt.X) < 800 && Math.Abs(pos.Y - entryAt.Y) < 800,
            $"exit should land near field entry ({entryAt.X},{entryAt.Y}), got ({pos.X},{pos.Y})");
    }

    [Fact]
    public async Task EnterDungeon_by_id_admits_when_only_one_of_three_gates_is_open()
    {
        var session = await AtFieldDoorAsync(Now + 30_000);
        await AdvanceToStepAsync(session, "DQ1202036", 1);
        var moved = session.EnterDungeonById(OfficeDungeonId, Now + 30_100);
        Assert.NotEmpty(moved);
        await session.HandleAsync(moved[^1], Now + 30_110);
        await session.HandleAsync(Loaded(), Now + 30_120);
        Assert.Equal(OfficeLayerMap, session.MapId);
    }
}