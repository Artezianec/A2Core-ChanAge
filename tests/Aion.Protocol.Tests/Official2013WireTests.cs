using System;
using System.Text;
using Aion.Core;
using Aion.Protocol.Native;
using Xunit;

namespace Aion.Protocol.Tests;

public sealed class Official2013WireTests : IDisposable
{
    readonly ClientProtocolSettings previous;

    public Official2013WireTests()
    {
        previous = ClientProtocolRuntime.Current;
        ClientProtocolRuntime.Initialize(ClientProtocolSettings.Parse("2.0.13"));
    }

    public void Dispose() => ClientProtocolRuntime.Initialize(previous);

    [Fact]
    public void EventFunc_cutscene_uses_compact_ascii_layout()
    {
        const uint eventId = 22716;
        var body = Official2013Packets.Cutscene("Cutscene_L_A_QM_1001", eventId, waitForClient: true);
        Assert.Equal(0x8d15, body[0] | body[1] << 8);
        Assert.Equal(9, body[3]);
        Assert.Equal(20, body[4]);
        Assert.Equal("Cutscene_L_A_QM_1001", Encoding.ASCII.GetString(body, 5, 20));
        Assert.Equal(eventId, BitConverter.ToUInt32(body, 26));
        Assert.Equal(1, body[^1]);
    }

    [Fact]
    public void Cutscene_complete_reply_and_ack_packets_match_capture()
    {
        var e335 = Official2013Packets.CutsceneCompleteReply("Cutscene_L_A_Seq_1271", 22782);
        Assert.Equal(0xe335, e335[0] | e335[1] << 8);
        Assert.Equal("Cutscene_L_A_Seq_1271".Length, e335[4]);
        Assert.Equal(22782u, BitConverter.ToUInt32(e335, 5 + "Cutscene_L_A_Seq_1271".Length));

        var e002 = Official2013Packets.CutsceneEventProgressed(22782, 13701);
        Assert.Equal(0xe002, e002[0] | e002[1] << 8);
        Assert.Equal(22782u, BitConverter.ToUInt32(e002, 2));
        Assert.Equal(13701, BitConverter.ToInt32(e002, 10));

        var e004 = Official2013Packets.CutsceneEventComplete(22782);
        Assert.Equal(0xe004, e004[0] | e004[1] << 8);
        Assert.Equal(22782u, BitConverter.ToUInt32(e004, 2));
    }

    [Fact]
    public void GamePackets_routes_to_2013_wire_when_profile_active()
    {
        var cutscene = GamePackets.Cutscene("Cutscene_L_A_Seq_1278", groupReqKey: 22956);
        Assert.Equal(9, cutscene[3]);
        Assert.Equal(22956u, BitConverter.ToUInt32(cutscene, 5 + "Cutscene_L_A_Seq_1278".Length + 1));

        var talk = GamePackets.Caption("Talk_L_Starter_InstanceLayer_1_32", talkVariant: true);
        Assert.Equal(0x2b, talk[3]);
    }
}