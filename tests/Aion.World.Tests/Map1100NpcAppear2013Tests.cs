using Aion.Core;
using Aion.Protocol.Native;
using Aion.World;
using Xunit;

namespace Aion.World.Tests;

/// <summary>Map 1100 (Ishalgen) field NpcAppear wire on client 2.0.13 (legacy mask, patrol walk, companion HP, VeilJewel abnormal).</summary>
public sealed class Map1100NpcAppear2013Tests : IDisposable
{
    readonly ClientProtocolSettings previous;
    readonly WireVersion previousWire;

    const long Now = 1_760_010_000_000;

    public Map1100NpcAppear2013Tests()
    {
        previous = ClientProtocolRuntime.Current;
        previousWire = WireContext.Current;
        ClientProtocolRuntime.Initialize(ClientProtocolSettings.Parse("2.0.13"));
        WireContext.Current = WireVersion.V213;
    }

    public void Dispose()
    {
        ClientProtocolRuntime.Initialize(previous);
        WireContext.Current = previousWire;
    }

    static int ReadHpVarint(byte[] packet)
    {
        var reader = new PacketReader(packet) { Offset = 2 };
        _ = reader.Varint();
        _ = reader.U16();
        _ = reader.U8();
        _ = reader.U32();
        reader.Offset += 2 + 4 * 3 + 4 + 2 + 1;
        return (int)reader.Varint();
    }

    static ushort ReadMask(byte[] packet)
    {
        var reader = new PacketReader(packet) { Offset = 2 };
        _ = reader.Varint();
        return reader.U16();
    }

    [Fact]
    public async Task Galond_companion_uses_999999_hp_on_appear()
    {
        var store = new FakeCharacterStore();
        var session = await GameSessionTestHelpers.EnterFreshSharedWorldAsync(store, Now, race: 2, level: 1, trainingDummy: false);
        var galond = session.Targets!.Values.First(t => t.Name == "N_D0_Q_Galond_03");
        Assert.Equal(Combat.OfficialCompanionHp, galond.HpMax);
        var wire = GamePackets.NpcAppear(galond.Appearance());
        Assert.Equal(Combat.OfficialCompanionHp, ReadHpVarint(wire));
    }

    [Fact]
    public async Task Patrolling_villager_appear_has_walk_mask()
    {
        var store = new FakeCharacterStore();
        var session = await GameSessionTestHelpers.EnterFreshSharedWorldAsync(store, Now, race: 2, level: 1, trainingDummy: false);
        var patrol = session.Targets!.Values.First(t => t.Name == "N_D0_R3_Villager_F_OnWay_1");
        Assert.True(patrol.Walking);
        Assert.NotEqual(0, patrol.Direction);
        var appear = GamePackets.NpcAppear(patrol.Appearance());
        Assert.True((ReadMask(appear) & 0x2005) == 0x2005, $"mask 0x{ReadMask(appear):x4} should include walk 0x2005");
    }

    [Fact]
    public async Task VeilJewel_sends_split_abnormal_after_appear()
    {
        var store = new FakeCharacterStore();
        var session = await GameSessionTestHelpers.EnterFreshSharedWorldAsync(store, Now, race: 2, level: 1, trainingDummy: false);
        var veil = session.Targets!.Values.First(t => t.Name == "N_D0_VeilJewel_01");
        var packets = StaggerGaugeCombat.NpcAppearPackets(veil.Appearance(), veil);
        Assert.Equal(2, packets.Count);
        Assert.Equal(0x3641, GameSessionTestHelpers.Op(packets[0]));
        Assert.Equal(0x382a, GameSessionTestHelpers.Op(packets[1]));
    }

    [Fact]
    public void V13_mask_stays_legacy_without_social()
    {
        var npc = new NpcAppearance(1, 2950854, Vector3d.Zero, 90, 266, 266, 1, 3, false, false);
        var wire = GamePackets.NpcAppear(npc);
        var reader = new PacketReader(wire) { Offset = 2 };
        _ = reader.Varint();
        Assert.Equal(0x2004, reader.U16());
    }
}