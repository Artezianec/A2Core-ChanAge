using System.Text;
using Aion.Core;
using Aion.Protocol.Native;
using Aion.World;
using Xunit;

namespace Aion.World.Tests;

public sealed class Official2013StarterFlowTests : IDisposable
{
    readonly ClientProtocolSettings previous;

    public Official2013StarterFlowTests()
    {
        previous = ClientProtocolRuntime.Current;
        ClientProtocolRuntime.Initialize(ClientProtocolSettings.Parse("2.0.13"));
    }

    public void Dispose() => ClientProtocolRuntime.Initialize(previous);

    [Fact]
    public void Starter_sequence_table_lists_qm_1001_and_seq_1271()
    {
        var table = OfficialStarterSequences.Embedded;
        Assert.NotNull(table.Scene("Cutscene_L_A_QM_1001"));
        Assert.False(table.Scene("Cutscene_L_A_QM_1001")!.WaitClient);
        Assert.Contains("Talk_L_Starter_InstanceLayer_1_31", table.TalkVariantNames);
    }

    [Fact]
    public void Guard_silvar_capture_template_matches_quest_giver()
    {
        Assert.True(OfficialStarterHubNpcs.MatchesQuestNpc(2930020, 2931044));
        Assert.True(OfficialStarterHubNpcs.IsHubMerchant(2930643));
    }

    [Fact]
    public void Cutscene_complete_parser_reads_u32_event_id()
    {
        var name = "Cutscene_L_A_Seq_1271";
        var ascii = Encoding.ASCII.GetBytes(name);
        var plain = new byte[2 + 1 + ascii.Length + 4];
        plain[0] = 0x34;
        plain[1] = 0xe3;
        plain[2] = (byte)ascii.Length;
        ascii.CopyTo(plain, 3);
        BitConverter.TryWriteBytes(plain.AsSpan(3 + ascii.Length), 22782u);

        var parsed = GameSession.CutsceneComplete(plain);
        Assert.NotNull(parsed);
        Assert.Equal(name, parsed!.Value.Name);
        Assert.Equal(22782L, parsed.Value.Key);
    }
}