using System;
using Aion.Core;
using Aion.Protocol.Native;
using Xunit;

namespace Aion.Protocol.Tests;

[Collection(nameof(ProtocolWireIsolationCollection))]
public sealed class Official2013NpcAppearWireTests : IDisposable
{
    readonly ClientProtocolSettings previous;
    readonly WireVersion previousWire;

    public Official2013NpcAppearWireTests()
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

    [Fact]
    public void NpcAppear_uses_legacy_mask_not_desc_block()
    {
        var npc = new NpcAppearance(21097, 2959277, new Vector3d(100, 200, 300), 90, 266, 266, 1, 3, false, false);
        var wire = GamePackets.NpcAppear(npc);
        Assert.Equal(0x3641, wire[0] | wire[1] << 8);
        var reader = new PacketReader(wire) { Offset = 2 };
        _ = reader.Varint();
        Assert.Equal(0x2004, reader.U16());
        Assert.Equal(0, reader.U8());
        Assert.Equal((uint)2959277, reader.U32());
    }

    /// <summary>Official Ishalgen Pelleir capture (2.0.13): after key, bytes are mask 0x2004 + 00, not desc kind 0x04.</summary>
    [Fact]
    public void Official_capture_Pelleir_uses_mask_not_desc_block()
    {
        var afterKey = Convert.FromHexString("9ec602042000c6062d00");
        var reader = new PacketReader(afterKey);
        _ = reader.Varint();
        Assert.Equal(0x2004, reader.U16());
        Assert.Equal(0, reader.U8());
        Assert.Equal(2950854u, reader.U32());
    }

    [Fact]
    public void NpcAppear_on_209_keeps_legacy_mask()
    {
        ClientProtocolRuntime.Initialize(ClientProtocolSettings.Parse("2.0.9"));
        WireContext.Current = WireVersion.V209;
        var npc = new NpcAppearance(21097, 2959277, Vector3d.Zero, 0, 266, 266, 1, 3, false, false);
        var wire = GamePackets.NpcAppear(npc);
        var reader = new PacketReader(wire) { Offset = 2 };
        _ = reader.Varint();
        Assert.Equal(0x2004, BitConverter.ToUInt16(wire, reader.Offset));
    }
}