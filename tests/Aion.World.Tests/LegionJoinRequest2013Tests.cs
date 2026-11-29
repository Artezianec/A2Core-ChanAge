using Aion.Core;
using Aion.Protocol.Native;
using Aion.World;
using Xunit;

namespace Aion.World.Tests;

[Collection(nameof(ClientProtocolIsolationCollection))]
public sealed class LegionJoinRequest2013Tests : IDisposable
{
    readonly ClientProtocolSettings previous;

    public LegionJoinRequest2013Tests()
    {
        previous = ClientProtocolRuntime.Current;
        ClientProtocolRuntime.Initialize(ClientProtocolSettings.Parse("2.0.13"));
    }

    public void Dispose() => ClientProtocolRuntime.Initialize(previous);

    [Fact]
    public async Task SendJoinRequests_rq_gets_8a1d_before_full_world_flow()
    {
        var store = new FakeCharacterStore();
        var session = await GameSessionTestHelpers.EnterFreshSharedWorldAsync(store, 1_760_010_000_000, race: 2, level: 1, trainingDummy: false);
        var replies = await session.HandleAsync([0x1c, 0x8a], 1_760_010_001_000);
        Assert.Contains(replies, p => GameSessionTestHelpers.Op(p) == GuildOpcodes.SendJoinRequestsRs);
    }
}