using System.Collections.Concurrent;
using Aion.Protocol.Native;

namespace Aion.World;

/// <summary>
/// The world every game connection on this host shares (multiplayer): one <see cref="MapInstance"/>
/// per map with its NPCs, their AI and respawns, and the players in it. Game sessions run their message
/// handling and ticks under <see cref="Lock"/>: world work exclusively (one at a time, so world state and
/// other sessions may be touched directly), map work (movement, most ticks) shared together with the map's
/// own lock, so maps run in parallel and map work touches only its own map and players. Messages for
/// another player go to that player's <see cref="WorldPlayer.Outbox"/> (thread-safe), sent on its next tick.
/// </summary>
public sealed class SharedWorld(GameData data)
{
    /// <summary>Player entity keys: unique per host, clear of NPCs (2000+), the dummy (1000) and Kibelisks (900000+).</summary>
    public const int FirstPlayerKey = 100_000;
    /// <summary>Players see each other within this distance (cm), as NPCs stay active within NpcAi.ActiveRange.</summary>
    public const double VisibleRange = 8000;

    readonly Dictionary<long, MapInstance> maps = [];
    int lastKey;

    public WorldLock Lock { get; } = new();

    /// <summary>The server's daily gather counter (1,000 successful gathers per game day since Oct 28 2026).</summary>
    public GatherDailyLimiter GatherLimiter { get; } = new();
    public GameData Data => data;

    /// <summary>The custom NPCs this host places (the shared catalogue, refreshed by CustomNpcWorld).</summary>
    public CustomNpcDirectory CustomNpcs { get; } = new();

    /// <summary>Official field boss respawn timers (stored in game.field_bosses by FieldBossWorld).</summary>
    public FieldBossTimers FieldBossTimers { get; } = new(data);

    /// <summary>Unix ms now (tests set their own clock).</summary>
    public Func<long> Clock { get; set; } = () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public int AllocateKey() => FirstPlayerKey + Interlocked.Increment(ref lastKey);

    /// <summary>
    /// The shared instance of a map, or with <paramref name="instance"/> (the owner's key) a private copy of an instance
    /// layer (created with its MapData NPCs on first use). Call under the gate.
    /// </summary>
    public MapInstance Map(int mapId, int instance = 0)
    {
        var key = (long)instance << 32 | (uint)mapId;
        if (!maps.TryGetValue(key, out var map))
        {
            maps[key] = map = new MapInstance(mapId, Combat.MapTargets(data, mapId), new NpcAi(new Random(), data)) { Instance = instance };
            if (instance == 0) map.SyncCustomNpcs(CustomNpcs, data);
            if (instance == 0) map.SyncFieldBosses(FieldBossTimers, Clock());
            if (instance != 0 && MapEventTables.Embedded.DungeonOfMap(mapId) is { } room)
                Patch20261028.ScaleBossHp(map.Targets.Values, MapEventTables.Embedded.DungeonIdOfMap(mapId), room);
        }
        return map;
    }

    /// <summary>Drops a private copy nobody is in any more. Call under the gate.</summary>
    public void Drop(MapInstance map)
    {
        if (map.Instance != 0 && map.Players.Count == 0) maps.Remove((long)map.Instance << 32 | (uint)map.MapId);
    }

    public IEnumerable<MapInstance> Maps => maps.Values;

    /// <summary>The shared map if someone loaded it (staff tools do not create maps). Call under the lock held exclusively.</summary>
    public MapInstance? LoadedMap(int mapId) => maps.GetValueOrDefault((uint)mapId);

    double expRate = 1, dropRate = 1;
    /// <summary>Event boosts (scheduled events): multipliers for quest experience on this host.</summary>
    public double ExpRate { get => Volatile.Read(ref expRate); set => Volatile.Write(ref expRate, Math.Clamp(value, 0.1, 10)); }
    public double DropRate { get => Volatile.Read(ref dropRate); set => Volatile.Write(ref dropRate, Math.Clamp(value, 0.1, 10)); }

    /// <summary>Parties, invitations, trades and duels (use under the gate).</summary>
    public SocialState Social { get; } = new();

    /// <summary>The scheduled Abyss Rift Zone event: runs per group, their monsters on the map (docs/ABYSS-RIFT-ZONE.md).</summary>
    public AbyssRiftZoneEvents RiftZone { get; } = new();

