using Aion.Application.Gameplay;
using Aion.Core;
using Aion.Protocol.Native;
using Xunit;

namespace Aion.World.Tests;

/// <summary>
/// 2.0.13 gameplay wire fixes ported from gameplay/shared-fixes: unsolicited 0x383B on casts, item-use replies, per-drop
/// 0x561E, soul drop auto-use, Genus Insight, Divine Aura, Debilitating Mark, and the V213 NPC/Kibelisk streaming gates.
/// </summary>
[Collection(ProtocolWireCollection.Name)]
public sealed class V213GameplayWireFixesTests : IDisposable
{
    const long Now = 1_000_000;
    const int DivineAura = 17_150_000;
    const int DebilitatingMark = 17_080_000;
    const int SoulItem = 534_660_113;   // GetVehicleSoul for ride 1209 (crystal type 3)

    readonly ClientProtocolSettings previousProtocol;
    readonly WireVersion previousWire;

    public V213GameplayWireFixesTests()
    {
        previousProtocol = ClientProtocolRuntime.Current;
        previousWire = WireContext.Current;
        Pin(WireVersion.V213);
    }

    public void Dispose()
    {
        ClientProtocolRuntime.Initialize(previousProtocol);
        WireContext.Current = previousWire;
    }

    /// <summary>Pins the client protocol (which decides Uses2013GameWire) and the wire context together.</summary>
    static void Pin(WireVersion version)
    {
        ClientProtocolRuntime.Initialize(ClientProtocolSettings.Parse(version == WireVersion.V213 ? "2.0.13" : "2.0.9"));
        WireContext.Current = version;
    }

    static byte[] Cast(int skillId, int targetKey, Vector3d at) =>
        new PacketWriter().U16(0x3800).U16(16).I32(skillId).U8(2).Varint(targetKey).F32(0).Vec3(at).U8(9).ToArray();

    /// <summary>The entity key of a 0x3634 EnvObjSpawn (the varint after the opcode).</summary>
    static long EnvObjKeyOf(byte[] packet) => (long)new PacketReader(packet) { Offset = 2 }.Varint();

    /// <summary>The NpcAppear mask: the u16 after the opcode and the entity key varint. Bit 0x10 means _parent_key is present.</summary>
    static ushort NpcAppearMask(byte[] packet)
    {
        _ = NativeVarint.Read(packet, 2, out var at);
        return BitConverter.ToUInt16(packet, at);
    }

    [Fact]
    public async Task Real_cast_omits_unsolicited_0x383B_on_2_0_13_and_emits_it_on_2_0_9()
    {
        var (session, mob) = await SkillEffectTests.Setup("Cleric");
        session.LearnForTests(DivineAura);
        session.SetResource('M', session.Resource!.MpMax);
        var castAt = Now + 3_000;

        Pin(WireVersion.V213);
        var replies = await session.HandleAsync(Cast(DivineAura, session.PlayerKey, mob.Position), castAt);
        Assert.Contains(replies, p => GameSessionTestHelpers.Op(p) == 0x3801 && GameSession.CastResultCode(p) == 0);
        Assert.DoesNotContain(replies, p => GameSessionTestHelpers.Op(p) == 0x383B);

        Pin(WireVersion.V209);
        var (legacy, legacyMob) = await SkillEffectTests.Setup("Cleric");
        legacy.LearnForTests(DivineAura);
        legacy.SetResource('M', legacy.Resource!.MpMax);
        var legacyReplies = await legacy.HandleAsync(Cast(DivineAura, legacy.PlayerKey, legacyMob.Position), castAt);
        Assert.Contains(legacyReplies, p => GameSessionTestHelpers.Op(p) == 0x3801 && GameSession.CastResultCode(p) == 0);
        Assert.Contains(legacyReplies, p => GameSessionTestHelpers.Op(p) == 0x383B);
    }

    [Fact]
    public void Debilitating_mark_equal_ratio_rows_are_not_hold_charge()
    {
        var definition = GameData.Embedded.Skill(DebilitatingMark);
        Assert.NotNull(definition);
        Assert.False(GameSession.HasHoldChargeStagesForTests(definition!));
    }

