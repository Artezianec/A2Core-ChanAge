namespace Aion.World;

// Combat casts answer SkillStart / hits first; shard spend and quest or exp flush run on the session
// posted queue so a slow Postgres inventory load cannot delay the 0x3801/0x3802 batch (live V213).
public sealed partial class GameSession
{
    void ScheduleCastFollowUp(CancellationToken ct)
    {
        posted.Enqueue((async _ => await CastFollowUpAsync(ct), static () => { }));
        WakeOutbox();
    }

    async Task<List<byte[]>> CastFollowUpAsync(CancellationToken ct)
    {
        var replies = new List<byte[]>();
        replies.AddRange(await SealStoneConsumedAsync(ct));
        replies.AddRange(await QuestKillsAsync(ct));
        replies.AddRange(await KillExperienceAsync(ct));
        return await WithMapEventClearsFlushedAsync(replies, ct);
    }
}