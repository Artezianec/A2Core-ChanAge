using Aion.Application.Gameplay;
using Aion.Protocol.Native;
using Aion.World;
using Xunit;

namespace Aion.World.Tests;

public sealed class SealDungeonUiTests
{
    const long Now = 1_760_700_000_000;
    const int SealVerteron001 = 310001;

    [Fact]
    public async Task Sealed_dungeon_ui_create_and_enter_moves_into_instance_at_level_20()
    {
        var store = new FakeCharacterStore();
        store.Quests.Add(new QuestRecord("EQ1810001", 1810001, 1, QuestLog.Incomplete, 1, new int[6]));
        var session = await GameSessionTestHelpers.EnterSharedWorldAsync(store, Now, level: 20);
        await GameSessionTestHelpers.LoadInventoryAsync(session, Now + 10);
        var create = await session.HandleAsync(new PacketWriter().U16(GameSession.DungeonRoomCreateRq).I32(SealVerteron001).U8(0).ToArray(), Now + 20);
        Assert.True(GameSessionTestHelpers.HasOpcode(create, GameSession.DungeonRoomCreateRs));
        Assert.Equal(0, BitConverter.ToInt32(create.First(b => GameSessionTestHelpers.Op(b) == GameSession.DungeonRoomCreateRs), 2));
        var enter = await session.HandleAsync(new PacketWriter().U16(GameSession.PartyDungeonEnterRq).ToArray(), Now + 30);
        Assert.True(GameSessionTestHelpers.HasOpcode(enter, GameSession.PartyDungeonEnterRs));
        Assert.Equal(0, BitConverter.ToInt32(enter.First(b => GameSessionTestHelpers.Op(b) == GameSession.PartyDungeonEnterRs), 2));
        Assert.NotEqual(0, session.InstanceKey);
    }

    [Fact]
    public async Task Party_dungeon_enter_with_dungeon_id_body_enters_solo_without_waiting_room()
    {
        var store = new FakeCharacterStore();
        store.Quests.Add(new QuestRecord("EQ1810001", 1810001, 1, QuestLog.Incomplete, 1, new int[6]));
        var session = await GameSessionTestHelpers.EnterSharedWorldAsync(store, Now, level: 20);
        await GameSessionTestHelpers.LoadInventoryAsync(session, Now + 10);
        var enter = await session.HandleAsync(new PacketWriter().U16(GameSession.PartyDungeonEnterRq).I32(SealVerteron001).ToArray(), Now + 20);
        Assert.True(GameSessionTestHelpers.HasOpcode(enter, GameSession.PartyDungeonEnterRs));
        Assert.Equal(0, BitConverter.ToInt32(enter.First(b => GameSessionTestHelpers.Op(b) == GameSession.PartyDungeonEnterRs), 2));
        Assert.NotEqual(0, session.InstanceKey);
    }
}