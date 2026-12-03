using Aion.Application.Gameplay;
using Aion.Core.Characters;
using Aion.Protocol.Native;

namespace Aion.World;

// Item use, reward boxes (chests) and rides (pets/mounts). Data: RewardBoxes (tools/data/boxes.json);
// wire: RidePackets. Chests: OpenRewardBox_RQ (or ItemUse_RQ on a chest) rolls the box, the store uses
// the box up and grants the rewards in one transaction, then pet items (AutoUseWhenAcquire) are used at
// once. Items (ItemUse_RQ): pet items acquire their ride (or a soul point when owned), soul items add
// soul points, potions heal (item skills: HpHeal_Item, HpHealRatio_Item, MpHeal_Item, FpHeal_Item), the
// return scroll casts and teleports home, Kina chests pay out. Rides: acquired with souls (0x9007),
// levelled with souls (0x9013), mounted (0x9001/0x9004); every acquired ride adds its VehicleStat stats.
public sealed partial class GameSession
{
    readonly Dictionary<int, RideEntry> rides = [];
    /// <summary>Soul crystals by ESoulCrystalType (6 = All).</summary>
    readonly Dictionary<int, int> crystals = [];
    public IReadOnlyDictionary<int, int> Crystals => crystals;
    static readonly Dictionary<string, int> CrystalTypes = new()
    {
        ["SoulCrystalFeral"] = 1, ["SoulCrystalIntellect"] = 2, ["SoulCrystalNature"] = 3, ["SoulCrystalTrans"] = 4, ["SoulCrystalSpecial"] = 5, ["SoulCrystalAll"] = 6,
    };
    public const int AllCrystals = 6;
    int defaultRide;
    int? mountedRide;
    long mountSummonUntilMs;
    bool rideContentsUnlocked;
    bool? subzoneAllowsRide;
    /// <summary>EContentsUnlockType::Ride (16): the client blocks CharGetOnRide locally until this is unlocked.</summary>
    public const byte RideContentsUnlock = 16;
    /// <summary>Acquired rides (soul points also collect for rides not acquired yet).</summary>
    public IReadOnlyCollection<int> Rides => rides.Values.Where(r => r.Owned).Select(r => r.RideId).ToList();
    public int? MountedRide => mountedRide;
    public IReadOnlyDictionary<int, RideEntry> RideStates => rides;
    static RewardBoxes Boxes => RewardBoxes.Embedded;
    /// <summary>Item cooldowns by Item.dat CoolTimeGroup (ready time).</summary>
    readonly Dictionary<string, long> itemCooldowns = [];
    /// <summary>A cast item in progress (return scroll): key, item, when it completes.</summary>
    (long Key, int ItemId, long DueMs)? itemCast;
    Vector3d? castFrom;
    /// <summary>Moving farther than this from where a cast item started cancels it (cm).</summary>
    public const double CastMoveTolerance = 100;

    bool OwnsRide(int ride) => rides.TryGetValue(ride, out var r) && r.Owned;

    async Task LoadRidesAsync(INativeCharacterStore store, Guid character, CancellationToken ct)
    {
        var stored = await store.RidesAsync(character, ct);
        rides.Clear();
        foreach (var r in stored.Rides) rides[r.RideId] = new RideEntry(r.RideId, r.Level, r.SoulPoints, r.Owned);
        defaultRide = stored.DefaultRide;
        crystals.Clear();
        foreach (var (type, amount) in stored.Crystals ?? new Dictionary<int, int>()) crystals[type] = amount;
        LoadBoards(stored.Boards);
        mountedRide = null;
        rideContentsUnlocked = false;
        subzoneAllowsRide = null;
    }

    bool OwnsAnyRide() => rides.Values.Any(r => r.Owned);

    /// <summary>Include Ride (16) in 0xe257 / 0xe258 when the player owns a mount or finished the Ride quest gate.</summary>
    public IEnumerable<byte> ExtraContentsUnlocks(IEnumerable<byte> questUnlocks)
    {
        if (rideContentsUnlocked || !OwnsAnyRide()) return [];
        if (questUnlocks.Contains(RideContentsUnlock)) { rideContentsUnlocked = true; return []; }
        return [RideContentsUnlock];
    }

    List<byte[]> UnlockRideContentsIfNeeded()
    {
        if (rideContentsUnlocked || !OwnsAnyRide()) return [];
        rideContentsUnlocked = true;
        return [GamePackets.ContentsUnlockUpdate([RideContentsUnlock])];
    }

    async Task PersistDefaultRideIfUnsetAsync(int rideId, CancellationToken ct)
    {
        if (defaultRide != 0 || rideId == 0 || Store is not { } store || CharacterId is not { } character || !OwnsRide(rideId)) return;
        if (await store.SetDefaultRideAsync(character, rideId, ct)) defaultRide = rideId;
    }

    bool SubzoneAllowsRideNow()
    {
        if (MapId is not { } map || position is not { } at) return true;
        return Subzones.AllowsRide(map, at);
    }

    List<byte[]> DismountIfSubzoneForbidden()
    {
        var allowed = SubzoneAllowsRideNow();
        if (subzoneAllowsRide == allowed) return [];
        subzoneAllowsRide = allowed;
        if (allowed || mountedRide is null) return [];
        mountedRide = null;
        var off = RidePackets.GetOffNotice(playerKey, RidePackets.BySubzone);
        worldPlayer?.Map?.Broadcast(worldPlayer, [off]);
        return [off];
    }

    void Remember(RideRecord r) => rides[r.RideId] = new RideEntry(r.RideId, r.Level, r.SoulPoints, r.Owned);

    List<byte[]> RememberRide(RideRecord r, long now)
    {
        var wasOwned = OwnsRide(r.RideId);
        Remember(r);
        return r.Owned && !wasOwned ? SyncVehicleCollectAchievements(now) : [];
    }

    byte[] RideInit()
    {
        var owned = rides.Values.Where(r => r.Owned).OrderBy(r => r.RideId).ToList();
        var initDefault = defaultRide;
        if (initDefault == 0 || !owned.Any(r => r.RideId == initDefault))
            initDefault = owned.FirstOrDefault()?.RideId ?? 0;
        return RidePackets.RideInitData(initDefault, owned, crystals, boards.Count > 0 ? boards.Values.ToList() : null);
    }

    /// <summary>
    /// 0x9002/0x9003 move fields while mounting: _move_state is EMoveStateModelType, _move_substate is EMoveStateType.
    /// Stop (0) on the model reads as on-foot idle to the client; use Run while seated even when standing still.
    /// </summary>
    (byte Model, byte Substate) MountMoveAckFields()
    {
        if (moving)
            return (RidePackets.MoveModelRun, sprinting ? RidePackets.MoveTypeSprint : RidePackets.MoveTypeRun);
        return (RidePackets.MoveModelRun, RidePackets.MoveTypeStop);
    }

