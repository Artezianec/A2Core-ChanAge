using System;
using Aion.Protocol.Native;
using Xunit;

namespace Aion.Protocol.Tests;

public sealed class NativeFramingPerfTests
{
    [Fact]
    public void NativeVarint_span_writer_matches_Encode_across_boundaries()
    {
        Span<byte> buf = stackalloc byte[8];
        foreach (var value in new uint[] { 0, 1, 127, 128, 16383, 16384, 2_097_151, 2_097_152, uint.MaxValue })
        {
            var expected = NativeVarint.Encode(value);
            Assert.Equal(expected.Length, NativeVarint.EncodedLength(value));
            var written = NativeVarint.Write(buf, value);
            Assert.Equal(expected.Length, written);
            Assert.Equal(expected, buf[..written].ToArray());
        }
    }

    [Fact]
    public void FrameBuffer_drains_and_handles_large_bursts_cleanly()
    {
        var fb = new FrameBuffer();
        var body = new byte[70_000];
        body[0] = 0x33;
        body[1] = 0x36;
        var framed = NativeFraming.Frame(body);
        fb.Append(framed);
        var frames = fb.Drain();
        Assert.Single(frames);
        Assert.Equal(body.Length, frames[0].Length);
        Assert.Equal(0, fb.Length);
    }
}
