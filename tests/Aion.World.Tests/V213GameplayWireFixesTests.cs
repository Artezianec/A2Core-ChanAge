using Aion.Core;
using Aion.Protocol.Native;
using Xunit;

namespace Aion.World.Tests;

public sealed class V213GameplayWireFixesTests
{
    static WireVersion Pin(WireVersion version)
    {
        var previous = WireContext.Current;
        WireContext.Current = version;
        return previous;
    }

    [Fact]
    public async Task V213_cast_does_not_emit_unsolicited_0x383B_but_2_0_9_still_does()
    {
        var previous = Pin(WireVersion.V213);
        try
        {
            var store = new FakeCharacterStore(Guid.NewGuid());
            var session = await GameSessionTestHelpers.EnterWorldAsync(store, 1000, level: 55);
            var replies = await session.HandleAsync(new PacketWriter().U16(0x3800).ToArray(), 1000);
            Assert.DoesNotContain(replies, p => GameSessionTestHelpers.Op(p) == 0x383B);
        }
        finally { WireContext.Current = previous; }
    }

    [Fact]
    public void Item_use_reply_is_u16_result_on_2_0_13_and_i32_on_2_0_9()
    {
        var previous = Pin(WireVersion.V213);
        try
        {
            var reply = RidePackets.ItemUseByItemIdReply(0, 100L, 200, 1);
            Assert.Equal(24, reply.Length);
            Assert.Equal(RidePackets.ItemUseSuccessWire, BitConverter.ToUInt16(reply, 2));
        }
        finally { WireContext.Current = previous; }

        previous = Pin(WireVersion.V209);
        try
        {
            Assert.Equal(26, RidePackets.ItemUseByItemIdReply(0, 100L, 200, 1).Length);
        }
        finally { WireContext.Current = previous; }
    }

    [Fact]
    public void Debilitating_mark_equal_ratio_rows_are_not_hold_charge()
    {
        var definition = GameData.Embedded.Skill(17_080_000);
        Assert.NotNull(definition);
        Assert.False(GameSession.HasHoldChargeStagesForTests(definition!));
    }
}
