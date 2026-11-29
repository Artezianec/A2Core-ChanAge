using Aion.Protocol.Native;
using Aion.World;
using Xunit;

namespace Aion.World.Tests;

/// <summary>
/// 2.0.13 handlers whose 2.0.9 opcode is another live message: they must answer with the modern
/// number while 2.0.9 keeps the old one.
/// </summary>
public sealed class ModernOpcodeWireTests
{
    const long Now = 1_760_001_000_000;

    static ushort Op(byte[] packet) => GameSessionTestHelpers.Op(packet);

    static WireVersion Pin(WireVersion version)
    {
        var previous = WireContext.Current;
        WireContext.Current = version;
        return previous;
    }

    [Fact]
    public async Task Airspace_battle_schedule_uses_the_2_0_13_opcode_on_modern()
    {
        var session = await GameSessionTestHelpers.EnterFreshSharedWorldAsync(new FakeCharacterStore(), Now, race: 1, level: 55);
        var previous = Pin(WireVersion.V213);
        try
        {
            var replies = await session.HandleAsync(new byte[] { 0x00, 0x43 }, Now + 1);
            Assert.Contains(replies, p => Op(p) == 0x4301);
            Assert.DoesNotContain(replies, p => Op(p) == 0x372D);
        }
        finally { WireContext.Current = previous; }
    }

    [Fact]
    public async Task Airspace_battle_schedule_keeps_the_2_0_9_opcode_on_v209()
    {
        var session = await GameSessionTestHelpers.EnterFreshSharedWorldAsync(new FakeCharacterStore(), Now, race: 1, level: 55);
        var previous = Pin(WireVersion.V209);
        try
        {
            var replies = await session.HandleAsync(new byte[] { 0x2C, 0x37 }, Now + 1);
            Assert.Contains(replies, p => Op(p) == 0x372D);
        }
        finally { WireContext.Current = previous; }
    }

    [Fact]
    public async Task Abyss_rift_progress_uses_the_2_0_13_opcodes_on_modern()
    {
        var session = await GameSessionTestHelpers.EnterFreshSharedWorldAsync(new FakeCharacterStore(), Now, race: 1, level: 55);
        var previous = Pin(WireVersion.V213);
        try
        {
            var request = new PacketWriter().U16(0x6302).I32(1).ToArray();
            var replies = await session.HandleAsync(request, Now + 1);
            Assert.Contains(replies, p => Op(p) == 0x6303);
            Assert.DoesNotContain(replies, p => Op(p) == 0x385C);
        }
        finally { WireContext.Current = previous; }
    }
}