    /// <summary>Fortress siege schedule, applications, live battle and ownership (AirspaceBattle).</summary>
    public AirspaceSiege Airspace { get; } = new();
    /// <summary>The season ranking lists, rebuilt every update period (GameSession.Ranking.cs).</summary>
    public SeasonRankingCache Rankings { get; } = new();

    /// <summary>Daily/weekly reset cursors and world-scoped rollover (legion attendance, weekly contribution).</summary>
    public ContentResetCoordinator Resets { get; } = new();
    public bool ResetsLoaded { get; set; }

    /// <summary>Every player in the world on this host (any map), by entity key. Use under the gate.</summary>
    public Dictionary<int, WorldPlayer> Online { get; } = [];

    public WorldPlayer? FindOnline(string name) =>
        Online.Values.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    public WorldPlayer? FindOnline(Guid character) => Online.Values.FirstOrDefault(p => p.CharacterId == character);

    /// <summary>Notifies every connected player that the push-reward list changed (0xe34a, no body).</summary>
    public void BroadcastPushRewardChanged()
    {
        var packet = GameSession.PushRewardChangedPacket();
        foreach (var player in Online.Values) player.Send([packet]);
    }
}

/// <summary>A player as the shared world knows it. Fields are read and written under the world gate; the outbox is thread-safe.</summary>
public sealed class WorldPlayer(GameSession session, int key)
{
    public GameSession Session { get; } = session;
    public int Key { get; } = key;
    /// <summary>The stored character (null on development logins) and its stored name.</summary>
    public Guid? CharacterId { get; set; }
    public string Name { get; set; } = "";
    public int Level { get; set; } = 1;
    public MapInstance? Map { get; internal set; }
    public Vector3d Position { get; set; }
    public double Heading { get; set; }
    /// <summary>Invisible GMs: not seen by other players, not targeted by NPCs.</summary>
    public bool Hidden { get; set; }
    /// <summary>The CharAppear (0x3645) other players receive for this one.</summary>
    public required Func<byte[]> Appear { get; init; }
    /// <summary>Keys of the other players this player currently sees.</summary>
    public HashSet<int> Seeing { get; } = [];
    /// <summary>Reverse AOI index: other players who currently see this player (updated under the map/world lock).</summary>
    internal HashSet<WorldPlayer> SeenBy { get; } = [];
    internal (int X, int Y)? GridCell { get; set; }
    Vector3d? visibilityAnchor;
    long visibilityAtMs;
    /// <summary>Refresh visibility after meaningful movement or once per second.</summary>
    public bool NeedsVisibilityRefresh(Vector3d at, long nowMs)
    {
        if (visibilityAnchor is not { } anchor || nowMs - visibilityAtMs >= 1000
            || (at.X - anchor.X) * (at.X - anchor.X) + (at.Y - anchor.Y) * (at.Y - anchor.Y) >= 2_000_000)
        {
            visibilityAnchor = at;
            visibilityAtMs = nowMs;
            return true;
        }
        return false;
    }

    /// <summary>Defaults of <see cref="MaxOutboxPackets"/> and <see cref="MaxOutboxBytes"/>; a limit of 0 or less falls back to them.</summary>
    public const int DefaultMaxOutboxPackets = 2048;
    public const long DefaultMaxOutboxBytes = 4L * 1024 * 1024;

    int queuedPackets;
    long queuedBytes;
    int outboxOverflowed;
    int droppedOutboxPackets;
    int maxOutboxPackets = DefaultMaxOutboxPackets;
    long maxOutboxBytes = DefaultMaxOutboxBytes;

    /// <summary>Queue limit in packets; 0 or less keeps <see cref="DefaultMaxOutboxPackets"/>.</summary>
    public int MaxOutboxPackets { get => maxOutboxPackets; set => maxOutboxPackets = value > 0 ? value : DefaultMaxOutboxPackets; }
    /// <summary>Queue limit in bytes; 0 or less keeps <see cref="DefaultMaxOutboxBytes"/>.</summary>
    public long MaxOutboxBytes { get => maxOutboxBytes; set => maxOutboxBytes = value > 0 ? value : DefaultMaxOutboxBytes; }
    /// <summary>
    /// Packets queued now. Counters are reserved atomically before <c>Outbox.Enqueue</c>, so they are an exact upper bound for cap enforcement.
    /// </summary>
    public int QueuedPackets => Volatile.Read(ref queuedPackets);
    /// <summary>Bytes queued now. Reserved atomically before <c>Outbox.Enqueue</c>, so they are an exact upper bound for the byte cap.</summary>
    public long QueuedBytes => Volatile.Read(ref queuedBytes);
    public bool OutboxOverflowed => Volatile.Read(ref outboxOverflowed) != 0;
    /// <summary>Movement relays shed under queue pressure instead of queued (see <see cref="TryEnqueueOutbox"/>).</summary>
    public int DroppedOutboxPackets => Volatile.Read(ref droppedOutboxPackets);
    public ConcurrentQueue<byte[]> Outbox { get; } = new();

