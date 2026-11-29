using System;
using Aion.Core;
using Aion.Protocol.Native;
using Xunit;

namespace Aion.Protocol.Tests;

public sealed class ProtocolWireProfileTests : IDisposable
{
    readonly ClientProtocolSettings previousProtocol;
    readonly WireVersion previousWire;

    public ProtocolWireProfileTests()
    {
        previousProtocol = ClientProtocolRuntime.Current;
        previousWire = WireContext.Current;
    }

    public void Dispose()
    {
        ClientProtocolRuntime.Initialize(previousProtocol);
        WireContext.Current = previousWire;
    }

    [Fact]
    public void Pinned_2_0_9_never_uses_2013_game_wire_even_when_handshake_context_is_v213()
    {
        ClientProtocolRuntime.Initialize(ClientProtocolSettings.Parse("2.0.9"));
        WireContext.Current = WireVersion.V213;
        Assert.False(ProtocolWireProfile.Uses2013GameWire);

        var npc = new NpcAppearance(1, 2950854, Vector3d.Zero, 0, 100, 100, 1, 3, false, false);
        var wire = GamePackets.NpcAppear(npc);
        var reader = new PacketReader(wire) { Offset = 2 };
        _ = reader.Varint();
        Assert.Equal(0x2004, BitConverter.ToUInt16(wire, reader.Offset));
    }

    [Fact]
    public void Pinned_2_0_13_always_uses_2013_game_wire()
    {
        ClientProtocolRuntime.Initialize(ClientProtocolSettings.Parse("2.0.13"));
        WireContext.Current = WireVersion.V209;
        Assert.True(ProtocolWireProfile.Uses2013GameWire);
    }

    [Fact]
    public void Auto_follows_connection_handshake_for_2013_wire()
    {
        ClientProtocolRuntime.Initialize(ClientProtocolSettings.Parse("auto"));
        WireContext.Current = WireVersion.V213;
        Assert.True(ProtocolWireProfile.Uses2013GameWire);
        WireContext.Current = WireVersion.V209;
        Assert.False(ProtocolWireProfile.Uses2013GameWire);
    }
}