using Aion.Application.Gameplay;
using Aion.Core.Accounts;

namespace Aion.Infrastructure.Postgres;

public sealed partial class PostgresGameplayStore
{
    public async Task<IReadOnlyList<QuestEnvironmentUseRecord>> QuestEnvironmentUsesAsync(
        VerifiedAccount account, Guid character, CancellationToken ct = default)
    {
        await using var c = await source.OpenConnectionAsync(ct);
        await using var t = await c.BeginTransactionAsync(ct);
        if (!await Own(c, t, account.AccountId, character, ct)) return [];
        var rows = new List<QuestEnvironmentUseRecord>();
        await using (var q = Query(c, t,
                "SELECT quest_code,quest_uid,step,goal_index,map_id,env_id,unique_key FROM game.character_quest_environment_uses WHERE character_id=$1",
                character))
        {
            await using var r = await q.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                rows.Add(new(r.GetString(0), r.GetInt64(1), r.GetInt16(2), r.GetInt16(3), r.GetInt32(4), r.GetInt32(5), r.GetInt32(6)));
        }
        await t.CommitAsync(ct);
        return rows;
    }

    public async Task<bool> SaveQuestEnvironmentUseAsync(VerifiedAccount account, Guid character, QuestEnvironmentUseRecord use,
        CancellationToken ct = default)
    {
        await using var c = await source.OpenConnectionAsync(ct);
        await using var t = await c.BeginTransactionAsync(ct);
        if (!await Own(c, t, account.AccountId, character, ct)) return false;
        await Execute(c, t, """
            INSERT INTO game.character_quest_environment_uses
                (character_id,quest_code,quest_uid,step,goal_index,map_id,env_id,unique_key)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8)
            ON CONFLICT DO NOTHING
            """, ct, character, use.QuestCode, use.QuestUid, (short)use.Step, (short)use.GoalIndex, use.MapId, use.EnvId, use.UniqueKey);
        await t.CommitAsync(ct);
        return true;
    }
}