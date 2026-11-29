namespace Aion.World;

/// <summary>
/// Official 2.0.13 capture NPC template ids mapped onto embedded quest/world data (see
/// <c>tools/data/official-starter-sequences-2.0.13.json</c>).
/// </summary>
public static class OfficialStarterHubNpcs
{
    static readonly IReadOnlyDictionary<int, int> Aliases = new Dictionary<int, int>
    {
        [2930020] = 2931044,
    };

    static readonly HashSet<string> TalkVariants = new(StringComparer.Ordinal)
    {
        "Talk_L_Starter_InstanceLayer_1_31",
        "Talk_L_Starter_InstanceLayer_1_32",
    };

    static readonly HashSet<int> Merchants = new() { 2930643 };

    public static int ResolveTemplate(int templateId) => Aliases.GetValueOrDefault(templateId, templateId);

    /// <summary>Only Elyos capture template ids (aliases, hub merchants) need rewriting on 2.0.13 — not field quest NPCs.</summary>
    public static bool ShouldResolveAppearTemplate(int templateId) =>
        Aliases.ContainsKey(templateId) || Merchants.Contains(templateId);

    public static bool MatchesQuestNpc(int worldNpcId, int questNpcId) =>
        worldNpcId == questNpcId || ResolveTemplate(worldNpcId) == questNpcId;

    public static bool IsTalkVariant(string talkName) => TalkVariants.Contains(talkName);

    public static bool IsHubMerchant(int templateId) => Merchants.Contains(templateId) || Merchants.Contains(ResolveTemplate(templateId));
}