    List<byte[]> MountAck(int ride)
    {
        mountedRide = ride;
        mountSummonUntilMs = Environment.TickCount64 + 5000;
        var (moveState, moveSubstate) = MountMoveAckFields();
        var notice = RidePackets.GetOnNotice(playerKey, ride, moveState, moveSubstate, isSprinting: sprinting && moving);
        worldPlayer?.Map?.Broadcast(worldPlayer, [notice]);
        worldPlayer?.Map?.UpdateVisibility(worldPlayer, refresh: true);
        if (WireContext.IsModern)
            return [.. InterruptItemCast(), RidePackets.GetOnReply(playerKey, RidePackets.OnSuccess, ride), .. RefreshStats()];
        return
        [
            .. InterruptItemCast(),
            RidePackets.GetOnReply(playerKey, 0, ride, moveState, moveSubstate, isSprinting: sprinting && moving),
            notice,
            .. RefreshStats(),
        ];
    }

    /// <summary>The ride's board after a ride gained a level (1 = acquired): exp added, the acquire/level message's board part.</summary>
    async Task<(List<byte[]> Extra, CreatureBoard? Board)> RideBoardAsync(RideInfo info, int rideLevel, CancellationToken ct)
    {
        var extra = await AddBoardExpAsync(info.Type, Boxes.RideBoardExp(rideLevel), ct);
        return (extra, boards.GetValueOrDefault((byte)info.Type));
    }

    /// <summary>A stat summed over the acquired rides at their levels (VehicleStat; CANDIDATE: every acquired ride counts).</summary>
    int RideStat(string stat) => rides.Values.Where(r => r.Owned).Sum(r => Boxes.RideStats(r.RideId, r.Level).GetValueOrDefault(stat));

    // ---------- Chests ----------

    /// <summary>0x5646 OpenRewardBox_RQ {i64 box uid, u8 select index, i32 open count}.</summary>
    Task<List<byte[]>> OpenBoxRequestAsync(byte[] plain, long now, CancellationToken ct) =>
        OpenBoxAsync(BitConverter.ToInt64(plain, 2), plain[10], BitConverter.ToInt32(plain, 11), now, ct);

    async Task<List<byte[]>> OpenBoxAsync(long uid, byte select, int count, long now, CancellationToken ct)
    {
        storedItems.TryGetValue(uid, out var row);
        var itemId = row?.TemplateId ?? 0;
        List<byte[]> Fail() => [RidePackets.OpenBoxReply(1, uid, itemId, select, count, [])];
        if (Store is not { } store || CharacterId is not { } character || row is null || row.Location != "bag"
            || resources is null || dead
            || Boxes.Use(row.TemplateId) is not { Effect: "RewardBox", Values: [var group, ..] })
            return Fail();
        var boxCooldown = Boxes.Cooldown(row.TemplateId);
        if (boxCooldown.Group != "None" && now < itemCooldowns.GetValueOrDefault(boxCooldown.Group)) return Fail();
        count = (int)Math.Min(Math.Clamp(count, 1, Math.Max(1, Boxes.MaxOpen(group))), row.Quantity);
        select = WeaponSkinBoxSelectIndex(select, group, row.TemplateId);
        var rolled = group == "Box_Package_RandomShop_Skin_A_s_02_b"
            ? Boxes.RollRandomShopSkinChest(className, count, rng)
            : Boxes.Roll(group, select, count, rng);
        if (count < 1 || rolled is not { Count: > 0 }) return Fail();
        var rewards = options.Rates.WithKinah(rolled);
        var done = await Stored(async () => await store.ConsumeAndGrantAsync(character, row.InstanceId, row.Revision, count, rewards, ct) ? [[]] : []);
        if (done.Count == 0) return Fail();
        if (boxCooldown.Group != "None")
        {
            itemCooldowns[boxCooldown.Group] = now + boxCooldown.CooldownMs;
            MarkItemCooldownDirty();
        }
        var replies = new List<byte[]> { RidePackets.OpenBoxReply(0, uid, itemId, select, count, rewards) };
        replies.AddRange(await InventoryChangesAsync(ct, IncreaseOpenRewardBox, DecreaseOpenRewardBox));
        var autoUse = await AutoUseAcquiredItemsAsync(rewards.Select(r => r.Item1), now, ct);
        replies.AddRange(autoUse);
        var backup = await EnsureBoxSkinGrantsAsync(rewards, autoUse, now, ct);
        replies.AddRange(backup);
        if (autoUse.Any(p => Opcode(p) == SkinUpdateNt) || backup.Count > 0)
            replies.Add(SkinInfo());
        return replies;
    }

    /// <summary>Item.dat AutoUseWhenAcquire effects the server applies (GetTitle 532560065, GetWing, AscensionGrade 533900001, ...).</summary>
    static bool AutoUsed(ItemUse use) => use is { AutoUse: true, Effect: "GetVehicle" or "GetVehicleSoul" or "GetVehicleSoulCrystal" or "GetWing" or "GetTitle"
        or "GetSkin" or "GetSkinSet" or "GetSocialAction" or "AscensionGrade" or "GetStigmaShard" } or { Effect: "GetDaevanionPoint" };

    /// <summary>Pet soul / soul-crystal loot drops that official 2.0.13 routes through EItemContainerType::kAutoUseItem (4) instead of kInventory (0).</summary>
    static bool IsSoulAutoUse(int templateId) =>
        Boxes.Use(templateId) is { AutoUse: true, Effect: "GetVehicleSoul" or "GetVehicleSoulCrystal" };

    const byte AutoUseContainer = 4;       // EItemContainerType::kAutoUseItem (OBSERVED 2.0.13 #1131/#1150)
    const byte DecreaseAutoUseItem = 38;   // 0x26 EDecreaseReason::kAutoUseItem (OBSERVED 2.0.13 #1150)

    /// <summary>Pet souls and Daevanion crystals apply on acquire (Item.dat AutoUseWhenAcquire; morph crystals drip points).</summary>
    async Task<List<byte[]>> AutoUseAcquiredItemsAsync(IEnumerable<int> templateIds, long now, CancellationToken ct, bool deferAutoUseTitles = false)
    {
        var replies = new List<byte[]>();
        foreach (var tid in templateIds.Distinct())
        {
            if (Boxes.Use(tid) is not { } use) continue;
            if (deferAutoUseTitles && use is { AutoUse: true, Effect: "GetTitle" }) continue;
            if (!AutoUsed(use)) continue;
            foreach (var key in storedItems.Where(s => s.Value.TemplateId == tid && s.Value.Location == "bag").Select(s => s.Key).ToList())
            {
                var count = use.Effect is "GetStigmaShard" && storedItems.TryGetValue(key, out var stack)
                    ? (int)Math.Clamp(stack.Quantity, 1, int.MaxValue) : 1;
                replies.AddRange(await UseItemAsync(key, now, ct, reply: false, count: count));
            }
        }
        return replies;
    }