    [Fact]
    public void Item_use_reply_is_u16_result_on_2_0_13_and_i32_on_2_0_9()
    {
        Pin(WireVersion.V213);
        var reply = RidePackets.ItemUseByItemIdReply(0, 100L, 200, 1);
        Assert.Equal(24, reply.Length);
        Assert.Equal(RidePackets.ItemUseSuccessWire, BitConverter.ToUInt16(reply, 2));

        Pin(WireVersion.V209);
        Assert.Equal(26, RidePackets.ItemUseByItemIdReply(0, 100L, 200, 1).Length);
    }

    [Fact]
    public void Drop_items_on_2_0_13_are_one_packet_per_drop_with_erace_all_owner()
    {
        var drops = new List<DropItem>
        {
            new(33026, Vector3d.Zero, Vector3d.Zero, 1001, 534_660_113, 1, 1, Now, 3),
            new(33027, Vector3d.Zero, Vector3d.Zero, 1002, 534_660_114, 1, 1, Now, 3),
        };

        Pin(WireVersion.V213);
        var packets = LootPackets.DropItemPackets(drops);
        Assert.Equal(2, packets.Count);
        foreach (var packet in packets)
        {
            Assert.Equal(LootPackets.DropNt, BitConverter.ToUInt16(packet, 0));
            Assert.Equal(67, packet.Length);
        }

        Pin(WireVersion.V209);
        Assert.Single(LootPackets.DropItemPackets(drops));
    }

    [Fact]
    public async Task Soul_drop_on_2_0_13_routes_through_auto_use_and_removes_with_decrease_38()
    {
        var store = new FakeCharacterStore(Guid.NewGuid());
        store.RideRows.Add(new RideRecord(1209, 3, 0, Owned: true));
        var session = await GameSessionTestHelpers.EnterWorldAsync(store, Now, level: 45);
        var pos = session.Position!.Value;
        const long dropUid = 99_001L;
        session.RegisterGroundDrop(new GameSession.GroundDrop(33026, dropUid, SoulItem, 1, pos, pos, Now + 60_000));

        Pin(WireVersion.V213);
        var lootRq = new PacketWriter().U16(LootPackets.LootRq).Varint(1).U64(dropUid).U8(1).ToArray();
        var replies = await session.HandleAsync(lootRq, Now + 100);

        var addIdx = replies.FindIndex(p => GameSessionTestHelpers.Op(p) == 0x561B);
        var lootRsIdx = replies.FindIndex(p => GameSessionTestHelpers.Op(p) == LootPackets.LootRs);
        Assert.True(addIdx >= 0 && addIdx < lootRsIdx, "the kAutoUseItem add (0x561B) precedes the loot reply (0x5621)");
        Assert.Equal(4, replies[addIdx][25]);     // EItemContainerType::kAutoUseItem
        Assert.DoesNotContain(replies, p => GameSessionTestHelpers.Op(p) == 0x5616);
        var removal = replies.Where(p => GameSessionTestHelpers.Op(p) == 0x561B).Last();
        Assert.Equal(2, removal[3]);              // EItemModificationType::Remove
        Assert.Equal(38, removal[^2]);            // EDecreaseReason::kAutoUseItem
    }

    [Fact]
    public async Task Divine_aura_zone_on_2_0_13_links_the_marker_to_the_caster_with_parent_key()
    {
        var (session, _) = await SkillEffectTests.Setup("Cleric");
        session.LearnForTests(DivineAura);
        Pin(WireVersion.V213);
        var placed = session.PlaceZoneForTest(DivineAura, session.PlayerKey, session.Position!.Value, Now);
        var marker = placed.Single(p => GameSessionTestHelpers.Op(p) == 0x3641);
        Assert.NotEqual(0, NpcAppearMask(marker) & 0x10);
    }

    [Fact]
    public async Task Divine_aura_zone_on_2_0_9_sends_no_parent_key()
    {
        var (session, _) = await SkillEffectTests.Setup("Cleric");
        session.LearnForTests(DivineAura);
        Pin(WireVersion.V209);
        var placed = session.PlaceZoneForTest(DivineAura, session.PlayerKey, session.Position!.Value, Now);
        var marker = Assert.Single(placed, p => GameSessionTestHelpers.Op(p) == 0x3641);
        Assert.Equal(0, NpcAppearMask(marker) & 0x10);
    }

    [Fact]
    public async Task Divine_aura_ally_buffs_reach_the_caster_each_tick()
    {
        var (session, _) = await SkillEffectTests.Setup("Cleric");
        session.LearnForTests(DivineAura);
        Pin(WireVersion.V213);
        session.PlaceZoneForTest(DivineAura, session.PlayerKey, session.Position!.Value, Now);
        await session.TickAsync(Now + 700);
        var wires = session.BuffWires();
        Assert.Contains(wires, w => w.AbnormalId == 171500031);
        Assert.Contains(wires, w => w.AbnormalId == 171500041);
    }

