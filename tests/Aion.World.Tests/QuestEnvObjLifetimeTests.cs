using System.Reflection;
using Aion.Application.Gameplay;
using Aion.Protocol.Native;
using Aion.World;
using Xunit;

namespace Aion.World.Tests;

/// <summary>Chunk C: used-object receipts, field reload persistence, re-show when a new step needs the placement.</summary>
public sealed class QuestEnvObjLifetimeTests
{
    const long Now = 1_760_510_000_000;
    const int FieldEventMap = 510036;
    const int S1ChestEnv = 1100130;

    static object GetField(GameSession session, string name) =>
        typeof(GameSession).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!;

    static HashSet<int> UsedObjects(GameSession session) => (HashSet<int>)GetField(session, "usedObjects");

    static async Task<(GameSession Session, WorldObject Obj, int Index, int Key)> NearChestAsync(FakeCharacterStore store, long now)
    {
        var session = await GameSessionTestHelpers.EnterFreshSharedWorldAsync(store, now, race: 1, level: 41);
        var objects = WorldObjects.ObjectsOn(FieldEventMap).ToList();
        var index = objects.FindIndex(o => o.Env == S1ChestEnv);
        Assert.True(index >= 0);
        var obj = objects[index];
        session.Teleport(FieldEventMap, obj.At, now);
        await session.HandleAsync(new PacketWriter().U16(0x3622).I32(1).ToArray(), now);
        await MapEventScenarioHelpers.SyncPositionAsync(session, obj.At, now + 5);
        return (session, obj, index, WorldObjects.FirstKey + index);
    }

    static async Task OpenChestOnceAsync(GameSession session, WorldObject obj, int key, long now)
    {
        var replies = await session.HandleAsync(new PacketWriter().U16(0x3636).Varint((uint)key).ToArray(), now);
        if (obj.InteractTime > 0)
            await session.TickAsync(now + obj.InteractTime + 200);
        Assert.Contains(replies, p => GameSessionTestHelpers.Op(p) == 0x3635);
    }

    [Fact]
    public async Task Treasure_chest_stays_consumed_after_field_reload_and_skips_receipt_double_loot()
    {
        var store = new FakeCharacterStore();
        var (session, obj, _, key) = await NearChestAsync(store, Now);
        await OpenChestOnceAsync(session, obj, key, Now + 20);
        Assert.Contains(store.QuestEnvironmentUses, u => u.MapId == FieldEventMap && u.EnvId == S1ChestEnv);

        await session.HandleAsync(new PacketWriter().U16(0x3622).I32(1).ToArray(), Now + 100);
        Assert.Contains(UsedObjects(session), i => i >= 0);

        var again = await session.HandleAsync(new PacketWriter().U16(0x3636).Varint((uint)key).ToArray(), Now + 200);
        Assert.Contains(again, p => GameSessionTestHelpers.Op(p) == 0x3637 && p.Length >= 4 && p[2] == 1);
    }

}