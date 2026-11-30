using Aion.Application.Gameplay;
using Aion.Core;
using Aion.Protocol.Native;
using Aion.World;
using Xunit;

namespace Aion.World.Tests;

/// <summary>2.0.13 wire fixes: Subscribe types, Battle Pass groups, achievement replies, gear score/CP entry.</summary>
public sealed class ModernWireFixesTests
{
    const long Now = 1_792_000_000_000L;   // 2026-10-14, the global passes 10044/10045 are active

    static ushort Op(byte[] packet) => GameSessionTestHelpers.Op(packet);

    static readonly ClientProtocolSettings DefaultProtocol = ClientProtocolRuntime.Current;

    static WireVersion Pin(WireVersion version)
    {
        var previous = WireContext.Current;
        WireContext.Current = version;
        ClientProtocolRuntime.Initialize(version == WireVersion.V213
            ? ClientProtocolSettings.Parse("auto")
            : version == WireVersion.V212 ? ClientProtocolSettings.Parse("2.0.12") : DefaultProtocol);
        return previous;
    }

    static void RestoreWire(WireVersion previous)
    {
        WireContext.Current = previous;
        ClientProtocolRuntime.Initialize(DefaultProtocol);
    }

    static List<(byte Type, int DataId, long Start, long End)> Subscribes(byte[] packet)
    {
        var r = new PacketReader(packet) { Offset = 2 };
        var list = new List<(byte, int, long, long)>();
        for (var n = r.Varint(); n > 0; n--) list.Add((r.U8(), r.I32(), r.I64(), r.I64()));
        Assert.Equal(packet.Length, r.Offset);
        return list;
    }

    [Fact]
    public async Task Subscribe_list_uses_the_2_0_13_types_on_v213()
    {
        var session = new GameSession(GameData.Embedded, new GameSessionOptions { CharacterLevel = 45, WorldId = 1204 }, new Random(5))
        {
            Store = new FakeCharacterStore(Guid.NewGuid()),
        };
        await session.HandleAsync(GameSessionTestHelpers.Login(), Now);
        await session.HandleAsync(GameSessionTestHelpers.LightCreate(), Now);

        var previous = Pin(WireVersion.V213);
        try
        {
            var update = session.SetMembership(true, Now);
            var entries = Subscribes(update.Single(p => Op(p) == GameSession.SubscribeUpdateNt));
            Assert.Equal([34, 35, 37, 38, 39, 40, 41, 42, 44], entries.Select(e => (int)e.Type).ToList());
            Assert.All(entries.Take(8), e => Assert.Equal(4, e.DataId));
            Assert.Equal(8, entries[^1].DataId);
            Assert.All(entries, e => Assert.Equal(GameSession.MembershipDurationMs, e.End - e.Start));
        }
        finally { RestoreWire(previous); }

        previous = Pin(WireVersion.V209);
        try
        {
            var legacy = session.SetMembership(true, Now);
            var entries = Subscribes(legacy.Single(p => Op(p) == GameSession.SubscribeUpdateNt));
            Assert.Equal(GameSession.QuaiMembershipTypes.Select(t => (int)t).ToList(), entries.Select(e => (int)e.Type).ToList());
        }
        finally { RestoreWire(previous); }
    }

