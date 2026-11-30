using Aion.Application.Gameplay;

namespace Aion.World;

public sealed partial class GameSession
{
    readonly HashSet<int> usedObjects = [];

    /// <summary>Persisted and in-session use receipts for this character (not instance-egg copy scope).</summary>
    readonly List<QuestEnvironmentUseRecord> questEnvUseReceipts = [];

    internal IReadOnlyList<QuestEnvironmentUseRecord> QuestEnvUseReceiptsForTests => questEnvUseReceipts;

    bool ObjectConsumed(int index) => usedObjects.Contains(index);

    void MarkObjectConsumed(int index, WorldObject o) => usedObjects.Add(index);

    bool PlacementMatches(int mapId, int index, WorldObject o, QuestEnvironmentUseRecord receipt) =>
        receipt.MapId == mapId && receipt.EnvId == o.Env && receipt.UniqueKey == o.UniqueKey;

    int? ResolvePlacementIndex(int mapId, int envId, int uniqueKey)
    {
        var objects = WorldObjects.ObjectsOn(mapId);
        for (var i = 0; i < objects.Count; i++)
        {
            var o = objects[i];
            if (o.Env == envId && o.UniqueKey == uniqueKey) return i;
        }
        return null;
    }

    async Task LoadQuestEnvUsesAsync(INativeCharacterStore store, Guid character, CancellationToken ct)
    {
        questEnvUseReceipts.Clear();
        questEnvUseReceipts.AddRange(await store.QuestEnvironmentUsesAsync(character, ct));
    }

    /// <summary>After <see cref="usedObjects"/> is cleared on field entry, hide placements that still have receipts.</summary>
    void SeedUsedObjectsFromReceipts(int mapId)
    {
        if (instanceKey != 0 && IsInstanceMap(mapId)) return;
        foreach (var receipt in questEnvUseReceipts.Where(r => r.MapId == mapId))
        {
            if (ResolvePlacementIndex(mapId, receipt.EnvId, receipt.UniqueKey) is not { } index) continue;
            if (PlacementNewlyNeeded(index)) continue;
            usedObjects.Add(index);
        }
    }

    bool PlacementNewlyNeeded(int index)
    {
        if (questLog is null) return false;
        var objects = WorldObjects.ObjectsOn(worldMap);
        if (index >= objects.Count) return false;
        var o = objects[index];
        var env = o.Env;
        var needsEnv = questLog.OpenUseEnvObjIds().Contains(env) || QuestCollectItemRescueEnv(o);
        if (!needsEnv) return false;
        foreach (var record in questLog.All.Where(q => q.Status == QuestLog.Incomplete))
        {
            if (questLog.CurrentStep(record) is not { } step) continue;
            for (var gi = 0; gi < Math.Min(6, step.Objectives.Length); gi++)
            {
                var objective = step.Objectives[gi];
                if (objective.Type == "UseEnvObj" && objective.Envs?.Contains(env) == true
                    && QuestLog.UseEnvObjOpen(record.Goals[gi], objective)
                    && !HasReceiptFor(record.Code, record.Step, gi, o.UniqueKey, env))
                    return true;
            }
        }
        return QuestCollectItemRescueEnv(o)
            && !questEnvUseReceipts.Any(r => PlacementMatches(worldMap, index, o, r) && ReceiptBlocksRescue(r, o));
    }

    bool ReceiptBlocksRescue(QuestEnvironmentUseRecord receipt, WorldObject o) =>
        receipt.EnvId == o.Env && receipt.UniqueKey == o.UniqueKey && receipt.MapId == worldMap;

    bool HasReceiptFor(string questCode, int step, int goalIndex, int uniqueKey, int envId) =>
        questEnvUseReceipts.Any(r => r.QuestCode == questCode && r.Step == step && r.GoalIndex == goalIndex
            && r.UniqueKey == uniqueKey && r.EnvId == envId && r.MapId == worldMap);

    void RestoreReshowableConsumptions()
    {
        foreach (var index in usedObjects.ToList())
        {
            if (!PlacementNewlyNeeded(index)) continue;
            usedObjects.Remove(index);
        }
    }

    bool QuestEnvObjectShouldDespawn(WorldObject o, bool questCredited) =>
        questCredited && (o.Despawn || o.Carry?.Despawn == true);

    async Task PersistQuestEnvUseAsync(QuestEnvironmentUseRecord receipt, CancellationToken ct)
    {
        questEnvUseReceipts.Add(receipt);
        if (Store is { } store && CharacterId is { } character)
            await store.SaveQuestEnvironmentUseAsync(character, receipt, ct);
    }

    async Task RecordEnvUsesAfterCreditAsync(int index, WorldObject o, IReadOnlyList<(string Code, int Step, int[] Goals)> before,
        IReadOnlyList<QuestRecord> saved, CancellationToken ct)
    {
        var objects = WorldObjects.ObjectsOn(worldMap);
        if (index >= objects.Count) return;
        foreach (var record in saved.Where(r => r.Status == QuestLog.Incomplete))
        {
            var prev = before.FirstOrDefault(b => b.Code == record.Code);
            if (prev == default || questLog?.Book.Find(record.Code) is not { } quest) continue;
            if (questLog.CurrentStep(record) is not { } step) continue;
            for (var gi = 0; gi < Math.Min(6, step.Objectives.Length); gi++)
            {
                var objective = step.Objectives[gi];
                if (objective.Type != "UseEnvObj" || objective.Envs?.Contains(o.Env) != true) continue;
                if (record.Goals[gi] <= prev.Goals[gi]) continue;
                var receipt = new QuestEnvironmentUseRecord(record.Code, record.Uid, record.Step, gi, worldMap, o.Env, o.UniqueKey);
                await PersistQuestEnvUseAsync(receipt, ct);
            }
        }
    }

    async Task PersistTreasureConsumptionAsync(int index, WorldObject o, CancellationToken ct)
    {
        var receipt = new QuestEnvironmentUseRecord("", 0, 0, 0, worldMap, o.Env, o.UniqueKey);
        if (questEnvUseReceipts.Any(r => PlacementMatches(worldMap, index, o, r))) return;
        await PersistQuestEnvUseAsync(receipt, ct);
    }

}