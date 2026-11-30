using System.Reflection;
using Aion.Protocol.Native;
using Aion.World;
using Xunit;

namespace Aion.World.Tests;

/// <summary>Chunk D: quest gating change runs ObjectVisibility so idle players see newly un-hidden env objects.</summary>
public sealed class QuestGatingEnvVisibilityTests
{
    const long Now = 1_760_520_000_000;
    const int FieldEventMap = 510036;
    const int S1ChestEnv = 1100130;

    static HashSet<int> RemovedObjects(GameSession session) =>
        (HashSet<int>)typeof(GameSession).GetField("removedObjects", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!;

    static HashSet<int> ShownObjects(GameSession session) =>
        (HashSet<int>)typeof(GameSession).GetField("shownObjects", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!;

    static int? EnvObjSpawnId(byte[] packet)
    {
        if (GameSessionTestHelpers.Op(packet) != 0x3634 || packet.Length < 12) return null;
        var reader = new PacketReader(packet) { Offset = 2 };
        _ = reader.Varint();
        if (reader.U8() != 4) return null;
        _ = reader.U8();
        return reader.I32();
    }

    [Fact]
    public async Task ApplyQuestWorldGating_spawns_nearby_object_after_map_event_unhide_without_movement()
    {
        var store = new FakeCharacterStore();
        var session = await GameSessionTestHelpers.EnterFreshSharedWorldAsync(store, Now, race: 1, level: 41);
        var mapId = 1000;
        var index = WorldObjects.ObjectsOn(mapId).ToList().FindIndex(o => o.Env == 1200530);
        Assert.True(index >= 0);
        var obj = WorldObjects.ObjectsOn(mapId).ToList()[index];
        session.Teleport(mapId, obj.At, Now);
        await session.HandleAsync(new PacketWriter().U16(0x3622).I32(1).ToArray(), Now);
        await MapEventScenarioHelpers.SyncPositionAsync(session, obj.At, Now + 5);
        Assert.NotNull(session.Position);
        Assert.Equal(mapId, session.MapId);
        RemovedObjects(session).Add(index);
        ShownObjects(session).Remove(index);

        var hidden = session.QuestWorldGatingForTests(Now + 10);
        Assert.DoesNotContain(hidden, p => EnvObjSpawnId(p) == 1200530);

        RemovedObjects(session).Remove(index);
        var shown = session.QuestWorldGatingForTests(Now + 20);
        Assert.Contains(shown, p => EnvObjSpawnId(p) == 1200530);
    }

    [Fact]
    public async Task HQ1101011_supply_chest_still_emits_0x363c_after_step_opens()
    {
        var session = await GameSessionTestHelpers.EnterSharedWorldAsync(new FakeCharacterStore(), Now + 1000, level: 55);
        if (session.Quests!.Get("HQ1101011") is null)
            await session.QuestCommandAsync("QuestAdd", "HQ1101011", default);
        for (var guard = 0; guard < 12 && session.Quests!.Get("HQ1101011") is { Step: var s } && s < 3; guard++)
            await session.QuestCommandAsync("QuestCompleteStep", "HQ1101011", default);
        var mapId = 1000;
        var index = WorldObjects.ObjectsOn(mapId).ToList().FindIndex(o => o.Env == 1200530);
        var obj = WorldObjects.ObjectsOn(mapId).ToList()[index];
        session.Teleport(mapId, obj.At, Now + 2000);
        await session.HandleAsync(new PacketWriter().U16(0x3622).I32(1).ToArray(), Now + 2010);
        var packets = session.QuestWorldGatingForTests(Now + 2020);
        Assert.Contains(packets, p => GameSessionTestHelpers.Op(p) == 0x363c);
    }
}