    [Fact]
    public async Task Battle_pass_entry_lists_active_2_0_13_groups_and_the_subscribed_count()
    {
        var session = new GameSession(GameData.Embedded, new GameSessionOptions { CharacterLevel = 45, WorldId = 1204 }, new Random(5))
        {
            Store = new FakeCharacterStore(Guid.NewGuid()),
        };
        await session.HandleAsync(GameSessionTestHelpers.Login(), Now);
        await session.HandleAsync(GameSessionTestHelpers.LightCreate(), Now);

        var previous = Pin(WireVersion.V213);
        try
        {
            var replies = session.GrantBattlePassExp(0, Now);
            var packet = replies.Last(p => Op(p) == GameSession.BattlePassInfoListNt);
            var r = new PacketReader(packet) { Offset = 2 };
            var groups = new List<(int Id, int Total)>();
            uint subscribed = 0;
            for (var n = r.Varint(); n > 0; n--)
            {
                var id = r.I32();
                var total = r.I32();
                r.I32(); r.I64(); r.I64();
                for (var c = r.Varint(); c > 0; c--) r.I32();
                for (var c = r.Varint(); c > 0; c--) { r.I32(); r.U8(); }
                subscribed = r.Varint();
                r.Bool(); r.I32(); r.Bool();
                groups.Add((id, total));
            }
            Assert.Equal(packet.Length, r.Offset);
            Assert.Contains(groups, g => g.Id is 10044 or 10045 or 10047);
            Assert.All(groups, g => Assert.True(g.Total >= 0));
            Assert.Equal(1u, subscribed);
        }
        finally { RestoreWire(previous); }
    }

    [Fact]
    public void Achievement_take_replies_use_the_2_0_13_layout()
    {
        var previous = Pin(WireVersion.V213);
        try
        {
            var one = GameSession.TakeAchievementRewardReply(0, 403_100_300, 2, [(930100001, 50)]);
            Assert.Equal(9, one.Length);   // u16 result, i32 id, u8 step, no reward items
            var r = new PacketReader(one) { Offset = 2 };
            Assert.Equal(0, r.U16());
            Assert.Equal(403_100_300, r.I32());
            Assert.Equal(2, r.U8());
            Assert.True(r.End);

            var group = GameSession.TakeAchievementGroupRewardReply(1, 7, 3, [(930100001, 50)]);
            Assert.Equal(9, group.Length);
            r = new PacketReader(group) { Offset = 2 };
            Assert.Equal(1, r.U16());
            Assert.Equal(7, r.I32());
            Assert.Equal(3, r.U8());
            Assert.True(r.End);

            var batch = GameSession.RewardBatchReply(1, 10, only: true,
                [(10, new byte[] { 1 }, new Dictionary<int, int> { [20] = 1 })], moreRewardAvailable: false, grantedItems: [(930100001, 50)]);
            r = new PacketReader(batch) { Offset = 2 };
            Assert.Equal(0, r.U16());
            Assert.Equal(1, r.U8());
            Assert.Equal(10, r.I32());
            Assert.True(r.Bool());
            Assert.False(r.Bool());
            Assert.Equal(1u, r.Varint());
            Assert.Equal(10, r.I32());
            Assert.Equal(1u, r.Varint());
            Assert.Equal(1, r.U8());
            Assert.Equal(1u, r.Varint());
            Assert.Equal(20, r.I32());
            Assert.Equal(1, r.U8());
            Assert.True(r.End);   // no trailing Common_RewardItem[]
        }
        finally { RestoreWire(previous); }
    }

    [Fact]
    public async Task Achievement_batch_claim_puts_561b_before_568a_on_v213_and_after_it_on_v209()
    {
        const int growth = 301_100_300;
        static async Task<(GameSession Session, List<byte[]> Replies)> ClaimAsync(long now)
        {
            var store = new FakeCharacterStore();
            store.Achievements.Add(new AchievementRecord(growth, 300, null, 1, DateTimeOffset.FromUnixTimeMilliseconds(now)));
            var session = await GameSessionTestHelpers.EnterWorldAsync(store, now, level: 55);
            var replies = await session.HandleAsync(
                new PacketWriter().U16(GameSession.TakeAchievementRewardBatchRq).U8(0).I32(0).U8(0).ToArray(), now + 50);
            return (session, replies);
        }

        var previous = Pin(WireVersion.V213);
        try
        {
            var (_, v213) = await ClaimAsync(Now);
            var inventory = v213.FindIndex(p => Op(p) == 0x561B);
            var batch = v213.FindIndex(p => Op(p) == GameSession.TakeAchievementRewardBatchRs);
            Assert.True(inventory >= 0, "0x561B kAchievement must be present");
            Assert.True(inventory < batch, "0x561B must precede 0x568A on 2.0.13");

            // 0x568A: u16 result, packed bools, results and no Common_RewardItem[] tail (ingame-1 #7549).
            var rs = v213[batch];
            var r = new PacketReader(rs) { Offset = 2 };
            Assert.Equal(0, r.U16());
            _ = r.U8();                 // category
            _ = r.I32();                // group
            _ = r.Bool();               // only
            _ = r.Bool();               // more reward available
            for (var n = r.Varint(); n > 0; n--)
            {
                _ = r.I32();
                for (var c = r.Varint(); c > 0; c--) _ = r.U8();
                for (var c = r.Varint(); c > 0; c--) { _ = r.I32(); _ = r.U8(); }
            }
            Assert.True(r.End);
        }
        finally { RestoreWire(previous); }

        previous = Pin(WireVersion.V209);
        try
        {
            var (_, v209) = await ClaimAsync(Now);
            var inventory = v209.FindIndex(p => Op(p) == 0x561B);
            var batch = v209.FindIndex(p => Op(p) == GameSession.TakeAchievementRewardBatchRs);
            Assert.True(inventory >= 0);
            Assert.True(batch < inventory, "2.0.9 keeps 0x568A before 0x561B");
        }
        finally { RestoreWire(previous); }
    }

