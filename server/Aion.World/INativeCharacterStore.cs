using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aion.Application.Gameplay;
using Aion.Core.Characters;
using Aion.Protocol.Native;

namespace Aion.World;

/// <summary>
/// Stored characters of one authenticated game connection (account + world fixed by the
/// world session; nothing here accepts an account from the client). Port of the Python
/// PersistentCharacters/WorldStore pair, without the HTTP bridge.
/// </summary>
public interface INativeCharacterStore : IAsyncDisposable
{
    Guid AccountId { get; }
    int WorldId { get; }
    /// <summary>Purchased lobby slot extensions loaded for this connection (Login_RS / 0x3A16).</summary>
    Task<int> ExtendedCharacterSlotsAsync(CancellationToken ct);
    Task<IReadOnlyList<CharacterState>> LobbyAsync(CancellationToken ct);
    Task<CharacterState?> LoadWireAsync(int wireId, CancellationToken ct);
    /// <summary>Creates and returns the stored state; throws on a rejected name or request.</summary>
    Task<CharacterState> CreateAsync(CreatePlayer input, CancellationToken ct);
    Task<bool> RequestCharacterDeleteAsync(Guid character, DateTimeOffset at, CancellationToken ct) => Task.FromResult(false);
    Task<bool> CancelCharacterDeleteAsync(Guid character, CancellationToken ct) => Task.FromResult(false);
    /// <summary>Completes due deletions; the pending ones with their time.</summary>
    Task<IReadOnlyDictionary<Guid, DateTimeOffset>> CharacterDeletionsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyDictionary<Guid, DateTimeOffset>>(new Dictionary<Guid, DateTimeOffset>());
    Task<string> RenameCharacterAsync(Guid character, string name, CancellationToken ct) => Task.FromResult("invalid");
    /// <summary>Reassigns lobby slots for owned characters (wire dbid, slot); false when validation fails.</summary>
    Task<bool> SwapLobbySlotsAsync(IReadOnlyList<(long WireId, int Slot)> assignments, int slotCapacity, CancellationToken ct) => Task.FromResult(false);
    Task<GuildView?> GuildOfAsync(Guid character, CancellationToken ct) => Task.FromResult<GuildView?>(null);
    Task<IReadOnlyList<GuildView>> SearchGuildsAsync(string name, CancellationToken ct) => Task.FromResult<IReadOnlyList<GuildView>>([]);
    Task<string> CreateGuildAsync(Guid character, string name, int joinRule, string password, int emblem, string intro,
        IReadOnlyList<(Guid Item, long Revision, int Count)> costs, CancellationToken ct) => Task.FromResult("failed");
    Task<string> JoinGuildAsync(Guid character, long guild, string password, string comment, int maxMembers, CancellationToken ct) => Task.FromResult("none");
    Task<IReadOnlyList<GuildJoinRequestSent>> GuildJoinRequestsSentAsync(Guid character, CancellationToken ct) => Task.FromResult<IReadOnlyList<GuildJoinRequestSent>>([]);
    Task<IReadOnlyList<GuildJoinRequestRecv>> GuildJoinRequestsRecvAsync(Guid character, CancellationToken ct) => Task.FromResult<IReadOnlyList<GuildJoinRequestRecv>>([]);
    Task<string> ConfirmGuildJoinAsync(Guid character, string nickname, bool accept, int maxMembers, CancellationToken ct) => Task.FromResult("none");
    Task<string> CancelGuildJoinRequestAsync(Guid character, long guildId, CancellationToken ct) => Task.FromResult("none");
    Task<string> SetGuildNoticeAsync(Guid character, string notice, CancellationToken ct) => Task.FromResult("none");
    Task<string> SetGuildMemberGradeAsync(Guid character, string nickname, int grade, CancellationToken ct) => Task.FromResult("none");
    Task<string> SetGuildAuthorityAsync(Guid character, IReadOnlyList<(byte Grade, int Bits)> authority, CancellationToken ct) => Task.FromResult("none");
    Task<string> DelegateGuildMasterAsync(Guid character, string nickname, CancellationToken ct) => Task.FromResult("none");
    Task<(string Result, int Today, int Yesterday, bool CanToday, bool CanReward)> GuildAttendanceInfoAsync(Guid character, CancellationToken ct) =>
        Task.FromResult(("none", 0, 0, false, false));
    Task<string> MarkGuildAttendanceAsync(Guid character, CancellationToken ct) => Task.FromResult("none");
    Task<(string Result, int YesterdayCount)> TakeGuildAttendanceRewardAsync(Guid character, CancellationToken ct) => Task.FromResult(("none", 0));
    Task<(string Result, long Revision, int ExtensionCount, IReadOnlyList<GuildStorageItem> Items)> GuildStorageInfoAsync(Guid character, CancellationToken ct) =>
        Task.FromResult(("none", 0L, 0, (IReadOnlyList<GuildStorageItem>)[]));
    Task<string> StoreGuildStorageAsync(Guid character, IReadOnlyList<(Guid Item, long Revision, int Count)> items, CancellationToken ct) => Task.FromResult("none");
    Task<string> TakeGuildStorageAsync(Guid character, IReadOnlyList<(long ItemKey, int Count)> items, CancellationToken ct) => Task.FromResult("none");
    Task<(string Result, long LastHistoryMs, IReadOnlyList<GuildStorageHistoryRow> Rows)> GuildStorageHistoryAsync(Guid character, long afterMs, CancellationToken ct) =>
        Task.FromResult(("none", 0L, (IReadOnlyList<GuildStorageHistoryRow>)[]));
    Task<(string Result, long LastSortMs)> SortGuildStorageAsync(Guid character, CancellationToken ct) => Task.FromResult(("none", 0L));
    Task<(string Result, int ExtensionCount)> ExtendGuildStorageAsync(Guid character, int expectedExtension, CancellationToken ct) => Task.FromResult(("none", 0));
    Task<(string Result, IReadOnlyList<(int Type, long Amount)> Wallet)> DonateGuildWalletAsync(Guid character, long kina,
        IReadOnlyList<(Guid Item, long Revision, int Count)> costs, CancellationToken ct) => Task.FromResult(("none", (IReadOnlyList<(int, long)>)[]));
    Task<(string Result, IReadOnlyList<(int Type, long Amount)> Wallet)> WithdrawGuildWalletAsync(Guid character, long kina, CancellationToken ct) =>
        Task.FromResult(("none", (IReadOnlyList<(int, long)>)[]));
    Task<(string Result, long UnionId, string Name)> CreateGuildUnionAsync(Guid character, string name, int joinRule, string password, int emblem, string intro, CancellationToken ct) =>
        Task.FromResult(("none", 0L, ""));
    Task<(string Result, GuildUnionView? Union)> GuildUnionInfoAsync(Guid character, CancellationToken ct) => Task.FromResult(("none", (GuildUnionView?)null));
    Task<string> DisbandGuildUnionAsync(Guid character, CancellationToken ct) => Task.FromResult("none");
    Task<(string Result, int JoinResult)> JoinGuildUnionAsync(Guid character, long unionId, string password, CancellationToken ct) => Task.FromResult(("none", 0));
    Task<string> LeaveGuildUnionAsync(Guid character, CancellationToken ct) => Task.FromResult("none");
    Task<string> RequestGuildRelationAsync(Guid character, int targetType, string targetName, int serverId, int relation, CancellationToken ct) => Task.FromResult("none");
    Task<string> ConfirmGuildRelationAsync(Guid character, int targetType, string targetName, int serverId, bool accept, CancellationToken ct) => Task.FromResult("none");
    Task<string> CancelGuildRelationAsync(Guid character, int targetType, string targetName, int serverId, CancellationToken ct) => Task.FromResult("none");
    Task<string> GrantGuildAgitDecoAsync(Guid character, Guid item, long revision, int templateId, CancellationToken ct) => Task.FromResult("none");
    Task<string> LeaveGuildAsync(Guid character, CancellationToken ct) => Task.FromResult("none");
    Task<string> KickGuildMemberAsync(Guid character, string nickname, CancellationToken ct) => Task.FromResult("none");
    Task<string> DisbandGuildAsync(Guid character, CancellationToken ct) => Task.FromResult("none");
    Task<(string Result, int Remain, int? NewGuildLevel)> DonateGuildAsync(Guid character, int donationLevel,
        IReadOnlyList<(Guid Item, long Revision, int Count)> costs, CancellationToken ct) =>
        Task.FromResult<(string, int, int?)>(("none", 0, null));
    Task<int> GuildDonationRemainAsync(Guid character, CancellationToken ct) => Task.FromResult(0);
    Task<(string Result, int AgitId, long EndMs)> ContractGuildAgitAsync(Guid character, int agitId,
        IReadOnlyList<(Guid Item, long Revision, int Count)> costs, long nowMs, CancellationToken ct) => Task.FromResult(("none", 0, 0L));
    Task<string> EquipGuildAgitDecoAsync(Guid character, int decoId, int slotId, CancellationToken ct) => Task.FromResult("none");
    Task<string> UnequipGuildAgitDecoAsync(Guid character, int decoId, CancellationToken ct) => Task.FromResult("none");
    Task<IReadOnlyDictionary<Guid, DateTimeOffset>> LastRenamesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyDictionary<Guid, DateTimeOffset>>(new Dictionary<Guid, DateTimeOffset>());
    Task<IReadOnlyList<(int Target, int GoodsId, string Period, int Count)>> ShopPurchasesAsync(Guid character, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<(int, int, string, int)>>([]);
    Task<bool> ShopBuyAsync(Guid character, IReadOnlyList<(Guid Item, long Revision, int Count)> costs, IReadOnlyList<(int TemplateId, long Count)> goods,
        IReadOnlyList<(int Target, int GoodsId, string Period, int Count, int Limit)> limits, CancellationToken ct) => Task.FromResult(false);
    /// <summary>A shop purchase with its ledger lines (game.shop_orders, written in the purchase's transaction).</summary>
    Task<bool> ShopBuyAsync(Guid character, IReadOnlyList<(Guid Item, long Revision, int Count)> costs, IReadOnlyList<(int TemplateId, long Count)> goods,
        IReadOnlyList<(int Target, int GoodsId, string Period, int Count, int Limit)> limits, IReadOnlyList<ShopOrderLine> orders, CancellationToken ct,
        Aion.Application.Gameplay.QunaRequest? qunaSpend = null, Aion.Application.Gameplay.ShopBuyContext? context = null) =>
        qunaSpend is null && context is null ? ShopBuyAsync(character, costs, goods, limits, ct) : Task.FromResult(false);
    Task<string> ResolveShopPurchaseRequestIdAsync(string fingerprint, long nowMs, CancellationToken ct) =>
        Task.FromResult(Aion.Application.Gameplay.ShopPurchaseRequest.Allocate(fingerprint, nowMs, null, null, null));
    Task<StoredMembership?> MembershipAsync(CancellationToken ct) => Task.FromResult<StoredMembership?>(null);
    Task<bool> SaveMembershipAsync(StoredMembership membership, CancellationToken ct) => Task.FromResult(false);
    Task<IReadOnlyList<(int Target, int RecipeId, string Period, int Count)>> ConversionCountsAsync(Guid character, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<(int, int, string, int)>>([]);
    Task<bool> ConversionAsync(Guid character, IReadOnlyList<(Guid Item, long Revision, int Count)> costs, IReadOnlyList<(int TemplateId, long Count)> goods,
        IReadOnlyList<(int Target, int RecipeId, string Period, int Count, int Limit)> limits, CancellationToken ct) => Task.FromResult(false);
    /// <summary>The character's Black Cloud Merchants lists (wire category, revision, JSON; migration 131).</summary>
    Task<IReadOnlyList<(int Category, long Revision, string State)>> RandomShopOffersAsync(Guid character, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<(int, long, string)>>([]);
    /// <summary>Stores a Black Cloud Merchants list over the revision it was read at (0: none yet), all or nothing with the Kina
    /// stacks consumed and the items granted (IGameplayStore.RandomShopSaveAsync): "ok", "stale" or "failed".</summary>
    Task<string> RandomShopSaveAsync(Guid character, int category, long revision, string state, IReadOnlyList<(Guid Item, long Revision, int Count)> costs,
        IReadOnlyList<(int TemplateId, long Count)> goods, object? audit, CancellationToken ct) => Task.FromResult("failed");
    Task<bool> SellToMerchantAsync(Guid character, Guid item, long revision, int count, long kina, CancellationToken ct) => Task.FromResult(false);
    Task<IReadOnlyList<ItemState>> BuybackAsync(Guid character, CancellationToken ct) => Task.FromResult<IReadOnlyList<ItemState>>([]);
    Task<string> RestoreItemAsync(Guid character, Guid item, IReadOnlyList<(Guid Item, long Revision, int Count)> costs, CancellationToken ct) => Task.FromResult("failed");
    Task<bool> MoveBagItemAsync(Guid character, Guid item, long revision, int slot, CancellationToken ct) => Task.FromResult(false);
    Task<bool> MoveItemToContainerAsync(Guid character, Guid item, long revision, string location, int slot, CancellationToken ct) => Task.FromResult(false);
    Task<string> TransferContainerItemsAsync(Guid character, string fromLocation, string toLocation,
        IReadOnlyList<(long WireKey, long Count)> transfers, int maxDestinationSlots, CancellationToken ct) => Task.FromResult("none");
    Task<IReadOnlyList<PostRecord>> PostsAsync(Guid character, CancellationToken ct) => Task.FromResult<IReadOnlyList<PostRecord>>([]);
    Task<PostRecord?> SendPostAsync(Guid toCharacter, int dataId, string parameters, IReadOnlyList<(int TemplateId, long Count)> attachments, int tab, CancellationToken ct) => Task.FromResult<PostRecord?>(null);
    Task<bool> MarkPostsAsync(Guid character, IReadOnlyList<long> ids, bool delete, CancellationToken ct) => Task.FromResult(false);
    Task<bool> TakePostAsync(Guid character, long id, CancellationToken ct) => Task.FromResult(false);
    Task<IReadOnlyList<PushRewardRecord>> PushRewardsAsync(Guid character, long nowMs, CancellationToken ct) => Task.FromResult<IReadOnlyList<PushRewardRecord>>([]);
    Task<PushRewardRecord?> AddPushRewardAsync(byte type, string sender, string title, string body, int itemTemplateId, long itemCount, long expireMs, CancellationToken ct) =>
        Task.FromResult<PushRewardRecord?>(null);
    Task<PushRewardRecord?> TakePushRewardAsync(Guid character, byte type, int id, byte targetSequence, CancellationToken ct) => Task.FromResult<PushRewardRecord?>(null);
    Task<PostRecord?> SendPlayerPostAsync(Guid fromCharacter, Guid toCharacter, int dataId, string parameters, IReadOnlyList<(int TemplateId, long Count)> attachments,
        long codKina, long mailFeeKina, CancellationToken ct) => Task.FromResult<PostRecord?>(null);
    Task<TradeSummaryRecord> TradeSummaryAsync(Guid character, int tradeServerId, CancellationToken ct) =>
        Task.FromResult(new TradeSummaryRecord(0, 0, 0));
    Task<(string Result, TradeListingRecord? Listing)> TradeListItemAsync(Guid character, long itemWireKey, long count, long priceKina, int tradeServerId, long nowMs,
        CancellationToken ct) => Task.FromResult<(string, TradeListingRecord?)>(("unsupported", null));
    Task<(string Result, long DeliveryId)> TradePurchaseAsync(Guid buyerCharacter, long saleId, int templateId, long count, int tradeServerId, CancellationToken ct) =>
        Task.FromResult<(string, long)>(("unsupported", 0L));
    Task<(string Result, TradeListingRecord? Listing)> TradeCancelListingAsync(Guid character, long saleId, int templateId, long count, int tradeServerId,
        CancellationToken ct) => Task.FromResult<(string, TradeListingRecord?)>(("unsupported", null));
    Task<IReadOnlyList<TradeDeliveryRecord>> TradeDeliveriesAsync(Guid character, CancellationToken ct) => Task.FromResult<IReadOnlyList<TradeDeliveryRecord>>([]);
    Task<bool> TradeCompleteDeliveryAsync(Guid character, long deliveryId, int tradeServerId, CancellationToken ct) => Task.FromResult(false);
    Task<Guid?> CharacterByNameAsync(string name, CancellationToken ct) => Task.FromResult<Guid?>(null);
    Task<int?> CharacterWorldIdAsync(Guid characterId, CancellationToken ct) => Task.FromResult<int?>(null);
    Task<IReadOnlyList<CollectionRecord>> CollectionsAsync(Guid character, CancellationToken ct) => Task.FromResult<IReadOnlyList<CollectionRecord>>([]);
    Task<DaevanionProgress?> DaevanionAsync(Guid character, CancellationToken ct) => Task.FromResult<DaevanionProgress?>(null);
    Task<bool> SaveDaevanionAsync(Guid character, DaevanionProgress progress, CancellationToken ct) => Task.FromResult(false);
    Task<IReadOnlyList<BossChallengeRecord>> BossChallengesAsync(Guid character, CancellationToken ct) => Task.FromResult<IReadOnlyList<BossChallengeRecord>>([]);
    Task<bool> SaveBossChallengeAsync(Guid character, BossChallengeRecord record, CancellationToken ct) => Task.FromResult(false);
    Task<IReadOnlyList<ContentTicketRecord>> ContentTicketsAsync(Guid character, CancellationToken ct) => Task.FromResult<IReadOnlyList<ContentTicketRecord>>([]);
    Task<bool> SaveContentTicketAsync(Guid character, ContentTicketRecord record, CancellationToken ct) => Task.FromResult(false);
    Task<IReadOnlyList<(int TicketId, string Period, int Count)>> ExpeditionTicketsAsync(Guid character, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<(int, string, int)>>([]);
    Task<bool> SaveExpeditionTicketsAsync(Guid character, IReadOnlyList<(int TicketId, string Period, int Count)> rows, CancellationToken ct) =>
        Task.FromResult(false);
    Task<AbyssRecord?> AbyssAsync(Guid character, CancellationToken ct) => Task.FromResult<AbyssRecord?>(null);
    Task<bool> SaveAbyssAsync(Guid character, AbyssRecord record, CancellationToken ct) => Task.FromResult(false);
    Task AddPendingSiegeApForGuildAsync(long guildId, int ap, IReadOnlyList<Guid> onlineCharacterIds, CancellationToken ct) => Task.CompletedTask;
    Task<AirspaceWorldRecord> AirspaceWorldAsync(CancellationToken ct) => Task.FromResult(new AirspaceWorldRecord([], []));
    Task SaveAirspaceWorldAsync(AirspaceWorldRecord record, CancellationToken ct) => Task.CompletedTask;
    Task<WorldResetCursorRecord> ResetCursorsAsync(CancellationToken ct) => Task.FromResult(new WorldResetCursorRecord(0, 0));
    Task SaveResetCursorsAsync(WorldResetCursorRecord record, CancellationToken ct) => Task.CompletedTask;
    Task ApplyDailyLegionResetsAsync(DateTime gameDayUtc, CancellationToken ct) => Task.CompletedTask;
    Task ApplyWeeklyLegionResetsAsync(long weeklyBoundaryMs, CancellationToken ct) => Task.CompletedTask;
    Task<IReadOnlyList<RewardLimitRecord>> RewardLimitsAsync(Guid character, CancellationToken ct) => Task.FromResult<IReadOnlyList<RewardLimitRecord>>([]);
    Task<bool> SaveRewardLimitsAsync(Guid character, IReadOnlyList<RewardLimitRecord> rows, CancellationToken ct) => Task.FromResult(false);
    Task<IReadOnlyList<BattlePassWeeklyRecord>> BattlePassWeeklyAsync(Guid character, CancellationToken ct) => Task.FromResult<IReadOnlyList<BattlePassWeeklyRecord>>([]);
    Task<bool> SaveBattlePassWeeklyAsync(Guid character, IReadOnlyList<BattlePassWeeklyRecord> rows, CancellationToken ct) => Task.FromResult(false);
    Task<IReadOnlyList<DungeonCooltimeRecord>> DungeonCooltimesAsync(Guid character, CancellationToken ct) => Task.FromResult<IReadOnlyList<DungeonCooltimeRecord>>([]);
    Task<bool> SaveDungeonCooltimesAsync(Guid character, IReadOnlyList<DungeonCooltimeRecord> rows, CancellationToken ct) => Task.FromResult(false);
    Task<IReadOnlyList<SkillPartRecord>> SkillPartsAsync(Guid character, CancellationToken ct) => Task.FromResult<IReadOnlyList<SkillPartRecord>>([]);
    Task<bool> ReplaceSkillPartsAsync(Guid character, int skillId, IReadOnlyList<SkillPartRecord> expected, IReadOnlyList<SkillPartRecord> parts, CancellationToken ct) =>
        Task.FromResult(false);
    // Season rankings (migrations 129, 130): IGameplayStore's calls for this connection's account. The defaults keep nothing.
    Task<IReadOnlyList<SeasonRankingRow>> SeasonRankingAsync(int contentsType, int season, int limit, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<SeasonRankingRow>>([]);
    Task<IReadOnlyList<SeasonPointRow>> SeasonPointsAsync(Guid character, int season, CancellationToken ct) => Task.FromResult<IReadOnlyList<SeasonPointRow>>([]);
    Task<bool> SaveSeasonPointsAsync(Guid character, SeasonPointRow row, CancellationToken ct) => Task.FromResult(false);
    Task<IReadOnlyList<SeasonResultRow>> SeasonResultsAsync(int season, int contentsType, Guid? character, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<SeasonResultRow>>([]);
    Task<int> SaveSeasonResultsAsync(IReadOnlyList<SeasonResultRow> rows, CancellationToken ct) => Task.FromResult(0);
    Task<bool> TakeSeasonRewardAsync(Guid character, int season, int contentsType, CancellationToken ct) => Task.FromResult(false);
    Task<IReadOnlyList<(Guid Character, PostRecord Post)>?> SettleWeeklyRankingAsync(int contentsType, int season, DateTimeOffset weekEnd, IReadOnlyList<WeeklyRewardMail> mails,
        TimeSpan valid, CancellationToken ct) => Task.FromResult<IReadOnlyList<(Guid, PostRecord)>?>(null);
    Task<bool> SaveCollectionAsync(Guid character, int collectionId, int listId, int registered, bool rewarded, CancellationToken ct) => Task.FromResult(false);
    Task<IReadOnlyList<AchievementRecord>> AchievementsAsync(Guid character, CancellationToken ct) => Task.FromResult<IReadOnlyList<AchievementRecord>>([]);
    Task<IReadOnlyList<(int Group, int Step)>> GroupRewardsTakenAsync(Guid character, CancellationToken ct) => Task.FromResult<IReadOnlyList<(int, int)>>([]);
    Task<bool> SaveAchievementsAsync(Guid character, IReadOnlyList<AchievementRecord> records, CancellationToken ct) => Task.FromResult(false);
    Task<bool> TakeAchievementRewardAsync(Guid character, int achievementId, int step, int progressCount, IReadOnlyList<(int TemplateId, long Count)> items, CancellationToken ct) => Task.FromResult(false);
    Task<bool> TakeGroupRewardAsync(Guid character, int groupId, int step, IReadOnlyList<(int TemplateId, long Count)> items, CancellationToken ct) => Task.FromResult(false);
    Task<bool> SortBagAsync(Guid character, CancellationToken ct) => SortContainerAsync(character, "bag", ct);
    /// <summary>Sorts a container; in the bag the <paramref name="currencies"/> (Item.dat ItemType Currency) keep no slot.</summary>
    Task<bool> SortContainerAsync(Guid character, string location, CancellationToken ct, IReadOnlyCollection<int>? currencies = null) => Task.FromResult(false);
    Task<IReadOnlyList<QuickSlotRecord>> QuickSlotsAsync(Guid character, CancellationToken ct) => Task.FromResult<IReadOnlyList<QuickSlotRecord>>([]);
    Task<bool> SaveQuickSlotAsync(Guid character, int number, QuickSlotRecord? slot, CancellationToken ct) => Task.FromResult(false);
    /// <summary>Per-character settings by name (emotes, seal stone, auto-use, presets), JSON values.</summary>
    Task<IReadOnlyDictionary<string, JsonElement>> CharacterSettingsAsync(Guid character, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<string, JsonElement>>(new Dictionary<string, JsonElement>());
    Task<bool> SaveCharacterSettingAsync(Guid character, string name, JsonElement value, CancellationToken ct) => Task.FromResult(false);
    /// <summary>Grants looted items.</summary>
    Task<bool> GrantLootAsync(Guid character, IReadOnlyList<(int TemplateId, long Count)> items, CancellationToken ct) => Task.FromResult(false);
    /// <summary>Stores level and experience (per level).</summary>
    Task<bool> SaveProgressAsync(Guid character, int level, long experience, CancellationToken ct) => Task.FromResult(false);
    /// <summary>Rides (pets/mounts) and the default ride; none by default.</summary>
    Task<RideCollection> RidesAsync(Guid character, CancellationToken ct) => Task.FromResult(new RideCollection(0, []));
    /// <summary>Uses up count of a bag stack and grants the rewards (reward box), atomically.</summary>
    Task<bool> ConsumeAndGrantAsync(Guid character, Guid item, long revision, int count, IReadOnlyList<(int TemplateId, long Count)> rewards, CancellationToken ct) =>
        Task.FromResult(false);
    /// <summary>Uses up one pet item: its ride is acquired, or gains a soul point when already owned.</summary>
    Task<RideRecord?> UseRideItemAsync(Guid character, Guid item, long revision, int rideId, CancellationToken ct) => Task.FromResult<RideRecord?>(null);
    Task<bool> SetDefaultRideAsync(Guid character, int rideId, CancellationToken ct) => Task.FromResult(false);
    /// <summary>Uses up one soul item; the ride gains soul points.</summary>
    Task<RideRecord?> AddRideSoulsAsync(Guid character, Guid item, long revision, int rideId, int souls, CancellationToken ct, int consumeItems = 1) => Task.FromResult<RideRecord?>(null);
    Task<RideRecord?> AcquireRideWithSoulsAsync(Guid character, int rideId, int cost, int crystalType, CancellationToken ct) => Task.FromResult<RideRecord?>(null);
    Task<RideRecord?> LevelUpRideAsync(Guid character, int rideId, int cost, int crystalType, int maxLevel, CancellationToken ct) => Task.FromResult<RideRecord?>(null);
    /// <summary>Uses up one crystal item; the new crystal amount.</summary>
    Task<int?> AddRideCrystalsAsync(Guid character, Guid item, long revision, int crystalType, int count, CancellationToken ct, int consumeItems = 1) => Task.FromResult<int?>(null);
    /// <summary>Stores a creature board, paying crystals and Kina atomically.</summary>
    Task<bool> SaveCreatureBoardAsync(Guid character, CreatureBoardRecord board, IReadOnlyDictionary<int, int> crystalCost,
        (Guid Item, long Revision, long Count)? kina, CancellationToken ct) => Task.FromResult(false);
    /// <summary>Soul points of rides become crystals of each ride's type.</summary>
    Task<bool> CrystallizeAsync(Guid character, IReadOnlyList<(int RideId, int Points, int CrystalType)> targets, CancellationToken ct) => Task.FromResult(false);
    /// <summary>Uses up count of a bag stack (an item used for its effect).</summary>
    Task<bool> ConsumeItemAsync(Guid character, Guid item, long revision, int count, CancellationToken ct) => Task.FromResult(false);
    /// <summary>Whether a character already uses this name (the name check answers "taken").</summary>
    Task<bool> NameTakenAsync(string name, CancellationToken ct) => Task.FromResult(false);
    Task<CharacterState?> RecordLoginAsync(CharacterState state, long nowMs, CancellationToken ct) =>
        Task.FromResult<CharacterState?>(state with { LastLoginUnixMs = nowMs });
    Task<CharacterState?> RecordLogoutAsync(CharacterState state, long nowMs, CancellationToken ct) =>
        Task.FromResult<CharacterState?>(state with { LastLogoutUnixMs = nowMs });
    /// <summary>
    /// Replaces only the location (map and position, saved together so a teleport to another map
    /// does not store its coordinates under the old map), revision-checked; on a stale revision
    /// reloads once and keeps other edits.
    /// </summary>
    Task<CharacterState> SavePositionAsync(CharacterState state, int mapId, Vector3d position, CancellationToken ct);
    /// <summary>The field map and spot the player entered their instance or quest dungeon from; null clears it.</summary>
    Task<CharacterState> SaveInstanceReturnAsync(CharacterState state, int? mapId, Vector3d? position, CancellationToken ct);
    /// <summary>The character's stored items (bag, equipment, storage).</summary>
    Task<IReadOnlyList<ItemState>> InventoryAsync(Guid character, CancellationToken ct);
    Task<ContainerSlotExtendCounts> ContainerSlotExtendsAsync(Guid character, CancellationToken ct) => Task.FromResult(ContainerSlotExtendCounts.Zero);
    Task<(string Result, ContainerSlotExtendCounts Counts)> ExtendInventoryByGoldAsync(Guid character, int costIdx, CancellationToken ct) =>
        Task.FromResult(("none", ContainerSlotExtendCounts.Zero));
    Task<(string Result, ContainerSlotExtendCounts Counts)> ExtendStorageByGoldAsync(Guid character, int costIdx, CancellationToken ct) =>
        Task.FromResult(("none", ContainerSlotExtendCounts.Zero));
    Task<(string Result, ContainerSlotExtendCounts Counts)> ExtendCharacterStorageByGoldAsync(Guid character, int costIdx, CancellationToken ct) =>
        Task.FromResult(("none", ContainerSlotExtendCounts.Zero));
    /// <summary>One voucher (bag item at its revision) opens one row of EItemContainerType 1, 2 or 15: "ok", "none", "count", "item".</summary>
    Task<(string Result, ContainerSlotExtendCounts Counts)> ExtendContainerByItemAsync(Guid character, int container, Guid voucher, long revision, int maxExtensions, CancellationToken ct) =>
        Task.FromResult(("none", ContainerSlotExtendCounts.Zero));
    /// <summary>The account's Quna wallet in the realm (server/DATABASES.md); null without one (Quna then cannot be spent).</summary>
    Aion.Application.Gameplay.IQunaWallet? QunaWallet => null;
    /// <summary>The account's Mileage wallet (migration 137); null without one.</summary>
    Aion.Application.Gameplay.IMileageWallet? MileageWallet => null;
    /// <summary>
    /// Moves a Quna item stack in this character's bag into the account wallet: credited ("stack:&lt;instance&gt;", reason
    /// grant) and deleted in one transaction. Null when this store cannot (the stack then stays an item).
    /// </summary>
    Task<Aion.Application.Gameplay.QunaResult?> AbsorbQunaStackAsync(Guid character, Guid instance, CancellationToken ct) =>
        Task.FromResult<Aion.Application.Gameplay.QunaResult?>(null);
    /// <summary>Equips a stored item in an equipment slot (null: back to the bag); false when the rules refuse it.</summary>
    Task<bool> MoveItemAsync(Guid character, Guid item, long revision, int? equipmentSlot, CancellationToken ct);
    Task<IReadOnlyList<SocialRelation>> SocialAsync(Guid character, CancellationToken ct);
    Task<(string Result, SocialRelation? Target)> FriendRequestAsync(Guid character, string targetName, CancellationToken ct);
    Task<bool> FriendRespondAsync(Guid character, Guid from, bool accept, CancellationToken ct);
    Task<bool> FriendCancelAsync(Guid character, Guid to, CancellationToken ct);
    Task<bool> FriendDeleteAsync(Guid character, Guid friend, CancellationToken ct);
    Task<bool> FriendMemoAsync(Guid character, Guid friend, string memo, CancellationToken ct);
    Task<SocialRelation?> BlockAsync(Guid character, string targetName, CancellationToken ct);
    Task<bool> UnblockAsync(Guid character, Guid blocked, CancellationToken ct);
    Task<bool> SocialBlockedAsync(Guid character, Guid other, CancellationToken ct) => Task.FromResult(false);
    /// <summary>Player trade with another session's character (both stores validated); all or nothing.</summary>
    Task<bool> ExchangeAsync(Guid character, IReadOnlyList<(Guid Item, long Count)> gives, INativeCharacterStore otherStore, Guid other,
        IReadOnlyList<(Guid Item, long Count)> receives, long givesKina = 0, long receivesKina = 0, CancellationToken ct = default);
    Task<IReadOnlyList<int>> MapFogAsync(Guid character, CancellationToken ct);
    /// <summary>Uncovers world-map fog groups; the ones that were new.</summary>
    Task<IReadOnlyList<int>> OpenMapFogAsync(Guid character, IReadOnlyList<int> groups, CancellationToken ct);
    /// <summary>Kibelisks (TeleportArtifact ids) the character has bound to.</summary>
    Task<IReadOnlyList<int>> TeleportArtifactsAsync(Guid character, CancellationToken ct);
    /// <summary>Records a bound Kibelisk; false when it was already bound.</summary>
    Task<bool> EngraveTeleportArtifactAsync(Guid character, int artifactId, CancellationToken ct);
    /// <summary>The stored skills with their levels (skill levels bought with skill points).</summary>
    Task<IReadOnlyList<SkillState>> SkillsAsync(Guid character, CancellationToken ct) => Task.FromResult<IReadOnlyList<SkillState>>([]);
    Task<bool> SetSkillLevelAsync(Guid character, int skillId, int level, int purchased, CancellationToken ct) => Task.FromResult(false);
    /// <summary>Learned stigmas with their stigma levels (docs/STIGMAS.md).</summary>
    Task<IReadOnlyList<StigmaState>> StigmasAsync(Guid character, CancellationToken ct) => Task.FromResult<IReadOnlyList<StigmaState>>([]);
    /// <summary>A stigma's level; 0 forgets it.</summary>
    Task<bool> SetStigmaAsync(Guid character, int skillId, int level, CancellationToken ct) => Task.FromResult(false);
    /// <summary>Bonus Stigma Shard points (items, shops, staff grants); 0 when none.</summary>
    Task<int> StigmaBonusShardsAsync(Guid character, CancellationToken ct) => Task.FromResult(0);
    /// <summary>Adds bonus shards (amount &gt; 0) and returns the new total, or null when the write fails.</summary>
    Task<int?> AddStigmaBonusShardsAsync(Guid character, int amount, CancellationToken ct) => Task.FromResult<int?>(null);
    /// <summary>Bonus skill points from items; 0 when none.</summary>
    Task<int> SkillBonusPointsAsync(Guid character, CancellationToken ct) => Task.FromResult(0);
    /// <summary>Adds bonus skill points (amount &gt; 0) and returns the new total, or null when the write fails.</summary>
    Task<int?> AddSkillBonusPointsAsync(Guid character, int amount, CancellationToken ct) => Task.FromResult<int?>(null);
    /// <summary>Forgets the listed stigmas and deducts Kinah in one step (0 Kinah = no charge). False leaves both unchanged.</summary>
    Task<bool> SpendKinahAndForgetStigmasAsync(Guid character, long kinah, IReadOnlyList<int> skillIds, CancellationToken ct) => Task.FromResult(false);
    /// <summary>Titles, skins and masteries (read at character selection).</summary>
    Task<CharacterExtras> ExtrasAsync(Guid character, CancellationToken ct) => Task.FromResult(CharacterExtras.None);
    Task<bool> GrantTitleAsync(Guid character, int titleId, CancellationToken ct) => Task.FromResult(false);
    /// <summary>A wing registered (GetWing item); false when already owned or not stored.</summary>
    Task<bool> GrantWingAsync(Guid character, int wingId, CancellationToken ct) => Task.FromResult(false);
    Task<bool> SetTitleAsync(Guid character, int category, int titleId, CancellationToken ct) => Task.FromResult(false);
    Task<bool> GrantSkinsAsync(Guid character, IReadOnlyList<int> skins, CancellationToken ct) => Task.FromResult(false);
    Task<bool> SkinExtractAsync(Guid character, Guid item, long revision, IReadOnlyList<(Guid Item, long Revision, int Count)> costs, int skinId, int extractionUsed,
        CancellationToken ct) => Task.FromResult(false);
    Task<bool> SetSkinEquipsAsync(Guid character, IReadOnlyDictionary<int, int> equips, CancellationToken ct) => Task.FromResult(false);
    Task<bool> SaveMasteryAsync(Guid character, string kind, int category, int level, long exp, CancellationToken ct) => Task.FromResult(false);
    /// <summary>Stores a soul bind (bind count and, when given, the bound stats {EStat, value}) on an owned item.</summary>
    Task<bool> SoulBindItemAsync(Guid character, Guid item, byte count, CancellationToken ct, IReadOnlyList<(int Type, int Value)>? stats = null);
    Task<bool> EnchantItemAsync(Guid character, Guid item, long revision, IReadOnlyList<(Guid Item, long Revision, int Count)> costs, int level, int bonus,
        CancellationToken ct) => Task.FromResult(false);
    Task<bool> ExceedEnchantItemAsync(Guid character, Guid item, long revision, IReadOnlyList<(Guid Item, long Revision, int Count)> costs, int surpassLevel, int surpassBonus,
        CancellationToken ct) => Task.FromResult(false);
    Task<bool> SocketGodstoneAsync(Guid character, Guid equip, long equipRevision, Guid material, long materialRevision, IReadOnlyList<int> godstones,
        CancellationToken ct) => Task.FromResult(false);
    Task<IReadOnlyDictionary<int, int>> GodstoneCollectionAsync(Guid character, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<int, int>>(new Dictionary<int, int>());
    Task<bool> UpsertGodstoneCollectionAsync(Guid character, IReadOnlyList<(int GodstoneId, int Delta)> updates, CancellationToken ct) =>
        Task.FromResult(false);
    Task<bool> CombineGodstonesAsync(Guid character, IReadOnlyDictionary<int, int> materials, int rewardId, CancellationToken ct) =>
        Task.FromResult(false);
    Task<bool> ImprintItemAsync(Guid character, Guid item, long revision, IReadOnlyList<(Guid Item, long Revision, int Count)> costs,
        IReadOnlyList<MagicStoneSlot> slots, CancellationToken ct) => Task.FromResult(false);
    Task<IReadOnlyList<QuestRecord>> QuestsAsync(Guid character, CancellationToken ct);
    /// <summary>Persisted env-object use receipts for the character (game.character_quest_environment_uses).</summary>
    Task<IReadOnlyList<QuestEnvironmentUseRecord>> QuestEnvironmentUsesAsync(Guid character, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<QuestEnvironmentUseRecord>>([]);
    Task<bool> SaveQuestEnvironmentUseAsync(Guid character, QuestEnvironmentUseRecord use, CancellationToken ct) => Task.FromResult(false);
    Task<QuestRecord> SaveQuestAsync(Guid character, QuestRecord quest, CancellationToken ct);
    Task<bool> RemoveQuestAsync(Guid character, string code, CancellationToken ct);
    /// <summary>Pays a Complete quest once (experience and items); the new experience, or null when nothing was paid.</summary>
    Task<long?> RewardQuestAsync(Guid character, string code, long experience, IReadOnlyList<(int TemplateId, long Count)> items, CancellationToken ct);
    /// <summary>The character's registered wings (Wing.dat ids).</summary>
    Task<IReadOnlyList<int>> WingsAsync(Guid character, CancellationToken ct);
    /// <summary>Enchant level per registered wing (missing = +0).</summary>
    Task<IReadOnlyDictionary<int, int>> WingEnchantsAsync(Guid character, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<int, int>>(new Dictionary<int, int>());
    /// <summary>The stored equipped wing (0 none / not stored).</summary>
    Task<int> EquippedWingAsync(Guid character, CancellationToken ct) => Task.FromResult(0);
    /// <summary>Stores the equipped wing (0 clears); false when not stored.</summary>
    Task<bool> SetEquippedWingAsync(Guid character, int wingId, CancellationToken ct) => Task.FromResult(false);
    /// <summary>The character's ascension by play (the HQ1101020 turn-in): the grade only rises. Stores without a record say yes.</summary>
    Task<bool> AscendAsync(Guid character, int grade, CancellationToken ct) => Task.FromResult(true);
    /// <summary>Persists rolled substats when still empty (legacy rows).</summary>
    Task<bool> SetRolledStatsAsync(Guid character, Guid item, long revision, JsonElement rolled, CancellationToken ct) => Task.FromResult(false);
}

public static class StoredCharacters
{
    public static Vector3d Position(CharacterState state)
    {
        var p = state.Progress.Position;
        var value = new Vector3d(p.GetProperty("x").GetDouble(), p.GetProperty("y").GetDouble(), p.GetProperty("z").GetDouble());
        return value.IsFinite ? value : throw new ArgumentException("Invalid saved position");
    }

    public static JsonElement PositionJson(Vector3d position) =>
        JsonSerializer.SerializeToElement(new { x = position.X, y = position.Y, z = position.Z });

    public static (int Map, Vector3d At)? InstanceReturn(CharacterState state)
    {
        var p = state.Progress;
        if (p.ReturnMap is not > 0 || p.ReturnX is not { } x || p.ReturnY is not { } y || p.ReturnZ is not { } z) return null;
        var at = new Vector3d(x, y, z);
        return at.IsFinite ? (p.ReturnMap.Value, at) : null;
    }

    public static CharacterProgress WithInstanceReturn(CharacterProgress progress, int? mapId, Vector3d? position) =>
        mapId is > 0 && position is { IsFinite: true } at
            ? progress with { ReturnMap = mapId, ReturnX = at.X, ReturnY = at.Y, ReturnZ = at.Z }
            : progress with { ReturnMap = null, ReturnX = null, ReturnY = null, ReturnZ = null };

    /// <summary>Name-based UUID (RFC 4122 version 5, SHA-1), as Python's uuid.uuid5.</summary>
    public static Guid Uuid5(Guid ns, string name)
    {
        var nsBytes = ns.ToByteArray(bigEndian: true);
        var hash = SHA1.HashData([.. nsBytes, .. Encoding.UTF8.GetBytes(name)]);
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[6] = (byte)(bytes[6] & 0x0F | 0x50);
        bytes[8] = (byte)(bytes[8] & 0x3F | 0x80);
        return new Guid(bytes, bigEndian: true);
    }
}
