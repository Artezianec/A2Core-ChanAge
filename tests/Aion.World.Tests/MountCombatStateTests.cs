using Aion.Application.Gameplay;
using Aion.Protocol.Native;
using Aion.World;
using Xunit;
using static Aion.World.Tests.GameSessionTestHelpers;

namespace Aion.World.Tests;

public sealed class MountCombatStateTests
{
    const long Now = 1_761_000_000_000;
    const int PetRide = 1002;
    const int GladiatorBasic = 11_020_000;

    static async Task<GameSession> SessionWithRideAsync(FakeCharacterStore store)
    {
        store.RideRows.Add(new RideRecord(PetRide, 1, 0, Owned: true));
        store.DefaultRide = PetRide;
        store.Progress = (55, 0);
        return await EnterSharedWorldAsync(store, Now, level: 55, rng: new Random(7));
    }

    static byte[] BasicCast(GameSession session)
    {
        var dummy = session.Targets![Combat.TrainingDummyKey];
        return new PacketWriter().U16(0x3800).U16(16).I32(GladiatorBasic).U8(2).Varint(dummy.Key)
            .F32(0).Vec3(dummy.Position).U8(9).ToArray();
    }

    [Fact]
    public async Task Mount_after_combat_timeout_succeeds()
    {
        var session = await SessionWithRideAsync(new FakeCharacterStore());
        var castAt = Now + 2;
        var cast = await session.HandleAsync(BasicCast(session), castAt);
        Assert.Contains(cast, p => p.SequenceEqual(GamePackets.CombatState(session.PlayerKey, true)));
        var cleared = await session.TickAsync(castAt + GameSession.CombatTimeoutMs + 100);
        Assert.Contains(cleared, p => p.SequenceEqual(GamePackets.CombatState(session.PlayerKey, false)));

        var mount = await session.HandleAsync(new PacketWriter().U16(RidePackets.GetOnRq).I32(PetRide).ToArray(),
            castAt + GameSession.CombatTimeoutMs + 200);
        var rs = Assert.Single(mount, p => Op(p) == RidePackets.GetOnRs);
        var reader = new PacketReader(rs) { Offset = 2 };
        reader.Varint();
        Assert.Equal(0, reader.U16());
        Assert.Equal(PetRide, session.MountedRide);
    }

    [Fact]
    public async Task Mount_while_in_combat_is_refused()
    {
        var session = await SessionWithRideAsync(new FakeCharacterStore());
        var castAt = Now + 2;
        var cast = await session.HandleAsync(BasicCast(session), castAt);
        Assert.Contains(cast, p => p.SequenceEqual(GamePackets.CombatState(session.PlayerKey, true)));
        var mount = await session.HandleAsync(new PacketWriter().U16(RidePackets.GetOnRq).I32(PetRide).ToArray(), castAt + 50);
        var rs = Assert.Single(mount, p => Op(p) == RidePackets.GetOnRs);
        var reader = new PacketReader(rs) { Offset = 2 };
        reader.Varint();
        Assert.Equal(1, reader.U16());
        Assert.Null(session.MountedRide);
    }
}