    [Fact]
    public void Account_contents_info_writes_u16_server_id_on_v213()
    {
        var previous = Pin(WireVersion.V213);
        try
        {
            var w = PacketWriter.Opcode(GameSession.AccountContentsInfoListNt).Varint(1);
            GameSession.WriteAccountContentsInfo(w, 1, 37, 2, 1505, 9001, 100, 0);
            var packet = w.ToArray();
            Assert.Equal(30, packet.Length);   // ingame-3 #4759
            var r = new PacketReader(packet) { Offset = 2 };
            Assert.Equal(1u, r.Varint());
            Assert.Equal(1, r.U8());
            Assert.Equal(37, r.I32());
            Assert.Equal(2, r.I32());
            Assert.Equal(1505, r.U16());
            Assert.Equal(9001, r.I64());
            Assert.Equal(100, r.I32());
            Assert.Equal(0, r.I32());
            Assert.True(r.End);
        }
        finally { RestoreWire(previous); }
    }

    [Fact]
    public async Task V213_entry_keeps_masteries_out_of_the_levelup_notices()
    {
        var store = new FakeCharacterStore(Guid.NewGuid());
        store.Masteries.Add(new MasteryRecord("gather", 0, 77, 1_234_567_890));
        store.Masteries.Add(new MasteryRecord("craft", 3, 4, 55));
        var session = new GameSession(GameData.Embedded, new GameSessionOptions { CharacterLevel = 45, WorldId = store.WorldId }, new Random(5))
        {
            Store = store,
        };
        await session.HandleAsync(GameSessionTestHelpers.Login(), Now);
        await session.HandleAsync(GameSessionTestHelpers.LightCreate(), Now);
        var wireId = store.States[0].WireId;

        var previous = Pin(WireVersion.V213);
        try
        {
            var select = new PacketWriter().U16(0xC4F6).I32(0).I32(0).I32(0).Varint((uint)wireId << 16).I32(0).ToArray();
            await session.HandleAsync(select, Now + 1);
            var stage2 = await session.TickAsync(Now + 200);
            Assert.Contains(stage2, p => Op(p) == GameSession.CraftRecipeListNt);
            Assert.DoesNotContain(stage2, p => Op(p) == 0x8D36);   // GatherLevelUpdate_NT
            Assert.DoesNotContain(stage2, p => Op(p) == 0x8D7D);   // CraftLevelUpdate_NT

            var load = await session.HandleAsync(new PacketWriter().U16(0x6AF4).ToArray(), Now + 300);
            var appear = Assert.Single(load, p => Op(p) == 0x3633);
            var gather = new byte[10];
            BitConverter.GetBytes((ushort)77).CopyTo(gather, 0);
            BitConverter.GetBytes(1_234_567_890L).CopyTo(gather, 2);
            Assert.True(appear.AsSpan().IndexOf(gather) >= 0, "MyCharAppear must carry the real gather level/exp");
            var craft = new byte[11];
            craft[0] = 3;
            BitConverter.GetBytes((ushort)4).CopyTo(craft, 1);
            BitConverter.GetBytes(55L).CopyTo(craft, 3);
            Assert.True(appear.AsSpan().IndexOf(craft) >= 0, "MyCharAppear must carry the real craft mastery");
        }
        finally { RestoreWire(previous); }
    }

