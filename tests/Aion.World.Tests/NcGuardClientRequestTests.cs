using Aion.Core;
using Aion.Protocol.Native;
using Aion.World;
using Xunit;

namespace Aion.World.Tests;

[Collection(nameof(ClientProtocolIsolationCollection))]
public sealed class NcGuardClientRequestTests : IDisposable
{
    readonly ClientProtocolSettings previous = ClientProtocolRuntime.Current;

    static byte[] RequestSample => new PacketWriter().U16(0xe259).U8(0).ToArray();

    [Fact]
    public async Task E259_is_silent_on_209_and_returns_minimal_ack_on_2013()
    {
        var store = new FakeCharacterStore();
        ClientProtocolRuntime.Initialize(ClientProtocolSettings.Parse("2.0.9"));
        var session = await GameSessionTestHelpers.EnterWorldAsync(store, 1);
        Assert.True(GameSession.IsSilentClientOpcode(0xe259));
        Assert.Empty(await session.HandleAsync(RequestSample, 2));

        ClientProtocolRuntime.Initialize(ClientProtocolSettings.Parse("2.0.13"));
        Assert.False(GameSession.IsSilentClientOpcode(0xe259));
        var replies = await session.HandleAsync(RequestSample, 3);
        Assert.Single(replies);
        Assert.Equal(GamePackets.NcGuardDataAck(), replies[0]);
    }

    [Fact]
    public void NcGuardDataAck_is_empty_vector_ack()
    {
        var ack = GamePackets.NcGuardDataAck();
        Assert.Equal(0xe25a, BitConverter.ToUInt16(ack, 0));
        Assert.Equal(0, BitConverter.ToUInt16(ack, 2));
        Assert.Equal(5, ack.Length);
        Assert.Equal((byte)0, ack[4]);
    }

    public void Dispose() => ClientProtocolRuntime.Initialize(previous);
}