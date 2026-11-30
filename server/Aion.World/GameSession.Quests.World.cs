using Aion.Application.Gameplay;
using Aion.Core.Characters;
using Aion.Protocol.Native;

namespace Aion.World;

public sealed partial class GameSession
{
    // Kill/object/area quest handlers (UseEnvObj, EnterVolumePC, fog, Kibelisks).
    // ---------- Quest world (objects, areas, fog, Kibelisks) ----------

    // ---------- World-map fog (the clouds on the M map) ----------

    /// <summary>Uncovered fog groups (stored; per connection on development logins).</summary>
    readonly SortedSet<int> fog = [];
    long fogCheckAt;
    public IReadOnlyCollection<int> Fog => fog;
    public const long FogCheckMs = 500;

    /// <summary>Entering a subzone uncovers its fog group: stored, then 0x56ad. Checked at most every FogCheckMs.</summary>
    async Task<List<byte[]>> UncoverFogAsync(Vector3d at, long now, CancellationToken ct)
    {
        if (resources is null || now < fogCheckAt) return [];
        fogCheckAt = now + FogCheckMs;
        var replies = ObjectVisibility(at, now);
        replies.AddRange(await MaybeCreditEnvObjOverlapAsync(at, now, ct));
        replies.AddRange(await TryMonolithProximityResonateAsync(at, now, ct));
        replies.AddRange(await AreaQuestsAsync(at, ct));
        if (Subzones.GroupAt(worldMap, at) is { } group && !fog.Contains(group)) replies.AddRange(await OpenFogAsync([group], ct));
        replies.AddRange(DismountIfSubzoneForbidden());
        return replies;
    }

    // ---------- Quest objects and trigger areas ----------

    /// <summary>Quest objects this client has been sent (index on the map).</summary>
    readonly HashSet<int> shownObjects = [];
    /// <summary>Trigger actors spawned for this player (index in the map's trigger list).</summary>
    readonly HashSet<int> shownTriggers = [];
    /// <summary>A map event's instance (dungeon, layer): long-range objects and every trigger actor are sent at entry (OBSERVED).</summary>
    bool InstanceMap => instanceKey != 0 && MapEventData.Serves(worldMap);
    /// <summary>
    /// Objects a map event's UseEnvObj objective consumed in this layer: gone for this player (OBSERVED 2026-10-19: each phoenix egg of
    /// HQ002 despawned 100 ms after its use, 0x3635 state 4 reason 3, and never came back; before this they could be used without end).
    /// Field maps also hide placements with persisted use receipts (GameSession.QuestEnvObjLifetime.cs).
    /// </summary>
    /// <summary>Map-event EnvObjChangePhase per object index on this map layer.</summary>
    readonly Dictionary<int, byte> envObjPhase = [];
    /// <summary>Map-event SetEnvObjCanInteract; when absent the client default is interactable.</summary>
    readonly Dictionary<int, bool> envObjCanInteract = [];
    /// <summary>A timed interaction in progress: object index, key, when it completes.</summary>
    (int Index, int Key, long DueMs)? pendingUse;

    internal void SetPendingUseForTests(int index, int key, long dueMs) => pendingUse = (index, key, dueMs);

    internal bool EnvObjAvailableForUse(int index, WorldObject o, long now) =>
        !ObjectConsumed(index) && !Gathered(index, now) && !Broken(index, now) && !CarryBoxGone(index, now)
        && PlayerMayUseEnvObj(index, o);

    byte[] EnvObjSpawnPacket(int index, WorldObject o, long now)
    {
        var key = WorldObjects.FirstKey + index;
        envObjPhase.TryGetValue(index, out var phase);
        // Usage=Monolith: client opens MonolithResonate from 0x3baa, not InteractEnvObj (EnvObjData InteractTime 0).
        var canInteract = o.FlightRing || (o.Monolith ? false : PlayerMayUseEnvObj(index, o));
        return GamePackets.EnvObjSpawn(key, o.Env, o.At, o.Yaw, now, o.UniqueKey, (byte)o.Relationship,
            state: 1, canInteract: canInteract ? (byte)1 : (byte)0, reason: 1, phase: phase);
    }

    void PushEnvObjSpawn(int index, WorldObject o, long now)
    {
        if (V213BlockPrematureEnvSpawns) return;
        mapEventOut.Add(EnvObjSpawnPacket(index, o, now));
        foreach (var notice in MonolithEnvObjNotices(index, o)) mapEventOut.Add(notice);
    }