    enum OutboxResult { Queued, Shed, Overflowed }

    /// <summary>
    /// Position relays (0x371b/0x371c/0x371d, player and NPC moves): a later snapshot or delta carries the position again,
    /// so one of them can be dropped under pressure. Stop, appear and disappear packets are never shed.
    /// </summary>
    static bool IsShedMovement(byte[] packet) => packet.Length >= 2 && (packet[0] | packet[1] << 8) is 0x371b or 0x371c or 0x371d;

    /// <summary>
    /// Past 75% of a limit, movement relays are shed; past the hard limit too. A non-droppable packet past the hard limit
    /// marks the connection for overflow (once, with the context logged); the queue is never closed for shed movement.
    /// </summary>
    OutboxResult TryEnqueueOutbox(byte[] packet)
    {
        if (Volatile.Read(ref outboxOverflowed) != 0) return OutboxResult.Overflowed;
        var limitPackets = maxOutboxPackets;
        var limitBytes = maxOutboxBytes;
        var nextPackets = Interlocked.Increment(ref queuedPackets);
        var nextBytes = Interlocked.Add(ref queuedBytes, packet.Length);
        var overHard = nextPackets > limitPackets || nextBytes > limitBytes;
        var overSoft = nextPackets > limitPackets * 3 / 4 || nextBytes > limitBytes * 3 / 4;
        if ((overHard || overSoft) && IsShedMovement(packet))
        {
            Interlocked.Decrement(ref queuedPackets);
            Interlocked.Add(ref queuedBytes, -packet.Length);
            Interlocked.Increment(ref droppedOutboxPackets);
            return OutboxResult.Shed;
        }
        if (overHard)
        {
            Interlocked.Decrement(ref queuedPackets);
            Interlocked.Add(ref queuedBytes, -packet.Length);
            if (Interlocked.Exchange(ref outboxOverflowed, 1) == 0)
            {
                Session.MarkOutboxOverflow(OverflowContext(packet, limitPackets, limitBytes));
                Session.WakeOutbox();
            }
            return OutboxResult.Overflowed;
        }
        Outbox.Enqueue(packet);
        return OutboxResult.Queued;
    }

    string OverflowContext(byte[] packet, int limitPackets, long limitBytes) =>
        $"player={Key} name={Name} queued_packets={QueuedPackets}/{limitPackets} queued_bytes={QueuedBytes}/{limitBytes} " +
        $"dropped_movement={DroppedOutboxPackets} opcode=0x{(packet.Length >= 2 ? packet[0] | packet[1] << 8 : 0):X4}";

    public bool TryDequeueOutbox(out byte[]? packet)
    {
        if (!Outbox.TryDequeue(out packet)) return false;
        Interlocked.Decrement(ref queuedPackets);
        Interlocked.Add(ref queuedBytes, -packet.Length);
        return true;
    }

    public void ClearOutbox()
    {
        while (TryDequeueOutbox(out _)) { }
        Volatile.Write(ref outboxOverflowed, 0);
    }

    /// <summary>Queues messages for this player and wakes its connection, so they go out now rather than at its next 50 ms tick.</summary>
    public void Send(byte[] packet) { if (TryEnqueueOutbox(packet) == OutboxResult.Queued) Session.WakeOutbox(); }
    public void Send(IEnumerable<byte[]> packets)
    {
        var any = false;
        foreach (var p in packets)
        {
            var result = TryEnqueueOutbox(p);
            if (result == OutboxResult.Queued) any = true;
            else if (result == OutboxResult.Overflowed) break;
        }
        if (any) Session.WakeOutbox();
    }
}

