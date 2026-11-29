using System.Diagnostics;
using Aion.Protocol.Native;
using Aion.World;
using Xunit;

namespace Aion.World.Tests;

/// <summary>Cast replies must not wait on a slow inventory store (Power Shard 0x561b defers to session follow-up).</summary>
public sealed class CastInventoryDeferTests
{
    const long Now = 1_760_300_000_000;
    const int Shard = 533460001;
    const long ShardWire = 9200;
    static readonly TimeSpan SlowInventory = TimeSpan.FromSeconds(2);

    [Fact]
    public async Task Cast_includes_skill_start_before_slow_inventory_reload_completes()
    {
        var store = new FakeCharacterStore { InventoryAsyncDelay = SlowInventory };
        var session = await GameSessionTestHelpers.EnterSharedWorldAsync(store, Now, level: 10, rng: new Random(11));
        store.Items.Add(FakeCharacterStore.BagItem(Shard, 100, ShardWire));
        await GameSessionTestHelpers.LoadInventoryAsync(session, Now);
        await session.HandleAsync(new PacketWriter().U16(GameSession.SealStoneRegisterRq).I64(ShardWire).ToArray(), Now);
        var spawn = GameSessionTestHelpers.LiveGameData.Spawns(1010).First(s => s.Relationship == 6 && s.Function == "None");
        var at = new Vector3d(spawn.Position[0], spawn.Position[1], spawn.Position[2]);
        session.Teleport(1010, at, Now);
        await session.HandleAsync(new PacketWriter().U16(0x3622).I32(1).ToArray(), Now);
        var target = session.Targets!.Values.First(t => t.NpcId == spawn.NpcId);
        var skill = MapEventScenarioHelpers.BasicAttackSkill(session);
        var castWire = MapEventScenarioHelpers.CombatCast(skill, target.Key, at);

        var sw = Stopwatch.StartNew();
        var castReplies = await session.HandleAsync(castWire, Now + 1000);
        sw.Stop();

        Assert.True(sw.Elapsed < SlowInventory - TimeSpan.FromMilliseconds(200),
            $"cast waited {sw.Elapsed.TotalMilliseconds:F0} ms for inventory");
        Assert.Contains(castReplies, p => GameSessionTestHelpers.Op(p) == 0x3802);
        Assert.DoesNotContain(castReplies, p => GameSessionTestHelpers.Op(p) == 0x561b);

        var followUp = await session.TickAsync(Now + 1100);
        Assert.Contains(followUp, p => GameSessionTestHelpers.Op(p) == 0x561b);
        Assert.Equal(100 - session.SealStoneConsumption(skill), store.Items.Single(i => i.TemplateId == Shard).Quantity);
    }

    [Fact]
    public async Task Cast_without_seal_stone_never_touches_inventory_on_reply()
    {
        var store = new FakeCharacterStore { InventoryAsyncDelay = SlowInventory };
        var session = await GameSessionTestHelpers.EnterSharedWorldAsync(store, Now, level: 10, rng: new Random(12));
        await GameSessionTestHelpers.LoadInventoryAsync(session, Now);
        var dummy = session.Targets![Combat.TrainingDummyKey];
        var skill = MapEventScenarioHelpers.BasicAttackSkill(session);
        var wire = MapEventScenarioHelpers.CombatCast(skill, dummy.Key, session.Position!.Value);

        var sw = Stopwatch.StartNew();
        var replies = await session.HandleAsync(wire, Now + 2000);
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(500));
        Assert.Contains(replies, p => GameSessionTestHelpers.Op(p) == 0x3802);
    }
}