    bool EnvObjInteractAllowed(int index) => !envObjCanInteract.TryGetValue(index, out var ok) || ok;

    /// <summary>Spawns quest objects within WorldObjects.VisibleRange (0x3634) and despawns those left behind (0x3635).</summary>
    List<byte[]> ObjectVisibility(Vector3d at, long now)
    {
        if (V213BlockPrematureEnvSpawns) return [];
        var replies = new List<byte[]>();
        var objects = WorldObjects.ObjectsOn(worldMap);
        // The objects shown (to despawn) and those placed in range (SpatialGrid), in index order.
        var candidates = new SortedSet<int>(shownObjects);
        candidates.UnionWith(SpatialGrid.Objects(worldMap).Near(at.X, at.Y, WorldObjects.VisibleRange));
        var instance = InstanceMap;
        if (instance) candidates.UnionWith(WorldObjects.LongRangeOn(worldMap));
        foreach (var i in candidates)
        {
            if (i >= objects.Count) continue;
            var o = objects[i];
            double dx = o.Position[0] - at.X, dy = o.Position[1] - at.Y;
            var near = (instance && o.LongRange || dx * dx + dy * dy <= WorldObjects.VisibleRange * WorldObjects.VisibleRange) && !MapEventHidden(i, o) && PoolOrRiftShown(i, o, now);
            if (CarryBoxExpired(i, now) && shownObjects.Remove(i))
            {
                replies.Add(GamePackets.EnvObjDespawn(WorldObjects.FirstKey + i));
                continue;
            }
            if (near && !Gathered(i, now) && !Broken(i, now) && !CarryBoxGone(i, now) && !ObjectConsumed(i) && shownObjects.Add(i))
            {
                replies.Add(EnvObjSpawnPacket(i, o, now));
                replies.AddRange(MonolithEnvObjNotices(i, o));
            }
            else if (!near && shownObjects.Remove(i))
                replies.Add(GamePackets.EnvObjDespawn(WorldObjects.FirstKey + i));
        }
        // Trigger actors: all of an instance map's at once (official), elsewhere within TriggerRange.
        var triggers = WorldObjects.TriggersOn(worldMap);
        for (var i = 0; i < triggers.Count; i++)
        {
            var t = triggers[i];
            if (t.Env == 0) continue;
            double dx = t.Position[0] - at.X, dy = t.Position[1] - at.Y;
            var near = instance || dx * dx + dy * dy <= WorldObjects.TriggerRange * WorldObjects.TriggerRange;
            if (near && shownTriggers.Add(i))
                replies.Add(GamePackets.TriggerSpawn(WorldObjects.FirstTriggerKey + i, t.Env, t.At, t.Direction, now, t.Id));
            else if (!near && shownTriggers.Remove(i))
                replies.Add(GamePackets.EnvObjDespawn(WorldObjects.FirstTriggerKey + i));
        }
        return replies;
    }

