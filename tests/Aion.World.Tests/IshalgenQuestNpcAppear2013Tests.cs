using Aion.Core;
using Aion.Protocol.Native;
using Xunit;

namespace Aion.World.Tests;

/// <summary>2.0.13 Ishalgen quest talk targets must use V13 0x3641 wire and stay on their world template ids.</summary>
[Collection(nameof(ClientProtocolIsolationCollection))]
public sealed class IshalgenQuestNpcAppear2013Tests : IDisposable
{
    readonly ClientProtocolSettings previous;
    readonly WireVersion previousWire;

    const long Now = 1_760_010_000_000;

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

    static void AssertV13NpcAppear(byte[] packet, int expectedTemplateId)
    {
        Assert.Equal(0x3641, GameSessionTestHelpers.Op(packet));
        var reader = new PacketReader(packet) { Offset = 2 };
        _ = reader.Varint();
        var off = reader.Offset;
        Assert.Equal(0x04, packet[off]);
        var templateId = BitConverter.ToUInt32(packet, off + 3);
        Assert.Equal((uint)expectedTemplateId, templateId);
    }

    [Fact]
    public void Field_quest_npc_template_is_not_capture_aliased()
    {
        Assert.False(OfficialStarterHubNpcs.ShouldResolveAppearTemplate(2950854));
        Assert.True(OfficialStarterHubNpcs.ShouldResolveAppearTemplate(2930020));
    }

    [Fact]
    public async Task V13_load_complete_burst_rebuilds_Pelleir_with_v13_wire()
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
        AssertV13NpcAppear(appears.First(p => TryNpcKey(p, out var k) && k == pelleir.Key), 2950854);
    }
}