    [Fact]
    public async Task Group_reward_threshold_counts_completed_steps_on_v213()
    {
        const int group = 300_000_102;   // Group_L_Growth_Complete: 13 achievements, 74 steps, steps at 12/24/...
        const int enhanceStone = 930_100_023;
        var seeded = new List<AchievementTables.Entry>();
        var steps = 0;
        foreach (var entry in AchievementTables.Embedded.InGroup(group).Where(e => e.Steps.Length > 0).OrderByDescending(e => e.Steps.Length))
        {
            seeded.Add(entry);
            steps += entry.Steps.Length;
            if (steps >= 12) break;
        }
        Assert.True(steps >= 12, $"group steps seeded: {steps}");
        Assert.True(seeded.Count < 12, $"seeded distinct achievements {seeded.Count} must stay below the step threshold");

        var store = new FakeCharacterStore();
        foreach (var entry in seeded)
            store.Achievements.Add(new AchievementRecord(entry.Id, 10_000_000, null, 0, DateTimeOffset.FromUnixTimeMilliseconds(Now)));
        var session = await GameSessionTestHelpers.EnterWorldAsync(store, Now, level: 55);

        var previous = Pin(WireVersion.V213);
        try
        {
            var replies = await session.HandleAsync(
                new PacketWriter().U16(GameSession.TakeAchievementRewardBatchRq).U8(1).I32(0).U8(0).ToArray(), Now + 50);
            var rsIndex = replies.FindIndex(p => Op(p) == GameSession.TakeAchievementRewardBatchRs);
            var inventoryIndex = replies.FindIndex(p => Op(p) == 0x561B);
            Assert.True(rsIndex >= 0);
            Assert.True(inventoryIndex >= 0 && inventoryIndex < rsIndex, "0x561B must precede 0x568A");

            var reader = new PacketReader(replies[rsIndex]) { Offset = 2 };
            Assert.Equal(0, reader.U16());
            _ = reader.U8();       // category
            _ = reader.I32();      // scoped group
            _ = reader.Bool();     // only
            _ = reader.Bool();     // more reward available
            var claimedStepOne = false;
            for (var n = reader.Varint(); n > 0; n--)
            {
                var gid = reader.I32();
                var groupSteps = new List<byte>();
                for (var c = reader.Varint(); c > 0; c--) groupSteps.Add(reader.U8());
                for (var c = reader.Varint(); c > 0; c--) { _ = reader.I32(); _ = reader.U8(); }
                if (gid == group && groupSteps.Contains(1)) claimedStepOne = true;
            }
            Assert.True(reader.End);
            Assert.True(claimedStepOne, "group reward step 1 must be claimed");
            Assert.Contains(store.Items, i => i.TemplateId == enhanceStone && i.Quantity >= 500);
        }
        finally { RestoreWire(previous); }
    }

