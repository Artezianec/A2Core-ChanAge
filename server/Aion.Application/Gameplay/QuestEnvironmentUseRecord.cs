namespace Aion.Application.Gameplay;

/// <summary>One successful env-object use credited to a quest goal or a one-shot field chest (empty <see cref="QuestCode"/>).</summary>
public sealed record QuestEnvironmentUseRecord(
    string QuestCode,
    long QuestUid,
    int Step,
    int GoalIndex,
    int MapId,
    int EnvId,
    int UniqueKey);