    /// <summary>EnterVolumePC (trigger volume, optional slack from <see cref="QuestLog.EnterVolumeSlack"/>) and EnterSubZone objectives.</summary>
    async Task<List<byte[]>> AreaQuestsAsync(Vector3d at, CancellationToken ct)
    {
        if (questLog is null || !questLog.OpenAreaObjectives().Any()) return [];
        var triggers = WorldObjects.TriggersOn(worldMap);
        bool Inside(QuestObjective o) => o.Target is { } name && (o.Type == "EnterSubZone"
            ? Subzones.InSubzone(worldMap, name, at)
            : triggers.Any(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)
                && t.Contains(at, QuestLog.EnterVolumeSlack(o))));
        var changed = questLog.Entered(Inside, level);
        return changed.Count == 0 ? [] : await Stored(() => QuestChangesAsync(changed, ct));
    }

    /// <summary>CollectItem objectives follow bag counts; called after inventory reloads and quest moves.</summary>
    async Task<List<byte[]>> SyncQuestCollectItemsAsync(CancellationToken ct)
    {
        if (questLog is null) return [];
        if (Store is null || CharacterId is null)
        {
            Note("SyncQuestCollectItems skipped: character or store not loaded");
            return [];
        }
        var changed = new Dictionary<string, QuestRecord>();
        for (var round = 0; round < 4; round++)
        {
            var itemIds = questLog.All.Where(q => q.Status == QuestLog.Incomplete).SelectMany(q =>
                questLog.CurrentStep(q) is { } step
                    ? step.Objectives.Take(6).Where(o => o.Type == "CollectItem" && o.Item is { }).Select(o => o.Item!.Value)
                    : []).Distinct().ToList();
            if (itemIds.Count == 0) break;
            var moved = new List<QuestRecord>();
            foreach (var itemId in itemIds)
            {
                var held = inventory.Values.Where(i => i.ItemId == itemId && i.Container == InventoryItem.Bag).Sum(i => i.Count);
                foreach (var record in questLog.Holding(itemId, held, level))
                {
                    Note($"SyncQuestCollectItems item={itemId} held={held} quest={record.Code} step={record.Step} goals=[{string.Join(',', record.Goals)}]");
                    moved.Add(record);
                }
            }
            if (moved.Count == 0) break;
            foreach (var record in moved) changed[record.Code] = record;
        }
        return changed.Count == 0 ? [] : await Stored(() => QuestChangesAsync(changed.Values, ct));
    }

    /// <summary>EnvObjData InteractConditionList CombatPower gate; open quest / map-event UseEnvObj steps are never blocked server-side.</summary>
    bool EnvObjCombatPowerRefused(int index, WorldObject o)
    {
        if (o.RequiredCombatPower <= 0 || combatPower >= o.RequiredCombatPower) return false;
        if (questLog?.OpenUseEnvObjIds().Contains(o.Env) == true) return false;
        if (QuestCollectItemRescueEnv(o)) return false;
        if (mapEventRuns.Any(r => r.WantsObject(EventName(o)))) return false;
        return true;
    }

    /// <summary>
    /// Using a quest object (0x3636 with its key): in range, 0x3638 started; after its InteractTime
    /// (EnvObjData; 0 at once) 0x363a completed, 0x8d6d finish state, 0x363b available state, then the 0x3637 reply
    /// (the official order of the player's own interaction, capture 20261013-144836 #10090-10093) and UseEnvObj quest
    /// progress. Without 0x8d6d/0x363b the client kept the interaction (the gather result panel) open.
    /// </summary>
    /// <summary>
    /// 0x363d InteractEnvObjStop_RQ: the client cancels a channel early, or sends stop when the bar ends (standing still).
    /// If the channel time has elapsed, complete the use instead of dropping pendingUse (WaterCrack and similar quest objects).
    /// </summary>
    async Task<List<byte[]>> InteractEnvObjStopAsync(int stopKey, long now, CancellationToken ct)
    {
        if (pendingUse is { } use && use.Key == stopKey)
        {
            if (now >= use.DueMs)
            {
                pendingUse = null;
                return [GamePackets.InteractEnvObjStopReply(stopKey),
                    .. await CompleteUseAsync(use.Index, ct, now)];
            }
            pendingUse = null;
            return
            [
                GamePackets.InteractEnvObjStopReply(stopKey),
                GamePackets.InteractEnvObjFinishState(stopKey),
                GamePackets.InteractEnvObjAvailableState(stopKey),
            ];
        }
        if (pendingGatherLoss?.Key == stopKey) pendingGatherLoss = null;
        return [GamePackets.InteractEnvObjStopReply(stopKey)];
    }

    async Task<List<byte[]>> UseObjectAsync(byte[] plain, long now, CancellationToken ct)
    {
        var objects = WorldObjects.ObjectsOn(worldMap);
        // Entering a trigger actor's volume (the client reports it): started, completed, finish and available states, the
        // reply (OBSERVED for every subspace trigger). The objectives themselves go by the position reports.
        foreach (var key in EnvObjKeys(plain))
            if (key is { } tk && tk - WorldObjects.FirstTriggerKey is var ti && ti >= 0 && ti < WorldObjects.TriggersOn(worldMap).Count)
            {
                var trigger = WorldObjects.TriggersOn(worldMap)[ti];
                var chain = new List<byte[]>
                {
                    GamePackets.InteractEnvObjStarted(tk, playerKey), GamePackets.InteractEnvObjCompleted(tk, playerKey),
                    GamePackets.InteractEnvObjFinishState(tk), GamePackets.InteractEnvObjAvailableState(tk), GamePackets.InteractEnvObjReply(tk),
                };
                chain.AddRange(MapEventTriggerInteract(trigger.Name, now));
                return chain;
            }
        int? index = null;
        foreach (var key in EnvObjKeys(plain))
            if (key is { } k && k - WorldObjects.FirstKey is var i && i >= 0 && i < objects.Count) { index = i; break; }
        // No such object: refuse it, or the client waits for the reply with the player locked.
        if (index is not { } found || Gathered(found, now) || Broken(found, now) || CarryBoxGone(found, now) || ObjectConsumed(found))
            return [GamePackets.InteractEnvObjReply(EnvObjKeys(plain).FirstOrDefault(k => k is not null) ?? 0, 1)];
        var o = objects[found];
        var key2 = WorldObjects.FirstKey + found;
        if (o.FlightRing) return FlyThroughRing(key2, now);
        if (o.IsOverlapUsage)
            return [GamePackets.InteractEnvObjReply(key2, 1), GamePackets.InteractEnvObjAvailableState(key2)];
        // A refusal carries the available state too, so the client's interaction never stays open on it.
        var mayUse = PlayerMayUseEnvObj(found, o);
        var carryRefused = CarryRefused(o);
        if (!mayUse || carryRefused)
        {
            Note($"envobj_refused: key={key2} env={o.Env} name={o.Name} reason=quest_or_carry mayUse={mayUse} carryRefused={carryRefused}");
            return [GamePackets.InteractEnvObjReply(key2, 1), GamePackets.InteractEnvObjAvailableState(key2)];
        }
        if (EnvObjCombatPowerRefused(found, o))
        {
            Note($"envobj_refused: key={key2} env={o.Env} name={o.Name} reason=combat_power");
            return [GamePackets.InteractEnvObjReply(key2, 1), GamePackets.InteractEnvObjAvailableState(key2)];
        }
        if (PoolOrRiftRefusal(found, o, key2, now) is { } poolRefused) return poolRefused;   // hidden cubes and rifts (GameSession.Rifts.cs)
        if (o.Gather is not null && GatherFailReason(o) is { } gatherFail) return GatherRefusedPackets(key2, gatherFail);
        if (position is { } at && !WorldObjects.WithinInteractReach(o, at))
            return [GamePackets.InteractEnvObjReply(key2, 1), GamePackets.InteractEnvObjAvailableState(key2)];
        var interactTime = o.InteractTime > 0 ? o.InteractTime : o.Carry is not null ? CarryPickupMs : 0;
        if (interactTime > 0)
        {
            // A second InteractEnvObj_RQ while the channel runs must not push DueMs (the QA bot spams 0x3636 each tick).
            if (pendingUse is { } active && active.Index == found && now < active.DueMs)
                return [GamePackets.InteractEnvObjStarted(key2, playerKey)];
            pendingUse = (found, key2, now + interactTime);
            return [GamePackets.InteractEnvObjStarted(key2, playerKey)];
        }
        var replies = new List<byte[]> { GamePackets.InteractEnvObjStarted(key2, playerKey) };
        replies.AddRange(await CompleteUseAsync(found, ct, now));
        return replies;
    }

    /// <summary>
    /// Flying through a flight ring (EnvObjData Usage FlightRing; the client reports it as an interaction): the reply alone, the
    /// two abnormals the official sent (18999040 for 3 s, 18999041 for 0.1 s; not in the extracted tables) and the flight points
    /// refilled (OBSERVED capture 20261019-231752 #37632-#37639: 183000 back to 250000 within 2.6 s; ours at once).
    /// </summary>
    List<byte[]> FlyThroughRing(int key, long now) => FlightRingPassPackets(key, now);

    public const int FlightRingAbnormal = 18999040;

    const byte IncreaseEnvObjReward = 41; // EIncreaseReason kGatherSource (interaction loot)

    async Task<(List<byte[]> Packets, string[] Tables, List<(int ItemId, long Count)> Items)> GrantEnvObjLootAsync(WorldObject obj, CancellationToken ct)
    {
        var tables = LootTables.Embedded.ResolveEnvLootTableNames(obj.Env, obj.Name, obj.EnvName);
        if (tables.Length == 0) return ([], tables, []);
        var rolled = LootTables.Embedded.RollEnv(obj, profileRace, rng);
        if (rolled.Count == 0) return ([], tables, rolled);
        if (Store is not { } store || CharacterId is not { } character) return ([], tables, rolled);
        var granted = await Stored(async () => await store.GrantLootAsync(character, rolled, ct) ? [[]] : []);
        if (granted.Count == 0) return ([], tables, rolled);
        PlaytestDebug.Action("env_chest_loot",
            ("envId", obj.Env),
            ("spawner", obj.Name),
            ("envName", obj.EnvName),
            ("tables", string.Join(", ", tables)),
            ("items", string.Join(", ", rolled.Select(r => $"{r.ItemId}x{r.Count}"))));
        var packets = await InventoryChangesAsync(ct, IncreaseEnvObjReward, 0);
        return (packets, tables, rolled);
    }

    async Task<List<byte[]>> CompleteUseAsync(int index, CancellationToken ct, long now = 0)
    {
        var objects = WorldObjects.ObjectsOn(worldMap);
        if (index >= objects.Count) return [];
        var key = WorldObjects.FirstKey + index;
        var o = objects[index];
        if (WorldObjects.HasCarryBoxes(worldMap) && o.Destructible && CarriedGroup is not null && position is { } plantAt
            && !InBombPlantRange(plantAt, o))
        {
            Note($"Bomb plant refused at channel complete: out_of_range env={o.Env} idx={index} map={worldMap}");
            PlaytestDebug.Action("bomb_plant_refused", ("reason", "out_of_range_channel"), ("env", o.Env), ("index", index), ("map", worldMap), ("skill", CarriedSkill));
            return [GamePackets.InteractEnvObjReply(key, 1), GamePackets.InteractEnvObjAvailableState(key)];
        }
        if (objects[index].Pool is not null) return await OpenCubeAsync(index, objects[index], key, now, ct);   // GameSession.Rifts.cs
        if (objects[index].Rift is not null) return await UseRiftAsync(index, objects[index], key, now, ct);
        var replies = new List<byte[]>
        {
            GamePackets.InteractEnvObjCompleted(key, playerKey), GamePackets.InteractEnvObjFinishState(key), GamePackets.InteractEnvObjAvailableState(key),
            GamePackets.InteractEnvObjReply(key),
        };
        if (objects[index].Carry is not null && QaBot)
        {
            Note($"map_event:bomb_channel_complete:env={objects[index].Env} idx={index} map={worldMap}");
            PlaytestDebug.Action("bomb_channel_complete", ("env", objects[index].Env), ("index", index), ("map", worldMap));
        }
        replies.AddRange(await ObjectUsedAsync(index, now, ct));
        return replies;
    }

    /// <summary>What using an object does past the interaction packets.</summary>
    async Task<List<byte[]>> ObjectUsedAsync(int index, long now, CancellationToken ct)
    {
        var objects = WorldObjects.ObjectsOn(worldMap);
        var key = WorldObjects.FirstKey + index;
        var replies = new List<byte[]>();
        replies.AddRange(FestivalUsedObject(index, objects[index], now));
        DailyUsedObject(objects[index].Env, now);   // a daily dungeon's orbs and coins (DungeonPoint UseEnvObj)   // a festival point item (GameSession.FestivalGames.cs)
        if (objects[index].Gather is not null) replies.AddRange(await CompleteGatherAsync(index, objects[index], now, ct));
        var destroyed = CarryUsed(index, objects[index], now, replies);
        var monolithReplies = objects[index].Monolith ? await MonolithResonateAsync(objects[index], ct) : [];
        replies.AddRange(monolithReplies);
        var monolithQuest = monolithReplies.Count > 0;
        var questCreditBefore = questLog?.All.Where(q => q.Status == QuestLog.Incomplete)
            .Select(q => (q.Code, q.Step, (int[])q.Goals.Clone())).ToList();
        replies.AddRange(await CreditUseEnvObjQuestAsync(objects[index].Env, index, objects[index], ct));
        var questCredited = questCreditBefore is not null && questLog is not null && questLog.All.Any(q =>
        {
            var before = questCreditBefore.FirstOrDefault(b => b.Code == q.Code);
            return before.Code is not null && (before.Step != q.Step || !before.Item3.SequenceEqual(q.Goals));
        });
        var lootTables = Array.Empty<string>();
        if (!monolithQuest)
        {
            var (lootPackets, tables, granted) = await GrantEnvObjLootAsync(objects[index], ct);
            lootTables = tables;
            replies.AddRange(lootPackets);
            if (LootTables.TreasureChestConsumes(tables) && granted.Count > 0)
            {
                MarkObjectConsumed(index, objects[index]);
                shownObjects.Remove(index);
                replies.Add(GamePackets.EnvObjDespawn(key, 4, 3));
                await Stored(async () => { await PersistTreasureConsumptionAsync(index, objects[index], ct); return []; });
            }
        }
        if (QuestEnvObjectShouldDespawn(objects[index], questCredited))
        {
            MarkObjectConsumed(index, objects[index]);
            shownObjects.Remove(index);
            replies.Add(GamePackets.EnvObjDespawn(key, 4, 3));
        }
        // A carried-item box comes back after its FinishDuration even when a map event counts it (FierceHornCave BombBox_02).
        var consumed = objects[index].Carry is null && lootTables.Length == 0
            && (CopyOwner ?? this).mapEventRuns.Any(r => r.WantsObject(EventName(objects[index])));
        if (MapEventBombCreditAllowed(objects[index], position))
            replies.AddRange(MapEventUsedObject(EventName(objects[index]), now, position));
        if (consumed || destroyed)
        {
            MarkObjectConsumed(index, objects[index]);
            shownObjects.Remove(index);
            replies.Add(GamePackets.EnvObjDespawn(key, 4, 3));
        }
        replies.AddRange(ApplyEnvObjSelfAction(objects[index], now));
        // The expedition's reward cube (Usage OdEnergyCube): the final boss's reward, once per player per run.
        if (objects[index].Cube) replies.AddRange(await CubeRewardAsync(null, now, ct));
        replies.AddRange(Achieve("UseEnvObjSpawnerName", 1, e => e.Has(objects[index].Name), now));
        replies.AddRange(Achieve("UseEnvObj", 1, e => e.Envs?.Contains(objects[index].Env) == true, now));
        return replies;
    }

    async Task<List<byte[]>> OpenFogAsync(IReadOnlyList<int> groups, CancellationToken ct)
    {
        var added = groups.Where(g => !fog.Contains(g)).Distinct().Order().ToList();
        if (Store is { } store && CharacterId is { } character && added.Count > 0)
        {
            var stored = await Stored(async () =>
            {
                var opened = await store.OpenMapFogAsync(character, added, ct);
                return opened.Select(g => BitConverter.GetBytes(g)).ToList();
            });
            added = stored.Select(b => BitConverter.ToInt32(b)).ToList();
        }
        fog.UnionWith(added);
        return [.. added.Select(GamePackets.AddSubzoneGroup), .. added.Count > 0 ? Achieve("EnterSubzone", added.Count) : []];
    }

    /// <summary>GM RevealMap: every fog group uncovered (stored), sent as the full list.</summary>
    public async Task<List<byte[]>> RevealMapAsync(CancellationToken ct)
    {
        if (resources is null) throw new InvalidOperationException("Not in the world.");
        await OpenFogAsync(Subzones.AllGroups, ct);
        return [GamePackets.OpenSubzoneGroups(fog.ToList())];
    }

    // ---------- Kibelisks (teleport artifacts) ----------

    /// <summary>TeleportArtifact ids the character has bound to (stored; per connection on development logins).</summary>
    readonly List<int> engraved = [];
    public IReadOnlyList<int> Engraved => engraved;

    /// <summary>Kibelisks currently shown to the client on V213 (streamed by distance, see <see cref="SyncKibelisks"/>).</summary>
    readonly HashSet<int> shownKibelisks = [];

    /// <summary>World entry: the engraved list (0x9232) and the map's Kibelisks (0x3634; none on V213, streamed after the load).</summary>
    List<byte[]> KibeliskSpawns(int mapId, long now)
    {
        var replies = new List<byte[]> { GamePackets.EngravedTeleportArtifacts(engraved) };
        if (WireContext.Current == WireVersion.V213) return replies;
        replies.AddRange(KibeliskEnvObjectSpawns(mapId, now));
        return replies;
    }

    /// <summary>A load (teleport, layer move, world entry) starts a new map: nothing is shown until its Kibelisks are sent again.</summary>
    void ResetKibeliskStreaming() => shownKibelisks.Clear();

    internal IReadOnlyCollection<int> ShownKibeliskIndexesForTests => shownKibelisks;

    /// <summary>
    /// 2.0.13 only: Kibelisks are streamed by distance like the other env objects (0x3634 within the view range,
    /// 0x3635 beyond the forget range). Held back while <see cref="V213BlockPrematureEnvSpawns"/> (before 0x6AF4 LoadComplete_RQ).
    /// </summary>
    List<byte[]> SyncKibelisks(Vector3d at, long now)
    {
        if (WireContext.Current != WireVersion.V213 || V213BlockPrematureEnvSpawns) return [];
        var replies = new List<byte[]>();
        var placed = Kibelisks.OnMap(worldMap);
        for (var i = 0; i < placed.Count; i++)
        {
            var k = placed[i];
            double dx = k.Position[0] - at.X, dy = k.Position[1] - at.Y, distance2 = dx * dx + dy * dy;
            if (distance2 <= NpcViewRange * NpcViewRange && shownKibelisks.Add(i))
                replies.Add(GamePackets.EnvObjSpawn(Kibelisks.FirstKey + i, k.EnvObj, new Vector3d(k.Position[0], k.Position[1], k.Position[2]), k.Yaw, now, k.UniqueKey, k.Relationship));
            else if (distance2 > NpcForgetRange * NpcForgetRange && shownKibelisks.Remove(i))
                replies.Add(GamePackets.EnvObjDespawn(Kibelisks.FirstKey + i));
        }
        return replies;
    }

    /// <summary>Every Kibelisk of a map, sent at once; each one sent is recorded in <see cref="shownKibelisks"/> so SyncKibelisks does not spawn it twice.</summary>
    List<byte[]> KibeliskEnvObjectSpawns(int mapId, long now)
    {
        var replies = new List<byte[]>();
        var placed = Kibelisks.OnMap(mapId);
        for (var i = 0; i < placed.Count; i++)
        {
            var k = placed[i];
            replies.Add(GamePackets.EnvObjSpawn(Kibelisks.FirstKey + i, k.EnvObj, new Vector3d(k.Position[0], k.Position[1], k.Position[2]), k.Yaw, now, k.UniqueKey, k.Relationship));
            shownKibelisks.Add(i);
        }
        return replies;
    }

    /// <summary>2.0.13 after load: map Kibelisks and quest env objects and trigger actors near the player.</summary>
    List<byte[]> EnvObjectSpawnsAfterLoadV13(Vector3d at, long now)
    {
        if (!ProtocolWireProfile.Uses2013GameWire) return [];
        ResetKibeliskStreaming();
        var replies = KibeliskEnvObjectSpawns(worldMap, now);
        replies.AddRange(ObjectVisibility(at, now));
        return replies;
    }


    /// <summary>
    /// Candidate object keys in an InteractEnvObj_RQ. The live client (2026-10-15) sends a 01 byte, then
    /// the varint key, i64 0 and the EnvObj id; the earlier guesses (key right after the opcode) are kept after it.
    /// </summary>
    static int?[] EnvObjKeys(byte[] plain) =>
        [plain.Length > 3 && plain[2] == 1 ? QuestKey(plain, 3) : null, QuestKey(plain, 2), plain.Length >= 6 ? BitConverter.ToInt32(plain, 2) : null];

    /// <summary>The raw body of the last InteractEnvObj_RQ (research log).</summary>
    public byte[]? LastEnvObjRequest { get; private set; }

    /// <summary>
    /// Binding to a Kibelisk (official order): 0x3638 started, 0x363a completed, 0x3637 reply, then
    /// 0x9233 when newly bound and the quest progress (EngraveTeleportArtifact). The object is the
    /// one whose key the request carries (varint or i32 after the opcode).
    /// </summary>
    async Task<List<byte[]>> InteractEnvObjAsync(byte[] plain, long now, CancellationToken ct)
    {
        LastEnvObjRequest = plain;
        var placed = Kibelisks.OnMap(worldMap);
        int? index = null;
        foreach (var key in EnvObjKeys(plain))
            if (key is { } k && k - Kibelisks.FirstKey is var i && i >= 0 && i < placed.Count) { index = i; break; }
        if (index is not { } found) return await UseObjectAsync(plain, now, ct);
        var kibelisk = placed[found];
        var objectKey = Kibelisks.FirstKey + found;
        var replies = new List<byte[]>
        {
            GamePackets.InteractEnvObjStarted(objectKey, playerKey), GamePackets.InteractEnvObjCompleted(objectKey, playerKey), GamePackets.InteractEnvObjReply(objectKey),
        };
        var added = !engraved.Contains(kibelisk.ArtifactId);
        if (added && Store is { } store && CharacterId is { } character)
            added = (await Stored(async () => await store.EngraveTeleportArtifactAsync(character, kibelisk.ArtifactId, ct) ? [Array.Empty<byte>()] : [])).Count == 1;
        if (added)
        {
            engraved.Add(kibelisk.ArtifactId);
            replies.Add(GamePackets.EngravedTeleportArtifactAdd(kibelisk.ArtifactId));
            replies.AddRange(Achieve("EngraveTeleportArtifact", 1, e => e.Has(kibelisk.Artifact)));
        }
        if (questLog is not null)
            replies.AddRange(await Stored(() => QuestChangesAsync(questLog.Engraved(kibelisk.Artifact, level), ct)));
        return replies;
    }

    /// <summary>UseTeleportArtifact_RS results (CANDIDATE: the usmap names kTeleportArtifact_Fail_*, not their values).</summary>
    const int ArtifactNotFound = 1, ArtifactNotEngraved = 2, ArtifactCanNotMove = 3;
    /// <summary>How far from its Kibelisk a map's TeleportArtifact_* arrival point stands (Poeta 780 cm, Verteron within 3000).</summary>
    const double ArtifactArrivalRange = 3000;

    /// <summary>
    /// UseTeleportArtifact_RQ 0x9236 (the world map's teleport confirm): an engraved Kibelisk only. The dialog's cost is one
    /// teleport scroll, so one Telpo_Home item (530560001 / 560560002) in the bag is used up; without one the move is free
    /// (INFERRED: the cost table is not exported). Then 0x9237 and the move, across maps through the normal map load.
    /// </summary>
    async Task<List<byte[]>> UseTeleportArtifactAsync(byte[] plain, long now, CancellationToken ct)
    {
        var artifactId = ResolveUseTeleportArtifactId(plain);
        List<byte[]> Reply(int result) => [GamePackets.UseTeleportArtifactReply(artifactId, result)];
        if (!Kibelisks.TryGetPlacement(artifactId, out var mapId, out var placement)) return Reply(ArtifactNotFound);
        if (!engraved.Contains(artifactId)) return Reply(ArtifactNotEngraved);
        if (resources is null || dead || reloading) return Reply(ArtifactCanNotMove);
        var replies = Reply(0);
        if (Store is { } store && CharacterId is { } character && TeleportScroll() is { } scroll)
        {
            var used = await Stored(async () => await store.ConsumeItemAsync(character, scroll.InstanceId, scroll.Revision, 1, ct) ? [[]] : []);
            if (used.Count == 0) return Reply(ArtifactCanNotMove);
            replies.AddRange(await InventoryChangesAsync(ct, 0, DecreaseItemUse));
        }
        var arrival = Kibelisks.ArrivalPoint(mapId, placement, data.MapPoints(mapId), ArtifactArrivalRange);
        Note($"UseTeleportArtifact {artifactId}: map {mapId} at {arrival.X:F0},{arrival.Y:F0},{arrival.Z:F0}");
        // Official 2.0.13 (#2017): PrepareEnterMap_NT carries EAppearReasonType::Teleport (2).
        replies.AddRange(Teleport(mapId, arrival, now, reason: WireContext.Current == WireVersion.V213 ? (byte)2 : (byte)0));
        return replies;
    }

    /// <summary>
    /// UseTeleportArtifact_RQ body: the usmap names one i32 id; live 2.0.9 also sends map id then artifact id (10 bytes).
    /// If the wire value is a list index into 0x9232, map it to that engraved artifact id.
    /// </summary>
    static int ResolveUseTeleportArtifactId(byte[] plain, IReadOnlyList<int> engraved)
    {
        static bool IsArtifactId(int value) => Kibelisks.TryGetPlacement(value, out _, out _);
        static int PickIndexOrId(int value, IReadOnlyList<int> engraved)
        {
            if (engraved.Contains(value) || IsArtifactId(value)) return value;
            if (value >= 0 && value < engraved.Count) return engraved[value];
            return value;
        }
        if (plain.Length >= 10)
        {
            var first = BitConverter.ToInt32(plain, 2);
            var second = BitConverter.ToInt32(plain, 6);
            if (engraved.Contains(second) || IsArtifactId(second)) return second;
            if (engraved.Contains(first) || IsArtifactId(first)) return first;
            return PickIndexOrId(second, engraved);
        }
        return PickIndexOrId(BitConverter.ToInt32(plain, 2), engraved);
    }

    int ResolveUseTeleportArtifactId(byte[] plain) => ResolveUseTeleportArtifactId(plain, engraved);

    ItemState? TeleportScroll() =>
        storedItems.Values.Where(s => s.Location == "bag" && s.Quantity > 0 && Boxes.Use(s.TemplateId)?.Effect == "Telpo_Home")
            .OrderBy(s => s.TemplateId).FirstOrDefault();
}
