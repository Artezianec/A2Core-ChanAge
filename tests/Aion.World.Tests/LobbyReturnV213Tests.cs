using Aion.Protocol.Native;
using Aion.World;
using Xunit;

namespace Aion.World.Tests;

public sealed class LobbyReturnV213Tests
{
    const long Now = 8_000_000;

    [Fact]
    public async Task V213_lobby_return_from_world_sends_logout_disappear_then_lobby_list()
    {
        var previous = WireContext.Current;
        try
        {
            WireContext.Current = WireVersion.V213;
            var store = new FakeCharacterStore { ExtendedCharacterSlots = 1 };
            var session = await GameSessionTestHelpers.EnterWorldAsync(store, Now, level: 12);
            Assert.True(session.InWorld);

            var replies = await session.HandleAsync(PacketWriter.Opcode(0x3625).ToArray(), Now + 1);
            Assert.False(session.InWorld);
            Assert.True(replies.Count >= 2);
            Assert.Equal(0x3647, GameSessionTestHelpers.Op(replies[0]));
            var disappearReader = new PacketReader(replies[0]) { Offset = 2 };
            _ = disappearReader.Varint();
            Assert.Equal(GameSession.LobbyReturnDisappearReason, disappearReader.U8());
            Assert.Equal(0x3626, GameSessionTestHelpers.Op(replies[^1]));
        }
        finally { WireContext.Current = previous; }
    }

    [Fact]
    public async Task V213_lobby_request_with_trailing_bytes_is_accepted()
    {
        var previous = WireContext.Current;
        try
        {
            WireContext.Current = WireVersion.V213;
            var store = new FakeCharacterStore();
            var session = await GameSessionTestHelpers.EnterWorldAsync(store, Now, level: 12);
            var body = PacketWriter.Opcode(0x3625).I32(1).U8(0).ToArray();

            var replies = await session.HandleAsync(body, Now + 2);
            Assert.False(session.InWorld);
            Assert.Contains(replies, p => GameSessionTestHelpers.Op(p) == 0x3626);
        }
        finally { WireContext.Current = previous; }
    }
}