    /// <summary>
    /// A GetWing item [Wing.dat id] (Item.dat, e.g. 532400002 Wing_D_Default_01_b, AutoUseWhenAcquire): used up, the wing registered
    /// and stored, then WingAcquire_NT 0x5673 (OBSERVED upstream: 0x5619, then 0x5673; no new 0x5672 list). Without it the
    /// HQ2101050/HQ1101020 reward wing stayed in the bag unusable. Refused (item kept) for a wing already registered or of the other race.
    /// </summary>
    async Task<List<byte[]>?> UseWingItemAsync(INativeCharacterStore store, Guid character, ItemState row, int wing, bool reply, CancellationToken ct)
    {
        if (registeredWings.Contains(wing)) return null;
        if (WingTables.Embedded.Of(wing) is { } info && info.Race != (profileRace == 2 ? "Dark" : "Light")) return null;
        var used = await Stored(async () => await store.ConsumeItemAsync(character, row.InstanceId, row.Revision, 1, ct) ? [[]] : []);
        if (used.Count == 0) return null;
        await Stored(async () => await store.GrantWingAsync(character, wing, ct) ? [[]] : []);
        registeredWings.Add(wing);
        var replies = Used(row, reply);
        replies.Add(GamePackets.WingAcquire(playerKey, wing));
        replies.AddRange(await InventoryChangesAsync(ct, 0, DecreaseItemUse));
        replies.AddRange(RefreshStats());   // owned-wing stats
        return replies;
    }

    /// <summary>
    /// An AscensionGrade item ["AscensionGrade_2"] (533900001 Ascension_Grade2_A_c_01_b, AutoUseWhenAcquire): used up; ascends when the grade is
    /// higher. Already ascended (the quest turn-in ascends first) it is only used up, so it no longer sits in the bag unusable.
    /// </summary>
    async Task<List<byte[]>?> UseAscensionItemAsync(INativeCharacterStore store, Guid character, ItemState row, int grade, bool reply, CancellationToken ct)
    {
        var used = await Stored(async () => await store.ConsumeItemAsync(character, row.InstanceId, row.Revision, 1, ct) ? [[]] : []);
        if (used.Count == 0) return null;
        var replies = Used(row, reply);
        replies.AddRange(await InventoryChangesAsync(ct, 0, DecreaseItemUse));
        if ((selected?.Ascension ?? 1) < grade && await store.AscendAsync(character, grade, ct)) replies.AddRange(Ascend(grade));
        return replies;
    }

    /// <summary>Auto-use items acquired before their effect was handled (a GetWing reward left in the bag), at world entry.</summary>
    async Task<List<byte[]>> AutoUsePendingItemsAsync(long now, CancellationToken ct) =>
        await AutoUseAcquiredItemsAsync(storedItems.Values.Where(s => s.Location == "bag" && Boxes.Use(s.TemplateId) is { } pending && pending.Effect != "GetDaevanionPoint" && AutoUsed(pending))
            .Select(s => s.TemplateId).ToList(), now, ct);

    // ---------- Item use ----------

    /// <summary>
    /// 0x5614 ItemUseByItemID_RQ (dev 0x3756 + 0x1ebe, 22 bytes): uid i64 | item id i32 | use count i32 | pad i32.
    /// Daevanion / godstone UIs and quickbar auto-use (may send template id with a stale uid; resolved via bag stack).
    /// </summary>
    async Task<List<byte[]>> UseItemByItemIdAsync(byte[] plain, long now, CancellationToken ct)
    {
        if (plain.Length < 18)
            return [RidePackets.ItemUseByItemIdReply(1, 0, 0, 0)];
        var uid = BitConverter.ToInt64(plain, 2);
        var itemId = BitConverter.ToInt32(plain, 10);
        var useCount = Math.Max(1, BitConverter.ToInt32(plain, 14));
        List<byte[]> Fail(long? failUid = null) => [RidePackets.ItemUseByItemIdReply(1, failUid ?? uid, itemId, useCount)];

        storedItems.TryGetValue(uid, out var row);
        if (row is null || row.Location != "bag" || row.TemplateId != itemId || row.Quantity < useCount)
        {
            if (useCount == 1 && ResolveBagStack(itemId, uid) is { } stack)
            {
                uid = WireKey(stack);
                row = stack;
            }
            else return Fail();
        }

        var use = Boxes.Use(row.TemplateId);
        if (Store is not { } store || CharacterId is not { } character || resources is null || dead)
            return Fail(uid);
        var useCooldown = Boxes.Cooldown(row.TemplateId);
        if (useCooldown.Group != "None" && now < itemCooldowns.GetValueOrDefault(useCooldown.Group))
            return Fail(uid);

        List<byte[]>? effectReplies = use?.Effect switch
        {
            "GetDaevanionPoint" => await UseDaevanionPointItemAsync(store, character, row, use, reply: false, ct, useCount),
            "GetSkillPoint" => await UseGetSkillPointItemAsync(store, character, row, use, reply: false, ct, useCount),
            "GetStigmaShard" => await UseStigmaShardItemAsync(store, character, row, use, reply: false, ct, useCount),
            "GetGodstone" => await UseGodstoneItemAsync(store, character, row, reply: false, useCount, ct),
            "BattlePassExp" or "AddContentsTicket" or "Fix_DaevanionPoint" or "GetStigmaShardSuperior" =>
                await UseItemAsync(uid, now, ct, reply: false, count: useCount),
            "RewardBox" => await OpenBoxAsync(uid, 0, useCount, now, ct),
            _ => await UseItemAsync(uid, now, ct, reply: false, count: useCount),
        };
        if (effectReplies is null)
        {
            if (use is not null)
                LogItemUseRefused(itemId, use.Effect, ItemUseRefusalReason(use.Effect));
            return Fail(uid);
        }
        if (effectReplies.Count == 0) return Fail(uid);
        if (!usedCountApplied && use?.Effect != "RewardBox") useCount = 1;

        if (use is not null)
        {
            var cooldown = Boxes.Cooldown(row.TemplateId);
            // Return scroll: the cooldown starts when the cast completes (CompleteItemCastAsync).
            if (cooldown.Group != "None" && use.Effect is not "Telpo_Home" and not "Telpo_Agit")
            {
                itemCooldowns[cooldown.Group] = now + cooldown.CooldownMs;
                MarkItemCooldownDirty();
            }
            effectReplies.AddRange(AchieveItemUse(itemId, use.Effect));
            LogItemUse(itemId, use.Effect);
            if (use.Effect == "Skill") LogQuickSlotAutoUse(itemId, -1, "client");
        }

        return [RidePackets.ItemUseByItemIdReply(0, uid, itemId, useCount), .. effectReplies];
    }

