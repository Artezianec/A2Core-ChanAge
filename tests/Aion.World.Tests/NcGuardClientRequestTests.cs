using Aion.Core;
using Aion.Protocol.Native;
using Aion.World;
using Xunit;

namespace Aion.World.Tests;

[Collection(nameof(ClientProtocolIsolationCollection))]
public sealed class NcGuardClientRequestTests : IDisposable
{
    readonly ClientProtocolSettings previous = ClientProtocolRuntime.Current;
    readonly WireVersion previousWire = WireContext.Current;

    static byte[] RequestSample => new PacketWriter().U16(0xe259).U8(0).ToArray();

    [Fact]
    public async Task E259_is_silent_in_session_on_v209_and_v213_wire()
    {
        ClientProtocolRuntime.Initialize(ClientProtocolSettings.Parse("2.0.9"));
        WireContext.Current = WireVersion.V209;
        var session = await GameSessionTestHelpers.EnterWorldAsync(new FakeCharacterStore(), 1);
        Assert.True(GameSession.IsSilentClientOpcode(0xe259));
        Assert.Empty(await session.HandleAsync(RequestSample, 2));

        WireContext.Current = WireVersion.V213;
        Assert.True(GameSession.IsSilentClientOpcode(0xe259));
        Assert.Empty(await session.HandleAsync(RequestSample, 3));
    }

    [Fact]
    public async Task E259_on_v213_wire_stays_silent_when_host_protocol_is_209()
    {
        ClientProtocolRuntime.Initialize(ClientProtocolSettings.Parse("2.0.9"));
        WireContext.Current = WireVersion.V209;
        var session = await GameSessionTestHelpers.EnterWorldAsync(new FakeCharacterStore(), 10);
        WireContext.Current = WireVersion.V213;
        Assert.True(GameSession.IsSilentClientOpcode(0xe259));
        Assert.Empty(await session.HandleAsync(RequestSample, 11));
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

    public void Dispose()
    {
        ClientProtocolRuntime.Initialize(previous);
        WireContext.Current = previousWire;
    }
}