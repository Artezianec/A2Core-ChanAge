using Aion.Core;
using Aion.Protocol.Native;
using Xunit;

namespace Aion.World.Tests;

/// <summary>2.0.13 Ishalgen quest talk targets must use legacy mask 0x3641 wire and stay on their world template ids.</summary>
[Collection(nameof(ClientProtocolIsolationCollection))]
public sealed class IshalgenQuestNpcAppear2013Tests : IDisposable
{
    readonly ClientProtocolSettings previous;
    readonly WireVersion previousWire;

    const long Now = 1_760_010_000_000;
    const uint OfficialPelleirUniqueKey = 0x3CB0BA0B;

    public IshalgenQuestNpcAppear2013Tests()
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

    static bool TryNpcKey(byte[] packet, out int key)
    {
        key = 0;
        if (GameSessionTestHelpers.Op(packet) != 0x3641 || packet.Length < 4) return false;
        var reader = new PacketReader(packet) { Offset = 2 };
        key = (int)reader.Varint();
        return true;
    }

    static void AssertLegacyMaskNpcAppear(byte[] packet, int expectedTemplateId)
    {
        Assert.Equal(0x3641, GameSessionTestHelpers.Op(packet));
        var reader = new PacketReader(packet) { Offset = 2 };
        _ = reader.Varint();
        Assert.Equal(0x2004, reader.U16());
        Assert.Equal(0, reader.U8());
        Assert.Equal((uint)expectedTemplateId, reader.U32());
    }

    static int ReadAppearCharLevel(byte[] packet)
    {
        var reader = new PacketReader(packet) { Offset = 2 };
        _ = reader.Varint();
        _ = reader.U16();
        _ = reader.U8();
        _ = reader.U32();
        reader.Offset += 2;
        reader.Offset += 4 * 3 + 4 + 2 + 1;
        _ = reader.Varint();
        _ = reader.Varint();
        reader.Offset += 13 * 4;
        _ = reader.U8();
        _ = reader.Varint();
        _ = reader.U8();
        _ = reader.U8();
        return reader.I32();
    }

    static uint ReadAppearUniqueKey(byte[] packet)
    {
        var reader = new PacketReader(packet) { Offset = 2 };
        _ = reader.Varint();
        _ = reader.U16();
        _ = reader.U8();
        _ = reader.U32();
        reader.Offset += 2;
        reader.Offset += 4 * 3 + 4 + 2 + 1;
        _ = reader.Varint();
        _ = reader.Varint();
        reader.Offset += 13 * 4;
        _ = reader.U8();
        _ = reader.Varint();
        _ = reader.U8();
        _ = reader.U8();
        _ = reader.I32();
        return reader.U32();
    }

    [Fact]
    public void Field_quest_npc_template_is_not_capture_aliased()
    {
        Assert.False(OfficialStarterHubNpcs.ShouldResolveAppearTemplate(2950854));
        Assert.True(OfficialStarterHubNpcs.ShouldResolveAppearTemplate(2930020));
    }

    [Fact]
    public async Task V13_load_complete_burst_rebuilds_Pelleir_with_mask_wire()
    {
        var store = new FakeCharacterStore();
        var session = await GameSessionTestHelpers.EnterFreshSharedWorldAsync(store, Now, race: 2, level: 1, trainingDummy: false);
        await session.QuestCommandAsync("QuestAdd", "HQ2101010", default);
        var wireId = store.States[0].WireId;
        var select = new PacketWriter().U16(0x83A9)
            .I32(14430).I32(-1210).I32(7248)
            .I32(1100)
            .Varint(wireId)
            .ToArray();
        _ = await session.HandleAsync(select, Now + 200);
        var load = await session.HandleAsync(new PacketWriter().U16(0x6AF4).ToArray(), Now + 250);
        var pelleir = session.Targets!.Values.First(n => n.NpcId == 2950854);
        var appears = load.Where(p => GameSessionTestHelpers.Op(p) == 0x3641).ToList();
        Assert.Contains(appears, p => TryNpcKey(p, out var k) && k == pelleir.Key);
        var pelleirAppear = appears.First(p => TryNpcKey(p, out var k) && k == pelleir.Key);
        AssertLegacyMaskNpcAppear(pelleirAppear, 2950854);
        Assert.Equal(12, ReadAppearCharLevel(pelleirAppear));
        Assert.Equal(OfficialPelleirUniqueKey, ReadAppearUniqueKey(pelleirAppear));
    }

    [Fact]
    public async Task V13_citizens_wire_npcdata_char_level_without_cap()
    {
        var store = new FakeCharacterStore();
        var session = await GameSessionTestHelpers.EnterFreshSharedWorldAsync(store, Now, race: 2, level: 1, trainingDummy: false);
        await session.QuestCommandAsync("QuestAdd", "HQ2101010", default);
        var wireId = store.States[0].WireId;
        var select = new PacketWriter().U16(0x83A9)
            .I32(14430).I32(-1210).I32(7248)
            .I32(1100)
            .Varint(wireId)
            .ToArray();
        _ = await session.HandleAsync(select, Now + 200);
        var load = await session.HandleAsync(new PacketWriter().U16(0x6AF4).ToArray(), Now + 250);
        var villager = session.Targets!.Values.First(n => n.NpcId == 2950868);
        var pelleir = session.Targets!.Values.First(n => n.NpcId == 2950854);
        var villagerAppear = load.First(p => GameSessionTestHelpers.Op(p) == 0x3641 && TryNpcKey(p, out var k) && k == villager.Key);
        var pelleirAppear = load.First(p => TryNpcKey(p, out var k) && k == pelleir.Key);
        Assert.Equal(5, ReadAppearCharLevel(villagerAppear));
        Assert.Equal(12, ReadAppearCharLevel(pelleirAppear));
    }
}