    /// <summary>
    /// 0x5612 ItemUse_RQ {i64 uid}. Refused (result 1) for an unknown or cooling item, or an effect
    /// that is not implemented; always answers 0x5613 (never leaves the request unanswered).
    /// </summary>
    bool usedCountApplied;

    async Task<List<byte[]>> UseItemAsync(long uid, long now, CancellationToken ct, bool reply = true, int count = 1)
    {
        usedCountApplied = false;
        storedItems.TryGetValue(uid, out var row);
        var itemId = row?.TemplateId ?? 0;
        var use = row is null ? null : Boxes.Use(row.TemplateId);
        List<byte[]> Fail() => reply ? [RidePackets.ItemUseReply(1, uid, itemId)] : [];
        if (Store is not { } store || CharacterId is not { } character || row is null || row.Location != "bag" || resources is null || dead)
            return Fail();
        if (use is { Effect: "RewardBox" }) return await OpenBoxAsync(uid, 0, 1, now, ct);
        var questAcquire = await TryQuestAcquireFromItemAsync(store, character, row, use, now, reply, ct);
        if (questAcquire.Count > 0) return questAcquire;
        // Duty scrolls (Item.dat UseEffect GetDutyQuest [group]): a duty quest of the group (GameSession.Duty.cs).
        if (ResolveDutyScrollGroup(row.TemplateId, use) is { } dutyGroup)
        {
            var dutyCooldown = Boxes.Cooldown(row.TemplateId);
            if (dutyCooldown.Group != "None" && now < itemCooldowns.GetValueOrDefault(dutyCooldown.Group)) return Fail();
            var given = await UseDutyScrollAsync(store, character, row, dutyGroup, uid, reply, ct);
            if (given.Any(b => b.Length >= 2 && (b[0] | b[1] << 8) == 0x8d11) && dutyCooldown.Group != "None")
                itemCooldowns[dutyCooldown.Group] = now + dutyCooldown.CooldownMs;
            return given;
        }
        if (use is null)
        {
            LogItemUseRefused(itemId, null, "missing_use_data");
            return Fail();
        }
        var cooldown = Boxes.Cooldown(row.TemplateId);
        if (cooldown.Group != "None" && now < itemCooldowns.GetValueOrDefault(cooldown.Group)) return Fail();
        var replies = await DispatchItemUseEffectAsync(store, character, row, use, reply, now, ct, count);
        if (replies is null)
        {
            LogItemUseRefused(itemId, use.Effect, ItemUseRefusalReason(use.Effect));
            return Fail();
        }
        // Return scroll: the cooldown starts when the cast completes (CompleteItemCastAsync), not at cast start.
        if (cooldown.Group != "None" && use.Effect is not "Telpo_Home" and not "Telpo_Agit")
        {
            itemCooldowns[cooldown.Group] = now + cooldown.CooldownMs;
            MarkItemCooldownDirty();
        }
        replies.AddRange(AchieveItemUse(itemId, use.Effect));
        if (reply) LogItemUse(itemId, use.Effect);
        return replies;
    }

    List<byte[]> Used(ItemState row, bool reply) =>
        reply ? [RidePackets.ItemUseReply(0, WireKey(row), row.TemplateId), RidePackets.ItemUsed(WireKey(row), row.TemplateId)] : [RidePackets.ItemUsed(WireKey(row), row.TemplateId)];

    async Task<List<byte[]>?> UseAgitDecoItemAsync(INativeCharacterStore store, Guid character, ItemState row, int decoId, bool reply, CancellationToken ct)
    {
        if (guild is null) return null;
        var outcome = "none";
        await Stored(async () => { outcome = await store.GrantGuildAgitDecoAsync(character, row.InstanceId, row.Revision, decoId, ct); return []; });
        if (outcome != "ok") return null;
        await ReloadGuildAsync(ct);
        return [.. Used(row, reply), .. await InventoryChangesAsync(ct, 0, 0)];
    }

