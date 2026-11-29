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
    public void NpcAppear_uses_desc_block_prefix_not_legacy_mask()
    {
        var npc = new NpcAppearance(21097, 2959277, new Vector3d(100, 200, 300), 90, 266, 266, 1, 3, false, false);
        var wire = GamePackets.NpcAppear(npc);
        Assert.Equal(0x3641, wire[0] | wire[1] << 8);
        var reader = new PacketReader(wire) { Offset = 2 };
        _ = reader.Varint();
        var off = reader.Offset;
        Assert.Equal(0x04, wire[off]);
        var blkLen = BitConverter.ToUInt16(wire, off + 1);
        Assert.True(blkLen > 40);
        var templateId = BitConverter.ToUInt32(wire, off + 3);
        Assert.Equal((uint)2959277, templateId);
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