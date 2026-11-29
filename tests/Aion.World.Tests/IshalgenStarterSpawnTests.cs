using Aion.Protocol.Native;
using Aion.World;
using Xunit;

namespace Aion.World.Tests;

/// <summary>Map 1100 field NPCs must all appear at world entry (under streaming threshold).</summary>
public sealed class IshalgenStarterSpawnTests
{
    const long Now = 1_760_010_000_000;

    static int? NpcAppearKey(byte[] packet)
    {
        if (GameSessionTestHelpers.Op(packet) != 0x3641) return null;
        var reader = new PacketReader(packet) { Offset = 2 };
        return (int)reader.Varint();
    }

    [Fact]
    public async Task Streaming_uses_catalog_spawn_count_not_inflated_targets()
    {
        var store = new FakeCharacterStore();
        var session = await GameSessionTestHelpers.EnterFreshSharedWorldAsync(store, Now, race: 2, level: 1, trainingDummy: false);
        Assert.Equal(309, GameSessionTestHelpers.LiveGameData.Spawns(1100).Count);
        var map = session.WorldPlayer?.Map ?? throw new InvalidOperationException("no map");
        var villager = map.Targets.Values.First(t => t.Name.StartsWith("N_D0_R3_Villager", StringComparison.Ordinal));
        var template = villager;
        for (var i = 0; i < 800; i++)
        {
            var key = 50_000 + i;
            map.Targets[key] = new Target
            {
                Key = key, Name = $"Inflate_{i}", Hp = template.Hp, HpMax = template.HpMax,
                Position = new Vector3d(i * 100, 0, 0), NpcId = template.NpcId, Level = template.Level,
                Direction = 0, Relationship = template.Relationship, Aggressive = false,
            };
        }
        Assert.True(session.Targets!.Count > GameSession.StreamNpcsAbove);
        var farFromVillager = new Vector3d(villager.Position.X + 50_000, villager.Position.Y, villager.Position.Z);
        session.Teleport(1100, farFromVillager, Now + 50);
        var load = await session.HandleAsync(new PacketWriter().U16(0x3622).I32(1).ToArray(), Now + 60);
        Assert.Contains(load, p => NpcAppearKey(p) == villager.Key);
    }

    [Fact]
    public async Task Dark_starter_map_sends_all_non_removed_NPCs_at_entry()
    {
        var store = new FakeCharacterStore();
        var session = await GameSessionTestHelpers.EnterFreshSharedWorldAsync(store, Now, race: 2, level: 1, trainingDummy: false);
        Assert.Equal(1100, session.MapId);

        var data = GameSessionTestHelpers.LiveGameData;
        Assert.Equal(309, data.Spawns(1100).Count);
        Assert.Equal(309, session.Targets!.Count);
        Assert.False(session.Targets.Values.Any(t => t.CorpseRemoved), "fresh map must not pre-mark corpses removed");

        session.Teleport(1100, GameSessionTestHelpers.MapStartOrDefault(1100), Now + 100);
        var load = await session.HandleAsync(new PacketWriter().U16(0x3622).I32(1).ToArray(), Now + 110);
        var appears = load.Count(p => GameSessionTestHelpers.Op(p) == 0x3641);
        Assert.Equal(309, appears);
    }
}