    /// <summary>A pet item: the ride is acquired (0x9009), or one soul point when already owned (0x900d).</summary>
    async Task<List<byte[]>?> UsePetItemAsync(INativeCharacterStore store, Guid character, ItemState row, ItemUse use, bool reply, CancellationToken ct)
    {
        if (use.Values is not [var value, ..] || !int.TryParse(value, out var rideId) || Boxes.Ride(rideId) is not { } info) return null;
        var owned = OwnsRide(rideId);
        RideRecord? ride = null;
        await Stored(async () => (ride = await store.UseRideItemAsync(character, row.InstanceId, row.Revision, rideId, ct)) is null ? [] : [[]]);
        if (ride is null) return null;
        var replies = Used(row, reply);
        if (owned)
        {
            Remember(ride);
            replies.Add(RidePackets.SoulPoints([(rideId, 1)]));
        }
        else
        {
            var (extra, board) = await RideBoardAsync(info, 1, ct);
            replies.Add(RidePackets.Acquired(playerKey, rideId, ride.Level, (byte)info.Type, board?.Level ?? 1, board?.Exp ?? 0));
            replies.AddRange(extra);
            await PersistDefaultRideIfUnsetAsync(rideId, ct);
            replies.AddRange(RememberRide(ride, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        }
        replies.AddRange(UnlockRideContentsIfNeeded());
        replies.AddRange(await InventoryChangesAsync(ct, IncreaseItemUse, DecreaseItemUse));
        if (!owned)
        {
            replies.AddRange(RefreshStats());
            replies.Add(RideInit());
        }
        return replies;
    }

    /// <summary>A soul item [ride, count]: soul points for the ride (0x900d), or soul crystals (0x9011 reason Item) once the ride is at max level (OBSERVED 2.0.13 #1146/#1788).</summary>
    async Task<List<byte[]>?> UseSoulItemAsync(INativeCharacterStore store, Guid character, ItemState row, ItemUse use, bool reply, CancellationToken ct, int useCount = 1, bool emitInventory = true)
    {
        if (use.Values is not [var value, var amount, ..] || !int.TryParse(value, out var rideId) || !int.TryParse(amount, out var souls) || souls < 1
            || Boxes.Ride(rideId) is not { } rideInfo) return null;
        useCount = (int)Math.Clamp((long)useCount, 1L, Math.Min(row.Quantity, int.MaxValue));
        var totalSouls = souls * useCount;
        var suppressUsedNotice = !reply && WireContext.Current == WireVersion.V213;
        // Official 2.0.13 (#438 + #1146/#1788): when the ride is already owned at max level (cost 0), soul items convert directly into Soul Crystals (0x9011 reason Item) for Genus Insight.
        if (rides.TryGetValue(rideId, out var existing) && existing.Owned && Boxes.RideLevelCost(existing.Level) == 0 && rideInfo.Crystal > 0)
        {
            int? totalCrystals = null;
            await Stored(async () => (totalCrystals = await store.AddRideCrystalsAsync(character, row.InstanceId, row.Revision, rideInfo.Crystal, totalSouls, ct, consumeItems: useCount)) is null ? [] : [[]]);
            if (totalCrystals is not { } nowCrystals) return null;
            if (useCount > 1) usedCountApplied = true;
            crystals[rideInfo.Crystal] = nowCrystals;
            var crystalReplies = suppressUsedNotice ? new List<byte[]>() : Used(row, reply);
            crystalReplies.Add(RidePackets.CrystalsGained(new Dictionary<int, int> { [rideInfo.Crystal] = totalSouls }, RidePackets.ItemReason));
            if (emitInventory) crystalReplies.AddRange(await InventoryChangesAsync(ct, IncreaseItemUse, DecreaseItemUse));
            return crystalReplies;
        }
        RideRecord? ride = null;
        await Stored(async () => (ride = await store.AddRideSoulsAsync(character, row.InstanceId, row.Revision, rideId, totalSouls, ct, consumeItems: useCount)) is null ? [] : [[]]);
        if (ride is null) return null;
        if (useCount > 1) usedCountApplied = true;
        Remember(ride);
        var replies = suppressUsedNotice ? new List<byte[]>() : Used(row, reply);
        replies.Add(RidePackets.SoulPoints([(rideId, totalSouls)]));
        replies.AddRange(await TryAutoAcquireRideRepliesAsync(rideId, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ct));
        if (emitInventory) replies.AddRange(await InventoryChangesAsync(ct, IncreaseItemUse, DecreaseItemUse));
        return replies;
    }

    /// <summary>A crystal item [ESoulCrystalType name, count]: crystals of that type (0x9011 reason Item).</summary>
    async Task<List<byte[]>?> UseCrystalItemAsync(INativeCharacterStore store, Guid character, ItemState row, ItemUse use, bool reply, CancellationToken ct, int useCount = 1, bool emitInventory = true)
    {
        if (use.Values is not [var name, var amount, ..] || !CrystalTypes.TryGetValue(name, out var type) || !int.TryParse(amount, out var perItem) || perItem < 1) return null;
        useCount = (int)Math.Clamp((long)useCount, 1L, Math.Min(row.Quantity, int.MaxValue));
        var grant = perItem * useCount;
        int? total = null;
        await Stored(async () => (total = await store.AddRideCrystalsAsync(character, row.InstanceId, row.Revision, type, grant, ct, consumeItems: useCount)) is null ? [] : [[]]);
        if (total is not { } now) return null;
        if (useCount > 1) usedCountApplied = true;
        crystals[type] = now;
        var suppressUsedNotice = !reply && WireContext.Current == WireVersion.V213;
        var replies = suppressUsedNotice ? new List<byte[]>() : Used(row, reply);
        replies.Add(RidePackets.CrystalsGained(new Dictionary<int, int> { [type] = grant }, RidePackets.ItemReason));
        if (emitInventory) replies.AddRange(await InventoryChangesAsync(ct, IncreaseItemUse, DecreaseItemUse));
        return replies;
    }

    /// <summary>
    /// Official 2.0.13 (#1131-#1150, #1586-#1604, #1772-#1795) auto-use soul loot consumption:
    /// consumes the granted soul stacks directly without emitting kInventory 0x561b or 0x5616 ItemUsed_NT,
    /// returning 0x900d / 0x9011 and the final kAutoUseItem Remove 0x561b (DecreaseReason = kAutoUseItem = 38).
    /// </summary>
    async Task<List<byte[]>> AutoUseSoulDropsV213Async(IReadOnlyList<(long AutoKey, int ItemId, long Count)> soulItems, long now, CancellationToken ct)
    {
        if (Store is not { } store || CharacterId is not { } character || soulItems.Count == 0) return [];
        var replies = new List<byte[]>();
        // Only the granted count is spent per template: souls the bag already held (other stacks) stay in the bag.
        foreach (var grantedTid in soulItems.GroupBy(s => s.ItemId))
        {
            if (Boxes.Use(grantedTid.Key) is not { } use) continue;
            var remaining = grantedTid.Sum(s => s.Count);
            foreach (var key in storedItems.Where(s => s.Value.TemplateId == grantedTid.Key && s.Value.Location == "bag").Select(s => s.Key).ToList())
            {
                if (remaining <= 0) break;
                if (!storedItems.TryGetValue(key, out var row)) continue;
                var count = (int)Math.Clamp(Math.Min(remaining, row.Quantity), 1, int.MaxValue);
                List<byte[]>? applied = use.Effect switch
                {
                    "GetVehicleSoul" => await UseSoulItemAsync(store, character, row, use, reply: false, ct, useCount: count, emitInventory: false),
                    "GetVehicleSoulCrystal" => await UseCrystalItemAsync(store, character, row, use, reply: false, ct, useCount: count, emitInventory: false),
                    _ => null,
                };
                if (applied is null) continue;
                remaining -= count;
                replies.AddRange(applied);
                replies.AddRange(AchieveItemUse(grantedTid.Key, use.Effect));
            }
        }
        // Refresh cached inventory silently so consumed soul stacks are dropped from storedItems/inventory without emitting a kInventory 0x561b.
        var refreshed = await LoadInventoryAsync(store, character, ct);
        Remember(refreshed);
        foreach (var (autoKey, itemId, _) in soulItems)
        {
            var removed = new InventoryItem(autoKey, itemId, 0, AutoUseContainer, 0);
            replies.Add(GamePackets.ItemModificationList([new ItemModification(2, removed, Decrease: DecreaseAutoUseItem)]));
        }
        return replies;
    }

    /// <summary>
    /// 0x900f RideSoulCrystallize_RQ {array {ride i32, points i32}}: soul points become crystals of each
    /// ride's ESoulCrystalType, one for one (CANDIDATE rate).
    /// </summary>
    async Task<List<byte[]>> CrystallizeAsync(byte[] plain, CancellationToken ct)
    {
        var targets = new List<(int RideId, int Points, int CrystalType)>();
        try
        {
            var reader = new PacketReader(plain) { Offset = 2 };
            var count = reader.Varint();
            for (var i = 0; i < count && i < 256; i++) targets.Add(((int)reader.U32(), (int)reader.U32(), 0));
        }
        catch (ProtocolException) { return [RidePackets.CrystallizeReply(1, [])]; }
        targets = targets.Select(x => x with { CrystalType = Boxes.Ride(x.RideId)?.Crystal ?? 0 }).ToList();
        if (Store is not { } store || CharacterId is not { } character || targets.Count == 0
            || targets.Any(x => x.Points < 1 || x.CrystalType < 1 || !rides.TryGetValue(x.RideId, out var r) || r.SoulPoints < x.Points)
            || targets.GroupBy(x => x.RideId).Any(g => g.Count() > 1))
            return [RidePackets.CrystallizeReply(1, [])];
        var done = await Stored(async () => await store.CrystallizeAsync(character, targets, ct) ? [[]] : []);
        if (done.Count == 0) return [RidePackets.CrystallizeReply(1, [])];
        foreach (var (ride, points, type) in targets)
        {
            rides[ride] = rides[ride] with { SoulPoints = rides[ride].SoulPoints - points };
            crystals[type] = crystals.GetValueOrDefault(type) + points;
        }
        var pairs = targets.Select(x => (x.RideId, x.Points)).ToList();
        return [RidePackets.CrystallizeReply(0, pairs), RidePackets.SoulPointsSpent(pairs),
            RidePackets.CrystalsGained(targets.GroupBy(x => x.CrystalType).ToDictionary(g => g.Key, g => g.Sum(x => x.Points)), RidePackets.CrystallizeReason)];
    }

    /// <summary>Whether souls plus crystals of the ride's type (then All) cover a cost.</summary>
    bool CanPay(int rideId, int cost) =>
        (rides.TryGetValue(rideId, out var r) ? r.SoulPoints : 0) + crystals.GetValueOrDefault(Boxes.Ride(rideId)?.Crystal ?? 0) + crystals.GetValueOrDefault(AllCrystals) >= cost;

    /// <summary>Mirrors the store's payment: souls first, then crystals of the type, then All; the messages for what was spent.</summary>
    List<byte[]> Paid(int rideId, int soulsBefore, int cost)
    {
        var replies = new List<byte[]>();
        var fromSouls = Math.Min(soulsBefore, cost);
        if (fromSouls > 0) replies.Add(RidePackets.SoulPointsSpent([(rideId, fromSouls)]));
        var rest = cost - fromSouls;
        var spent = new Dictionary<int, int>();
        foreach (var type in new[] { Boxes.Ride(rideId)?.Crystal ?? 0, AllCrystals }.Where(t => t > 0).Distinct())
        {
            var take = Math.Min(crystals.GetValueOrDefault(type), rest);
            if (take <= 0) continue;
            crystals[type] -= take;
            spent[type] = take;
            rest -= take;
        }
        if (spent.Count > 0) replies.Add(RidePackets.CrystalsSpent(spent));
        return replies;
    }

    /// <summary>Kina chests [amount] × count: the chests are consumed and the Kina currency item granted in one step.</summary>
    async Task<List<byte[]>?> UseKinaItemAsync(INativeCharacterStore store, Guid character, ItemState row, long kina, int count, bool reply, CancellationToken ct)
    {
        var amount = Math.Max(1, options.Rates.KinahAmount(checked(kina * count)));
        var done = await Stored(async () => await store.ConsumeAndGrantAsync(character, row.InstanceId, row.Revision, count, [(KinaItemId, amount)], ct) ? [[]] : []);
        if (done.Count == 0) return null;
        usedCountApplied = true;
        return [.. Used(row, reply), .. await InventoryChangesAsync(ct, IncreaseItemUse, DecreaseItemUse)];
    }

    /// <summary>
    /// An item skill (potions, food, drinks, scrolls): instant HP/MP/FP heals now; Abnormal_True
    /// effects (heal over time, stat buffs) go through ApplyItemAbnormals. The official order: skill
    /// start on the player (0x3802), the item count (0x561b), ItemUse_NT (0x5616), then the effect.
    /// </summary>
    async Task<List<byte[]>?> UseSkillItemAsync(INativeCharacterStore store, Guid character, ItemState row, ItemUse use, bool reply, long now, CancellationToken ct)
    {
        if (use.Values is not [var value, ..] || !int.TryParse(value, out var skillId) || resources is not { } r) return null;
        var effects = Boxes.SkillEffects(skillId);
        int Roll(SkillEffectRow e) => rng.Next(Math.Min(e.Value(0), e.Value(1)), Math.Max(e.Value(0), e.Value(1)) + 1);
        int hp = 0, mp = 0, fp = 0;
        foreach (var e in effects)
            switch (e.Type)
            {
                case "HpHeal_Item": hp += Roll(e); break;
                // CANDIDATE: values 0/1 are the share of max HP in 1/10000.
                case "HpHealRatio_Item": hp += (int)((long)r.HpMax * Roll(e) / 10_000); break;
                case "MpHeal_Item": mp += Roll(e); break;
                case "FpHeal_Item": fp += Roll(e); break;
            }
        var abnormal = effects.Any(e => e.Type == "Abnormal_True");
        var dispel = effects.Any(e => e.Type == "Dispel_True");
        var noEffect = effects.Any(e => e.Type == "NoEffect");
        if (hp > 0 && r.Hp >= r.HpMax) hp = 0;
        if (mp > 0 && r.Mp >= r.MpMax) mp = 0;
        if (fp > 0 && r.FpMax > 0 && r.Fp >= r.FpMax) fp = 0;
        if (!ItemSkillSupported(effects) || (hp == 0 && mp == 0 && fp == 0 && !abnormal && !dispel && !noEffect))
            return null;
        if (abnormal && !CanApplyItemAbnormals(effects))
            return null;
        var done = await Stored(async () => await store.ConsumeItemAsync(character, row.InstanceId, row.Revision, 1, ct) ? [[]] : []);
        if (done.Count == 0) return null;
        actionUid = actionUid % 255 + 1;
        var replies = new List<byte[]>();
        if (reply) replies.Add(RidePackets.ItemUseReply(0, WireKey(row), row.TemplateId));
        replies.Add(GamePackets.SkillStart(skillId, actionUid, worldPlayer?.Heading ?? 0, position ?? Vector3d.Zero, playerKey, actorKey: playerKey));
        replies.AddRange(await InventoryChangesAsync(ct, 0, DecreaseItemUse));
        replies.Add(RidePackets.ItemUsed(WireKey(row), row.TemplateId));
        r.Hp = Math.Min(r.HpMax, r.Hp + hp);
        r.Mp = Math.Min(r.MpMax, r.Mp + mp);
        if (r.FpMax > 0) r.Fp = Math.Min(r.FpMax, r.Fp + fp);
        if (hp > 0 || mp > 0) replies.Add(r.Update());
        if (fp > 0 && r.FpMax > 0) replies.Add(GamePackets.CharPoints(playerKey, [(CharPoint.Fp, r.Fp)]));
        if (effects.Any(e => e.Type == "Dispel_True")) replies.AddRange(DispelDebuffs(now));
        if (abnormal) replies.AddRange(ApplyItemAbnormals(skillId, effects, now));
        // 2.0.13: close the item's 0x3802 SkillStart_NT with 0x3806 SkillEnd_NT so the client does not stay locked in skill state.
        if (WireContext.Current == WireVersion.V213)
            replies.Add(GamePackets.SkillEnd(playerKey, skillId, actionUid));
        return replies;
    }

    /// <summary>A cast item (return scroll): 0x5617 now, completed on the tick after the cast time unless the player moves.</summary>
    List<byte[]>? StartItemCast(ItemState row, ItemCooldown cooldown, bool reply, long now)
    {
        var key = WireKey(row);
        itemCast = (key, row.TemplateId, now + Math.Max(0, cooldown.CastMs));
        castFrom = position;
        var started = RidePackets.ItemUseStarted(playerKey, key, row.TemplateId);
        worldPlayer?.Map?.Broadcast(worldPlayer, [started]);
        return reply ? [RidePackets.ItemUseReply(0, key, row.TemplateId), started] : [started];
    }

    /// <summary>Moving (or casting) cancels a cast item: 0x5618 to the player and those nearby.</summary>
    List<byte[]> InterruptItemCast()
    {
        if (itemCast is not { } cast) return [];
        itemCast = null;
        var stopped = RidePackets.ItemUseInterrupted(playerKey, cast.Key, cast.ItemId);
        worldPlayer?.Map?.Broadcast(worldPlayer, [stopped]);
        return [stopped];
    }

    /// <summary>A finished cast: the scroll is used up, 0x5619, then Telpo_Home вЂ” bound Kibelisk if any, else race home map.</summary>
    async Task<List<byte[]>> CompleteItemCastAsync(long now, CancellationToken ct)
    {
        if (itemCast is not { } cast || now < cast.DueMs) return [];
        itemCast = null;
        if (Store is not { } store || CharacterId is not { } character || !storedItems.TryGetValue(cast.Key, out var row) || resources is null || dead) return [];
        var cooldown = Boxes.Cooldown(cast.ItemId);
        if (row.Location != "bag" || row.TemplateId != cast.ItemId
            || (cooldown.Group != "None" && now < itemCooldowns.GetValueOrDefault(cooldown.Group)))
            return [RidePackets.ItemUseInterrupted(playerKey, cast.Key, cast.ItemId, 0)];
        var done = await Stored(async () => await store.ConsumeItemAsync(character, row.InstanceId, row.Revision, 1, ct) ? [[]] : []);
        if (done.Count == 0) return [RidePackets.ItemUseInterrupted(playerKey, cast.Key, cast.ItemId, 0)];
        if (cooldown.Group != "None")
        {
            itemCooldowns[cooldown.Group] = now + cooldown.CooldownMs;
            MarkItemCooldownDirty();
        }
        var completed = RidePackets.ItemUseCompleted(playerKey, cast.Key, cast.ItemId);
        worldPlayer?.Map?.Broadcast(worldPlayer, [completed]);
        var use = Boxes.Use(cast.ItemId);
        var (targetMap, home) = use?.Effect == "Telpo_Agit" ? TelpoAgitDestination() : TelpoHomeDestination();
        if (use?.Effect == "Telpo_Agit" && (guild?.AgitId is not > 0 || targetMap == 0))
            return [RidePackets.ItemUseInterrupted(playerKey, cast.Key, cast.ItemId, 0)];
        return [completed, RidePackets.ItemUsed(cast.Key, cast.ItemId), .. await InventoryChangesAsync(ct, 0, DecreaseItemUse), .. Teleport(targetMap, home, now)];
    }

    /// <summary>Return scroll destination: latest engraved TeleportArtifact (bind point), else race starter home.</summary>
    (int MapId, Vector3d Position) TelpoHomeDestination()
    {
        for (var i = engraved.Count - 1; i >= 0; i--)
        {
            if (Kibelisks.TryPlacement(engraved[i], out var mapId, out var at))
                return (mapId, at);
        }
        var raceHome = HomeMap;
        var point = data.MapPoints(raceHome).Where(p => p.Key.Contains("home", StringComparison.OrdinalIgnoreCase))
            .Select(p => (Vector3d?)new Vector3d(p.Value[0], p.Value[1], p.Value[2])).FirstOrDefault()
            ?? data.MapStart(raceHome)?.Position ?? GamePackets.SpawnPosition;
        return (raceHome, point);
    }

    // ---------- Rides ----------

    /// <summary>0x9007 CharRideAcquire_RQ {i32 ride}: a ride with enough soul points (VehicleList NeedSoul) is acquired.</summary>
    async Task<List<byte[]>> AcquireRideAsync(int rideId, CancellationToken ct)
    {
        if (Store is not { } store || CharacterId is not { } character || Boxes.Ride(rideId) is not { } info || info.NeedSoul < 1
            || OwnsRide(rideId) || !CanPay(rideId, info.NeedSoul))
            return [RidePackets.AcquireReply(playerKey, 1)];
        var soulsBefore = rides.TryGetValue(rideId, out var entry) ? entry.SoulPoints : 0;
        RideRecord? ride = null;
        await Stored(async () => (ride = await store.AcquireRideWithSoulsAsync(character, rideId, info.NeedSoul, info.Crystal, ct)) is null ? [] : [[]]);
        if (ride is null) return [RidePackets.AcquireReply(playerKey, 1)];
        var paid = Paid(rideId, soulsBefore, info.NeedSoul);
        var (extra, board) = await RideBoardAsync(info, 1, ct);
        await PersistDefaultRideIfUnsetAsync(rideId, ct);
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return [RidePackets.AcquireReply(playerKey, 0), .. paid, RidePackets.Acquired(playerKey, rideId, ride.Level, (byte)info.Type, board?.Level ?? 1, board?.Exp ?? 0),
            .. extra, .. RememberRide(ride, nowMs), .. RefreshStats(), .. UnlockRideContentsIfNeeded()];
    }

    /// <summary>0x9013 RideLevelUp_RQ {i32 ride}: an acquired ride levels up for VehicleLevel NeedSoulCount soul points.</summary>
    async Task<List<byte[]>> LevelUpRideAsync(int rideId, CancellationToken ct)
    {
        var info = Boxes.Ride(rideId);
        rides.TryGetValue(rideId, out var entry);
        List<byte[]> Fail() => [RidePackets.LevelUpReply(1, rideId, entry?.Level ?? 0, (byte)(info?.Type ?? 0))];
        var cost = entry is null ? 0 : Boxes.RideLevelCost(entry.Level);
        if (Store is not { } store || CharacterId is not { } character || info is null || entry is not { Owned: true } || cost < 1 || !CanPay(rideId, cost))
            return Fail();
        RideRecord? ride = null;
        await Stored(async () => (ride = await store.LevelUpRideAsync(character, rideId, cost, info.Crystal, Boxes.RideMaxLevel, ct)) is null ? [] : [[]]);
        if (ride is null) return Fail();
        var paid = Paid(rideId, entry.SoulPoints, cost);
        Remember(ride);
        var (extra, board) = await RideBoardAsync(info, ride.Level, ct);
        return [RidePackets.LevelUpReply(0, rideId, ride.Level, (byte)info.Type, board?.Level ?? 1, board?.Exp ?? 0), .. paid, .. extra, .. RefreshStats()];
    }

    /// <summary>Acquires the ride when soul points (and crystals) cover VehicleList NeedSoul but the row is not owned yet.</summary>
    async Task<List<byte[]>> TryAutoAcquireRideRepliesAsync(int rideId, long nowMs, CancellationToken ct)
    {
        if (rideId <= 0 || OwnsRide(rideId) || Boxes.Ride(rideId) is not { NeedSoul: > 0 } info || !CanPay(rideId, info.NeedSoul))
            return [];
        if (Store is not { } store || CharacterId is not { } character) return [];
        var soulsBefore = rides.TryGetValue(rideId, out var entry) ? entry.SoulPoints : 0;
        RideRecord? ride = null;
        await Stored(async () => (ride = await store.AcquireRideWithSoulsAsync(character, rideId, info.NeedSoul, info.Crystal, ct)) is null ? [] : [[]]);
        if (ride is null) return [];
        var paid = Paid(rideId, soulsBefore, info.NeedSoul);
        var (extra, board) = await RideBoardAsync(info, 1, ct);
        Remember(ride);
        await PersistDefaultRideIfUnsetAsync(rideId, ct);
        return [.. paid, RidePackets.Acquired(playerKey, rideId, ride.Level, (byte)info.Type, board?.Level ?? 1, board?.Exp ?? 0),
            .. extra, .. RememberRide(ride, nowMs), .. RefreshStats(), .. UnlockRideContentsIfNeeded()];
    }

    string MountRefusalReason(int ride)
    {
        if (resources is null || dead) return "dead_or_no_resources";
        if (!SubzoneAllowsRideNow()) return "subzone_forbidden";
        if (ride <= 0) return "no_ride";
        if (!rides.ContainsKey(ride)) return "unknown_ride";
        if (!OwnsRide(ride)) return CanPay(ride, Boxes.Ride(ride)?.NeedSoul ?? 0) ? "not_acquired" : "insufficient_souls";
        return "unknown";
    }

    /// <summary>0x9001 CharGetOnRide_RQ {i32 ride} (0: the default ride): an owned ride is mounted and shown to others.</summary>
    async Task<List<byte[]>> GetOnRideAsync(int requested, long now, CancellationToken ct)
    {
        var replies = LeaveCombatIfTimedOut(now);
        if (inCombat)
        {
            LogMountRefusal("in_combat", requested, contentsUnlocked: rideContentsUnlocked);
            return [.. replies, RidePackets.GetOnReply(playerKey, 1, requested)];
        }
        if (resources is null || dead || !SubzoneAllowsRideNow())
        {
            LogMountRefusal(resources is null || dead ? "dead_or_no_resources" : "subzone_forbidden", requested, contentsUnlocked: rideContentsUnlocked);
            return [RidePackets.GetOnReply(playerKey, 1, requested)];
        }
        var ride = requested != 0 ? requested : defaultRide != 0 ? defaultRide : Rides.FirstOrDefault();
        if (ride <= 0)
        {
            LogMountRefusal("no_ride", requested, contentsUnlocked: rideContentsUnlocked);
            return [RidePackets.GetOnReply(playerKey, 1, requested)];
        }
        if (!OwnsRide(ride))
        {
            var acquired = await TryAutoAcquireRideRepliesAsync(ride, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ct);
            if (!OwnsRide(ride))
            {
                var souls = rides.TryGetValue(ride, out var e) ? e.SoulPoints : 0;
                LogMountRefusal(MountRefusalReason(ride), requested, ride, souls, rideContentsUnlocked);
                return [.. acquired, RidePackets.GetOnReply(playerKey, 1, requested)];
            }
            return [.. replies, .. acquired, .. MountAck(ride)];
        }
        if (!rideContentsUnlocked && OwnsAnyRide())
            return [.. replies, .. UnlockRideContentsIfNeeded(), .. MountAck(ride)];
        // Live client retries 0x9001 while WaitGetOnComplete; always re-ack (never toggle dismount on repeat).
        return [.. replies, .. MountAck(ride)];
    }

    /// <summary>0x9004 CharGetOffRide_RQ {bool by swap}.</summary>
    List<byte[]> GetOffRide(bool bySwap)
    {
        if (mountedRide is null) return [RidePackets.GetOffReply(playerKey, 1)];
        mountedRide = null;
        mountSummonUntilMs = 0;
        var off = RidePackets.GetOffNotice(playerKey, RidePackets.ByClient, bySwap);
        worldPlayer?.Map?.Broadcast(worldPlayer, [off]);
        worldPlayer?.Map?.UpdateVisibility(worldPlayer, refresh: true);
        if (WireContext.IsModern)
            return [RidePackets.GetOffReply(playerKey, RidePackets.OffSuccess, RidePackets.ByClient), .. RefreshStats()];
        return [RidePackets.GetOffReply(playerKey, 0), off, .. RefreshStats()];
    }

    /// <summary>The server takes the player off its ride (a cast, death): 0x9006 to the player and those nearby.</summary>
    List<byte[]> ForceDismount()
    {
        if (mountedRide is null) return [];
        mountedRide = null;
        mountSummonUntilMs = 0;
        var off = RidePackets.GetOffNotice(playerKey, RidePackets.ByServer);
        worldPlayer?.Map?.Broadcast(worldPlayer, [off]);
        worldPlayer?.Map?.UpdateVisibility(worldPlayer, refresh: true);
        return [off, .. RefreshStats()];
    }

    /// <summary>0x900a CharRideDefaultSet_RQ {i32 ride}: stored, answered 0x900b.</summary>
    async Task<List<byte[]>> SetDefaultRideAsync(int ride, CancellationToken ct)
    {
        if (Store is not { } store || CharacterId is not { } character || ride != 0 && !OwnsRide(ride))
            return [RidePackets.DefaultSetReply(playerKey, 1, ride)];
        var done = await Stored(async () => await store.SetDefaultRideAsync(character, ride, ct) ? [[]] : []);
        if (done.Count == 0) return [RidePackets.DefaultSetReply(playerKey, 1, ride)];
        defaultRide = ride;
        return [RidePackets.DefaultSetReply(playerKey, 0, ride), RidePackets.DefaultSetNotice(playerKey, 0, ride)];
    }

    /// <summary>What a player who starts seeing this one also needs: the ride it sits on.</summary>
    public IEnumerable<byte[]> AppearExtras()
    {
        if (mountedRide is not { } ride) return [];
        var (moveState, moveSubstate) = MountMoveAckFields();
        return [RidePackets.GetOnNotice(playerKey, ride, moveState, moveSubstate, isSprinting: sprinting && moving)];
    }

    // EIncreaseReason / EDecreaseReason (usmap).
    const byte IncreaseItemUse = 9, IncreaseOpenRewardBox = 31, DecreaseItemUse = 14, DecreaseOpenRewardBox = 37;
}