    [Fact]
    public async Task World_entry_sends_nonzero_gear_score_and_combat_power_on_v213()
    {
        var store = new FakeCharacterStore(Guid.NewGuid());
        var profile = GameData.Embedded.Profile(1, 1)!;
        var weapon = GameData.Embedded.StarterWeapon(profile)!.Value;
        store.Items.Add(FakeCharacterStore.EquippedItem(weapon, 900, 1));
        var session = new GameSession(GameData.Embedded, new GameSessionOptions { CharacterLevel = 45, WorldId = store.WorldId }, new Random(5))
        {
            Store = store,
        };
        await session.HandleAsync(GameSessionTestHelpers.Login(), Now);
        await session.HandleAsync(GameSessionTestHelpers.LightCreate(), Now);
        var wireId = store.States[0].WireId;

        var previous = Pin(WireVersion.V213);
        try
        {
            var select = new PacketWriter().U16(0xC4F6).I32(0).I32(0).I32(0).Varint((uint)wireId << 16).I32(0).ToArray();
            var replies = await session.HandleAsync(select, Now + 1);

            var equipLevels = replies.Where(p => Op(p) == 0x561D).ToList();
            Assert.NotEmpty(equipLevels);
            Assert.All(equipLevels, p => Assert.True(BitConverter.ToInt32(p, 2) > 0, $"0x561D gear score must be non-zero, got {BitConverter.ToInt32(p, 2)}"));
            var combatPower = Assert.Single(replies, p => Op(p) == 0x3656);
            Assert.True(BitConverter.ToInt64(combatPower, 2) > 0, "0x3656 combat power must be non-zero");
        }
        finally { RestoreWire(previous); }
    }

    [Fact]
    public async Task V213_cast_does_not_emit_unsolicited_383b_combat_state_on_reply()
    {
        var session = await GameSessionTestHelpers.EnterWorldAsync(new FakeCharacterStore(Guid.NewGuid()), Now, level: 45);
        var basicAtk = new PacketWriter().U16(GameSession.BasicAtkRq).U8(0).Varint(1).ToArray();

        var previous = Pin(WireVersion.V213);
        try
        {
            var replies = await session.HandleAsync(basicAtk, Now + 100);
            Assert.Contains(replies, p => Op(p) == 0x3802);
            Assert.DoesNotContain(replies, p => Op(p) == GameSession.CombatStateOnRs);
        }
        finally { WireContext.Current = previous; }
    }

    [Fact]
    public async Task V213_standing_dodge_emits_3806_skill_end_after_dash_window()
    {
        var session = await GameSessionTestHelpers.EnterWorldAsync(new FakeCharacterStore(Guid.NewGuid()), Now, level: 45);
        var dodge = new PacketWriter().U16(0x3800).U16(0).I32(11000100).U8(2).Varint(1).F32(0).Vec3(Vector3d.Zero).ToArray();

        var previous = Pin(WireVersion.V213);
        try
        {
            var cast = await session.HandleAsync(dodge, Now + 100);
            Assert.Contains(cast, p => Op(p) == 0x3802);
            var after = await session.TickAsync(Now + 100 + GameSession.DodgeAbnormalOffMs + 10);
            Assert.Contains(after, p => Op(p) == 0x3806);
        }
        finally { WireContext.Current = previous; }
    }

    [Fact]
    public async Task V213_soul_drop_routes_through_auto_use_container_and_converts_max_ride_to_crystals()
    {
        // 534660113 = GetVehicleSoul for ride 1209 (crystal type 3), matching official 2.0.13 ingame-1 #1131-#1150.
        const int soulItemId = 534_660_113;
        const int rideId = 1209;
        var store = new FakeCharacterStore(Guid.NewGuid());
        store.RideRows.Add(new RideRecord(rideId, 3, 0, Owned: true));
        var session = await GameSessionTestHelpers.EnterWorldAsync(store, Now, level: 45);
        var pos = session.Position!.Value;
        const long dropUid = 99_001L;
        session.RegisterGroundDrop(new GameSession.GroundDrop(33026, dropUid, soulItemId, 1, pos, pos, Now + 60_000));

        var previous = Pin(WireVersion.V213);
        try
        {
            var lootRq = new PacketWriter().U16(LootPackets.LootRq).Varint(1).U64(dropUid).U8(1).ToArray();
            var replies = await session.HandleAsync(lootRq, Now + 100);

            var modIdx = replies.FindIndex(p => Op(p) == 0x561B);
            var lootRsIdx = replies.FindIndex(p => Op(p) == LootPackets.LootRs);
            var dropRmIdx = replies.FindIndex(p => Op(p) == LootPackets.DropRemoveNt);
            var crystalIdx = replies.FindIndex(p => Op(p) == 0x9011);
            var lastModIdx = replies.FindLastIndex(p => Op(p) == 0x561B);

            Assert.True(modIdx >= 0 && modIdx < lootRsIdx, "Add 0x561B (kAutoUseItem) must precede 0x5621");
            Assert.True(lootRsIdx < dropRmIdx && dropRmIdx < crystalIdx && crystalIdx < lastModIdx);
            Assert.DoesNotContain(replies, p => Op(p) == 0x5616);
            Assert.DoesNotContain(replies, p => Op(p) == 0x900D);

            // Verify Add 0x561B uses Container=4 (kAutoUseItem) and Increase=5 (kDropItemGet), Remove uses Container=4 and Decrease=38 (kAutoUseItem).
            var addPkt = replies[modIdx];
            var remPkt = replies[lastModIdx];
            Assert.Equal(0, addPkt[3]);   // EItemModificationType::Add
            Assert.Equal(4, addPkt[25]);  // EItemContainerType::kAutoUseItem
            Assert.Equal(5, addPkt[^3]);  // EIncreaseReason::kDropItemGet
            Assert.Equal(2, remPkt[3]);   // EItemModificationType::Remove
            Assert.Equal(4, remPkt[25]);  // EItemContainerType::kAutoUseItem
            Assert.Equal(38, remPkt[^2]); // EDecreaseReason::kAutoUseItem (0x26)
        }
        finally { WireContext.Current = previous; }
    }

