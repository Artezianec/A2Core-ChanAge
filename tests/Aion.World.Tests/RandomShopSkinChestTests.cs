using Aion.Protocol.Native;
using Aion.World;
using Xunit;
using static Aion.World.Tests.GameSessionTestHelpers;

namespace Aion.World.Tests;

public sealed class RandomShopSkinChestTests
{
    const long Now = 1_761_000_000_000;
    const int SkinChest10 = 533700136;

    [Fact]
    public async Task Opening_special_reward_skin_chest_grants_ten_vouchers()
    {
        var store = new FakeCharacterStore();
        var session = await EnterWorldAsync(store, Now, level: 55);
        var stack = FakeCharacterStore.BagItem(SkinChest10, 1, 8801);
        store.Items.Add(stack);
        await session.InventoryChangesAsync(default);

        var opened = await session.HandleAsync(
            new PacketWriter().U16(RidePackets.OpenBoxRq).I64(stack.WireId).U8(0).I32(1).ToArray(), Now + 1);
        Assert.Equal(RidePackets.OpenBoxRs, Op(opened[0]));
        Assert.Equal(RidePackets.OpenRewardBoxSuccessWire, BitConverter.ToUInt16(opened[0], 2));
        var rewards = ReadOpenBoxRewards(opened[0]);
        Assert.Equal(10, rewards.Sum(r => r.Count));
        Assert.Contains(opened, p => Op(p) == GameSession.SkinUpdateNt || Op(p) == GameSession.SkinInfoNt);
        Assert.DoesNotContain(store.Items, i => i.TemplateId == SkinChest10 && i.Quantity > 0);
    }

    static List<(int ItemId, long Count)> ReadOpenBoxRewards(byte[] packet)
    {
        var r = new PacketReader(packet) { Offset = 2 };
        r.U16();
        r.I64();
        r.I32();
        r.U8();
        r.I32();
        var count = (int)r.Varint();
        var list = new List<(int, long)>();
        for (var i = 0; i < count; i++)
        {
            var item = r.I32();
            r.U8();
            list.Add((item, r.I32()));
        }
        return list;
    }
}