/// <summary>One map's shared state. Every member is used under the world lock held exclusively, or shared with <see cref="Lock"/>.</summary>
public sealed partial class MapInstance(int mapId, Dictionary<int, Target> targets, NpcAi ai)
{
    /// <summary>Map work (taken after the world lock in shared mode).</summary>
    public SemaphoreSlim Lock { get; } = new(1, 1);
    public int MapId { get; } = mapId;
    /// <summary>The owner's key for a private instance-layer copy; 0 for the shared map.</summary>
    public int Instance { get; init; }
    public Dictionary<int, Target> Targets { get; } = targets;
    public NpcAi Ai { get; } = ai;
    public Dictionary<int, long> RespawnAt { get; } = [];
    public Dictionary<int, WorldPlayer> Players { get; } = [];
    /// <summary>The next NPC AI tick (one per map, run by whichever session ticks first).</summary>
    public long AiTickAt { get; set; }
    public bool GeometryApplied { get; set; }
    /// <summary>A dungeon copy's shared run state (host, timer, clear, reward cube); null on the shared maps.</summary>
    public DungeonCopy? Dungeon { get; set; }
    /// <summary>Solo instance left briefly: map-event runs kept on the vacated copy until hold expires (re-entry reuse).</summary>
    internal List<MapEventRun>? DanglingMapEventRuns;
    internal int DanglingForPlayerKey;
    internal long VacatedAtMs;

    /// <summary>Spatial grid cell size (cm): matches <see cref="SharedWorld.VisibleRange"/> so a 3x3 neighborhood covers every visible player.</summary>
    public const double SpatialCellSize = SharedWorld.VisibleRange;
    const double VisibleRangeSq = SharedWorld.VisibleRange * SharedWorld.VisibleRange;
    readonly Dictionary<(int X, int Y), List<WorldPlayer>> spatialGrid = [];
    readonly List<int> staleKeysScratch = [];
    readonly List<WorldPlayer> staleViewersScratch = [];

    static (int X, int Y) CellOf(Vector3d pos) =>
        ((int)Math.Floor(pos.X / SpatialCellSize), (int)Math.Floor(pos.Y / SpatialCellSize));

    void UpdateSpatialCell(WorldPlayer player)
    {
        var next = CellOf(player.Position);
        if (player.GridCell == next) return;
        RemoveFromSpatialCell(player);
        if (!spatialGrid.TryGetValue(next, out var bucket)) spatialGrid[next] = bucket = [];
        bucket.Add(player);
        player.GridCell = next;
    }

    void RemoveFromSpatialCell(WorldPlayer player)
    {
        if (player.GridCell is not { } old) return;
        if (spatialGrid.TryGetValue(old, out var bucket))
        {
            bucket.Remove(player);
            if (bucket.Count == 0) spatialGrid.Remove(old);
        }
        player.GridCell = null;
    }

    /// <summary>Whether <paramref name="viewer"/> should see <paramref name="other"/> now.</summary>
    static bool Visible(WorldPlayer viewer, WorldPlayer other)
    {
        if (viewer == other || other.Hidden) return false;
        var dx = viewer.Position.X - other.Position.X;
        var dy = viewer.Position.Y - other.Position.Y;
        return dx * dx + dy * dy <= VisibleRangeSq;
    }

    public void Join(WorldPlayer player)
    {
        player.Map?.Leave(player);
        player.Map = this;
        Players[player.Key] = player;
        UpdateSpatialCell(player);
        UpdateVisibility(player);
    }

    /// <summary>Leaves the map: everyone who saw the player gets its CharDisappear.</summary>
    public void Leave(WorldPlayer player, byte reason = 1)
    {
        if (!Players.Remove(player.Key)) return;
        RemoveFromSpatialCell(player);
        foreach (var viewer in player.SeenBy)
        {
            if (viewer.Seeing.Remove(player.Key)) viewer.Send(PlayerPackets.CharDisappear(player.Key, reason));
        }
        foreach (var seenKey in player.Seeing)
        {
            if (Players.TryGetValue(seenKey, out var seen)) seen.SeenBy.Remove(player);
        }
        player.SeenBy.Clear();
        player.Seeing.Clear();
        player.Map = null;
    }

