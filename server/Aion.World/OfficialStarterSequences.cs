using System.Text.Json;
using System.Text.Json.Serialization;
using Aion.Core;
using Aion.Protocol.Native;

namespace Aion.World;

/// <summary>Data-driven Elyos starter cutscene / talk / tutorial sequence from the official 2.0.13 capture.</summary>
public sealed class OfficialStarterSequences
{
    static readonly Lazy<OfficialStarterSequences> embedded = new(LoadEmbedded);

    [JsonPropertyName("talk_variant_names")]
    public string[] TalkVariantNames { get; init; } = [];

    [JsonPropertyName("capture_npc_template_aliases")]
    public Dictionary<int, int> CaptureNpcTemplateAliases { get; init; } = [];

    [JsonPropertyName("hub_merchant_templates")]
    public int[] HubMerchantTemplates { get; init; } = [];

    [JsonPropertyName("scenes")]
    public SceneEntry[] Scenes { get; init; } = [];

    public sealed class SceneEntry
    {
        public string Name { get; init; } = "";
        public string Trigger { get; init; } = "";
        [JsonPropertyName("wait_client")]
        public bool WaitClient { get; init; } = true;
        [JsonPropertyName("follow_up")]
        public FollowUp[] FollowUp { get; init; } = [];
    }

    public sealed class FollowUp
    {
        public string Kind { get; init; } = "";
        public string Name { get; init; } = "";
        public bool Variant { get; init; }
    }

    public static OfficialStarterSequences Embedded => embedded.Value;

    public SceneEntry? Scene(string cutsceneName) =>
        Scenes.FirstOrDefault(s => s.Name.Equals(cutsceneName, StringComparison.Ordinal));

    /// <summary>After a cutscene completes on 2.0.13, optional scripted talk/tutorial lines from the capture table.</summary>
    public IReadOnlyList<byte[]> FollowUpPackets(string cutsceneName)
    {
        if (!ClientProtocolRuntime.Current.UsesOfficial2013Wire) return [];
        if (Scene(cutsceneName) is not { FollowUp.Length: > 0 } scene) return [];
        var outPkts = new List<byte[]>(scene.FollowUp.Length);
        foreach (var step in scene.FollowUp)
        {
            outPkts.Add(step.Kind switch
            {
                "talk" => GamePackets.Caption(step.Name, step.Variant || TalkVariantNames.Contains(step.Name)),
                "tutorial" => GamePackets.Guide(step.Name),
                _ => throw new InvalidOperationException($"unknown follow-up kind {step.Kind}"),
            });
        }
        return outPkts;
    }

    static OfficialStarterSequences LoadEmbedded()
    {
        using var stream = typeof(OfficialStarterSequences).Assembly.GetManifestResourceStream("official-starter-sequences-2.0.13.json")
            ?? throw new InvalidOperationException("official-starter-sequences-2.0.13.json is not embedded");
        return JsonSerializer.Deserialize<OfficialStarterSequences>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("official-starter-sequences-2.0.13.json");
    }
}