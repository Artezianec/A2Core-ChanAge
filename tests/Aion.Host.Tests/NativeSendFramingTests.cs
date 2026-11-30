using Aion.Host.Native;
using Aion.Protocol.Native;
using Xunit;

namespace Aion.Host.Tests;

public sealed class NativeSendFramingTests
{
    static byte[] Body(int length, byte fill)
    {
        var body = new byte[length];
        Array.Fill(body, fill);
        body[0] = 0x1B;
        body[1] = 0x37;
        return body;
    }

    static async Task<List<byte[]>> SendAndSplit(IEnumerable<byte[]> bodies, Func<byte[], byte[]>? translate)
    {
        using var stream = new MemoryStream();
        await NativeListener.SendFramesAsync(stream, bodies, translate, CancellationToken.None);
        var written = stream.ToArray();
        var frames = NativeFraming.Split(written, out var consumed);
        Assert.Equal(written.Length, consumed);
        return frames;
    }

    static byte[] Grow(byte[] body, int extra)
    {
        var grown = new byte[body.Length + extra];
        body.CopyTo(grown, 0);
        return grown;
    }

    static byte[] Shrink(byte[] body, int drop) => body[..^drop];

    [Fact]
    public async Task Single_packet_translation_that_grows_across_the_varint_boundary_decodes_exactly()
    {
        var body = Body(120, 0xAA);   // framed as 124: one varint byte
        byte[] Translate(byte[] b) => Grow(b, 8);   // 128 bytes -> framed 132: two varint bytes

        var frames = await SendAndSplit([body], Translate);

        var frame = Assert.Single(frames);
        Assert.Equal(Translate(body), frame);
    }

    [Fact]
    public async Task Single_packet_translation_that_shrinks_across_the_varint_boundary_decodes_exactly()
    {
        var body = Body(140, 0xBB);   // framed as 144: two varint bytes
        byte[] Translate(byte[] b) => Shrink(b, 20);   // 120 bytes -> framed 124: one varint byte

        var frames = await SendAndSplit([body], Translate);

        var frame = Assert.Single(frames);
        Assert.Equal(Translate(body), frame);
    }

    [Fact]
    public async Task Multi_packet_batch_with_mixed_length_translations_decodes_exactly()
    {
        var bodies = new List<byte[]> { Body(10, 0x01), Body(120, 0x02), Body(200, 0x03), Body(60, 0x04) };
        byte[] Translate(byte[] b) => b.Length switch
        {
            120 => Grow(b, 12),      // 120 -> 132, crosses the 1-byte varint boundary
            200 => Shrink(b, 90),    // 200 -> 110, crosses back under it
            _ => Grow(b, 3),
        };

        var frames = await SendAndSplit(bodies, Translate);

        Assert.Equal(bodies.Count, frames.Count);
        for (var i = 0; i < bodies.Count; i++)
            Assert.Equal(Translate(bodies[i]), frames[i]);
    }

    [Fact]
    public async Task Multi_packet_batch_without_translation_round_trips()
    {
        var bodies = new List<byte[]> { Body(5, 0x11), Body(300, 0x22) };

        var frames = await SendAndSplit(bodies, null);

        Assert.Equal(bodies, frames);
    }

    [Fact]
    public async Task Translation_to_an_empty_body_is_rejected()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => SendAndSplit([Body(10, 0x01)], _ => []));
    }
}