    [Fact]
    public async Task Genus_insight_roll_cost_scales_with_chosen_slots_and_grants_analyze_exp()
    {
        var store = new FakeCharacterStore(Guid.NewGuid());
        store.Crystals[2] = 100;
        store.Items.Add(FakeCharacterStore.BagItem(GameSession.KinaItemId, 50_000, 0));
        var session = await GameSessionTestHelpers.EnterWorldAsync(store, Now, level: 45);

        // Lv1, 1 open slot: one roll costs 4 crystals and grants one slot's analyze EXP.
        var first = new PacketWriter().U16(RidePackets.BoardRollRq).U8(2).U8(1).Varint(0).Bool(false).ToArray();
        await session.HandleAsync(first, Now + 100);
        Assert.Equal(96, store.Crystals[2]);
        Assert.Equal(GameSession.AnalyzeExpPerSlot, session.Boards[2].Exp);
    }

    [Fact]
    public async Task Kibelisks_are_held_back_before_load_complete_on_2_0_13()
    {
        var store = new FakeCharacterStore(Guid.NewGuid());
        var session = await GameSessionTestHelpers.EnterWorldAsync(store, Now, level: 45);
        Assert.True(session.V213BlockPrematureEnvSpawnsForTests, "the 2.0.13 entry must hold env spawns until 0x6AF4");

        var kibeliskKeys = Kibelisks.OnMap(session.MapId ?? 0).Select((_, i) => (long)Kibelisks.FirstKey + i).ToHashSet();
        Assert.NotEmpty(kibeliskKeys);
        var beforeLoad = await session.TickAsync(Now + 200);
        var leaked = beforeLoad.Where(p => GameSessionTestHelpers.Op(p) == 0x3634 && kibeliskKeys.Contains(EnvObjKeyOf(p))).ToList();
        Assert.Empty(leaked);
    }

    [Fact]
    public async Task Teleport_clears_the_shown_kibelisks_and_the_reload_sends_each_once_on_2_0_13()
    {
        var store = new FakeCharacterStore(Guid.NewGuid());
        var session = await GameSessionTestHelpers.EnterWorldAsync(store, Now, level: 45);
        await session.HandleAsync(new PacketWriter().U16(0x6AF4).ToArray(), Now + 300);
        Assert.NotEmpty(session.ShownKibeliskIndexesForTests);

        // A teleport arms the load gate again and forgets the previous map's shown set.
        session.Teleport(1010, new Vector3d(-127874, -111187, 25393), Now + 1_000);
        Assert.Empty(session.ShownKibeliskIndexesForTests);
        Assert.True(session.V213BlockPrematureEnvSpawnsForTests);

        var reload = await session.HandleAsync(new PacketWriter().U16(0x6AF4).ToArray(), Now + 2_000);
        var burst = reload.Where(p => GameSessionTestHelpers.Op(p) == 0x3634 && EnvObjKeyOf(p) >= Kibelisks.FirstKey).Select(EnvObjKeyOf).ToList();
        Assert.Equal(burst.Distinct().Count(), burst.Count);

        // The distance sync must not spawn a Kibelisk the burst already showed (no duplicate 0x3634).
        var streamed = await session.TickAsync(Now + 3_000);
        var dupes = streamed.Where(p => GameSessionTestHelpers.Op(p) == 0x3634 && burst.Contains(EnvObjKeyOf(p))).ToList();
        Assert.Empty(dupes);
    }

    [Fact]
    public async Task Kibelisks_stream_by_distance_after_load_complete_on_2_0_13()
    {
        var store = new FakeCharacterStore(Guid.NewGuid());
        var session = await GameSessionTestHelpers.EnterWorldAsync(store, Now, level: 45);
        var loaded = await session.HandleAsync(new PacketWriter().U16(0x6AF4).ToArray(), Now + 300);
        Assert.False(session.V213BlockPrematureEnvSpawnsForTests, "0x6AF4 releases the env spawn hold");
        Assert.Contains(loaded, p => GameSessionTestHelpers.Op(p) == 0x3634 && EnvObjKeyOf(p) >= Kibelisks.FirstKey);
        Assert.NotEmpty(session.ShownKibeliskIndexesForTests);
    }
}