    /// <summary>
    /// Appear/disappear in both directions after the player moved, hid or changed looks
    /// (<paramref name="refresh"/>: resend its appearance to those who already see it).
    /// Queries only the 3x3 spatial grid neighborhood plus currently-linked players (to emit disappear on teleports).
    /// </summary>
    /// <remarks>
    /// Callers must hold <see cref="SharedWorld.Lock"/> (<see cref="WorldLock"/>) exclusively, or hold it shared together with
    /// this map's <see cref="Lock"/> exclusively, as <see cref="WorldTurn.EnterMapAsync"/> does. The spatial grid, the scratch
    /// lists and the <c>Seeing</c>/<c>SeenBy</c> sets are not safe for two calls on the same map at once.
    /// </remarks>
    public void UpdateVisibility(WorldPlayer player, bool refresh = false)
    {
        UpdateSpatialCell(player);
        var cell = player.GridCell!.Value;

        // 1. Check currently-seen players who may now be out of range (e.g. after teleport/fast move).
        if (player.Seeing.Count > 0)
        {
            staleKeysScratch.Clear();
            foreach (var seenKey in player.Seeing)
                if (!Players.TryGetValue(seenKey, out var seen) || !Visible(player, seen))
                    staleKeysScratch.Add(seenKey);
            foreach (var staleKey in staleKeysScratch)
            {
                player.Seeing.Remove(staleKey);
                if (Players.TryGetValue(staleKey, out var seen)) seen.SeenBy.Remove(player);
                player.Send(PlayerPackets.CharDisappear(staleKey));
            }
        }

        // 2. Check players who currently see us and may now be out of range (or we became hidden).
        if (player.SeenBy.Count > 0)
        {
            staleViewersScratch.Clear();
            foreach (var viewer in player.SeenBy)
                if (!Visible(viewer, player)) staleViewersScratch.Add(viewer);
            foreach (var viewer in staleViewersScratch)
            {
                player.SeenBy.Remove(viewer);
                if (viewer.Seeing.Remove(player.Key)) viewer.Send(PlayerPackets.CharDisappear(player.Key));
            }
        }

        // 3. Check 3x3 spatial neighborhood for newly visible players (and refresh existing viewers if requested).
        for (var dx = -1; dx <= 1; dx++)
        {
            for (var dy = -1; dy <= 1; dy++)
            {
                if (!spatialGrid.TryGetValue((cell.X + dx, cell.Y + dy), out var bucket)) continue;
                for (var i = 0; i < bucket.Count; i++)
                {
                    var other = bucket[i];
                    if (other == player) continue;
                    Pair(player, other, false);
                    Pair(other, player, refresh);
                }
            }
        }
    }

    static void Pair(WorldPlayer viewer, WorldPlayer other, bool refresh)
    {
        var should = Visible(viewer, other);
        var sees = viewer.Seeing.Contains(other.Key);
        if (should && (!sees || refresh))
        {
            viewer.Seeing.Add(other.Key);
            other.SeenBy.Add(viewer);
            viewer.Send(other.Appear());
            viewer.Send(other.Session.AppearExtras());   // e.g. the ride it sits on
        }
        else if (!should && sees)
        {
            viewer.Seeing.Remove(other.Key);
            other.SeenBy.Remove(viewer);
            viewer.Send(PlayerPackets.CharDisappear(other.Key));
        }
    }

    /// <summary>Messages about <paramref name="from"/> for every player who sees it (O(viewers) via SeenBy).</summary>
    public void Broadcast(WorldPlayer from, IEnumerable<byte[]> packets)
    {
        if (from.SeenBy.Count == 0) return;
        var list = packets as IReadOnlyCollection<byte[]> ?? packets.ToList();
        if (list.Count == 0) return;
        foreach (var other in from.SeenBy) other.Send(list);
    }

    /// <summary>Map-wide messages (NPCs) for every player except <paramref name="except"/>.</summary>
    public void BroadcastAll(IEnumerable<byte[]> packets, WorldPlayer? except = null)
    {
        var list = packets as IReadOnlyList<byte[]> ?? packets.ToList();
        if (list.Count == 0) return;
        // Each player gets the NPC messages about NPCs it sees (big maps stream NPCs by distance).
        foreach (var other in Players.Values)
            if (other != except) other.Send(other.Session.VisibleOrSelf(list));
    }

    /// <summary>Players the NPCs consider: in the map and not hidden.</summary>
    public List<(int Key, Vector3d Position)> NpcVictims() =>
        Players.Values.Where(p => !p.Hidden && !p.Session.Dead).Select(p => (p.Key, p.Position)).ToList();
}