    [Fact]
    public void Specialized_children_have_their_own_skill_areas_entries()
    {
        var aoe = SkillAreas.For(11_170_020);
        Assert.NotNull(aoe);
        Assert.Equal(4, aoe!.Max);

        var debuffAoe = SkillAreas.For(11_190_050);
        Assert.NotNull(debuffAoe);
        Assert.Equal(4, debuffAoe!.Max);
        Assert.NotEmpty(debuffAoe.TargetDebuffRows);
    }

    [Fact]
    public async Task Genus_insight_roll_scales_cost_per_slot_and_grants_analyze_exp_to_level_up()
    {
        var store = new FakeCharacterStore(Guid.NewGuid());
        store.Crystals[2] = 100;   // Intellect crystals
        store.Items.Add(FakeCharacterStore.BagItem(GameSession.KinaItemId, 50_000, 0));
        var session = await GameSessionTestHelpers.EnterWorldAsync(store, Now, level: 45);

        // Lv1 board starts with 1 open slot and 0/500 EXP; 5 rolls of 1 slot = +500 EXP -> Lv2 (opens slot 2).
        List<byte[]> last = [];
        for (var i = 0; i < 5; i++)
        {
            var rq = new PacketWriter().U16(RidePackets.BoardRollRq).U8(2).U8(1).Varint(0).Bool(false).ToArray();
            last = await session.HandleAsync(rq, Now + 100 + i);
            Assert.Contains(last, p => Op(p) == RidePackets.BoardRollRs && BitConverter.ToUInt16(p, 2) == 0);
        }

        var board = session.Boards[2];
        Assert.Equal(2, board.Level);
        Assert.Equal(0, board.Exp);
        Assert.Equal(2, board.Panels[1].Count);
        Assert.Contains(last, p => Op(p) == RidePackets.BoardInfoNt);
        Assert.Equal(80, store.Crystals[2]);   // 5 rolls * 1 slot * 4 crystals = 20 spent

        // Next roll on Lv2 has 2 unlocked slots: costs 2 * 4 = 8 crystals and grants +200 EXP.
        var lv2Rq = new PacketWriter().U16(RidePackets.BoardRollRq).U8(2).U8(1).Varint(0).Bool(false).ToArray();
        var lv2Replies = await session.HandleAsync(lv2Rq, Now + 200);
        Assert.Contains(lv2Replies, p => Op(p) == RidePackets.BoardRollRs && BitConverter.ToUInt16(p, 2) == 0);
        Assert.Equal(2, session.Boards[2].Level);
        Assert.Equal(200, session.Boards[2].Exp);
        Assert.Equal(72, store.Crystals[2]);   // 80 - 8 = 72
    }
}
