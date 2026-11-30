using Aion.Protocol.Native;
using Aion.World;
using Xunit;

namespace Aion.World.Tests;

public sealed class EnvObjOverlapTests
{
    const long Now = 1_760_500_000_000;

    static WorldObject OverlapFixture => WorldObjects.ObjectsOn(101028).First(o => o.Env == 1200998);

    static Vector3d Inside(WorldObject o) => o.At;

    static Vector3d Beside(WorldObject o) =>
        new(o.Position[0] + (o.CollisionRadius > 0 ? o.CollisionRadius : 50) + GameSession.OverlapPlayerRadius + 50,
            o.Position[1], o.Position[2]);

    static Vector3d Above(WorldObject o)
    {
        var half = (o.CollisionHeight > 0 ? o.CollisionHeight : 100) * 0.5;
        return new(o.Position[0], o.Position[1], o.Position[2] + half + GameSession.OverlapPlayerHalfHeight + 50);
    }

    [Fact]
    public void Capsule_overlap_requires_true_intersection()
    {
        var o = OverlapFixture;
        Assert.True(GameSession.EnvObjCapsulesOverlap(Inside(o), o));
        Assert.False(GameSession.EnvObjCapsulesOverlap(Beside(o), o));
        Assert.False(GameSession.EnvObjCapsulesOverlap(Above(o), o));
    }

    [Fact]
    public async Task Walk_in_overlap_credits_without_interact_request()
    {
        var session = await GameSessionTestHelpers.EnterFreshSharedWorldAsync(new FakeCharacterStore(), Now, race: 1, level: 12);
        var o = OverlapFixture;
        var index = WorldObjects.ObjectsOn(101028).ToList().FindIndex(x => x.Env == o.Env);
        session.Teleport(101028, Beside(o), Now);
        await session.HandleAsync(new PacketWriter().U16(0x3622).I32(1).ToArray(), Now + 10);
        var move = await session.HandleAsync(MapEventScenarioHelpers.MoveUpdate(Inside(o)), Now + 20);
        var replies = move.Concat(await session.TickAsync(Now + 30)).ToList();
        Assert.Contains(replies, p => GameSessionTestHelpers.Op(p) == 0x363A);
        Assert.Contains(replies, p => GameSessionTestHelpers.Op(p) == 0x8D6D);
        Assert.DoesNotContain(replies, p => GameSessionTestHelpers.Op(p) == 0x3637);
    }

    [Fact]
    public async Task Interact_request_on_overlap_refuses_without_credit()
    {
        var session = await GameSessionTestHelpers.EnterFreshSharedWorldAsync(new FakeCharacterStore(), Now + 1000, race: 1, level: 12);
        var o = OverlapFixture;
        var index = WorldObjects.ObjectsOn(101028).ToList().FindIndex(x => x.Env == o.Env);
        session.Teleport(101028, Beside(o), Now + 1010);
        await session.HandleAsync(new PacketWriter().U16(0x3622).I32(1).ToArray(), Now + 1020);
        var key = WorldObjects.FirstKey + index;
        var replies = await session.HandleAsync(new PacketWriter().U16(0x3636).U8(1).Varint(key).I64(0).I32(0).ToArray(), Now + 1030);
        Assert.Contains(replies, p => GameSessionTestHelpers.Op(p) == 0x3637 && p.Length > 2 && p[2] == 1);
        Assert.DoesNotContain(replies, p => GameSessionTestHelpers.Op(p) == 0x363A);
    }

    [Fact]
    public async Task Second_tick_does_not_double_credit_overlap()
    {
        var session = await GameSessionTestHelpers.EnterFreshSharedWorldAsync(new FakeCharacterStore(), Now + 2000, race: 1, level: 12);
        var o = OverlapFixture;
        var index = WorldObjects.ObjectsOn(101028).ToList().FindIndex(x => x.Env == o.Env);
        session.Teleport(101028, Inside(o), Now + 2010);
        await session.HandleAsync(new PacketWriter().U16(0x3622).I32(1).ToArray(), Now + 2020);
        var replies1 = await session.CreditEnvObjOverlapForTests(index, Now + 2030, default);
        var replies2 = await session.CreditEnvObjOverlapForTests(index, Now + 2040, default);
        Assert.Contains(replies1, p => GameSessionTestHelpers.Op(p) == 0x363A);
        Assert.DoesNotContain(replies2, p => GameSessionTestHelpers.Op(p) == 0x363A);
    }
}