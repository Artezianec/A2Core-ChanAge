using System.Net;
using Aion.Core;
using Aion.Host.Platform;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aion.Host.Tests;

public sealed class LaunchPairingTests
{
  [Fact]
    public void Resolve_prefers_pending_on_loopback_over_stale_taken_on_LAN()
    {
        var clock = new ManualClock();
        var pairing = new LaunchPairing(clock, new NetworkOptions { BindAddress = "127.0.0.1", PublicAddress = "192.168.0.251" },
            NullLogger<LaunchPairing>.Instance);
        var loopback = IPAddress.Loopback;
        var lan = IPAddress.Parse("192.168.0.251");
        pairing.Register(lan, "LAN_OLD", clock.GetUtcNow() + TimeSpan.FromMinutes(5));
        _ = pairing.Resolve(lan);
        pairing.Register(loopback, "LOOPBACK_NEW", clock.GetUtcNow() + TimeSpan.FromMinutes(5));
        Assert.Equal("LOOPBACK_NEW", pairing.Resolve(lan));
    }

    [Fact]
    public void Register_supersedes_prior_taken_for_same_address()
    {
        var clock = new ManualClock();
        var pairing = new LaunchPairing(clock, null, NullLogger<LaunchPairing>.Instance);
        var lan = IPAddress.Parse("192.168.0.251");
        pairing.Register(lan, "FIRST", clock.GetUtcNow() + TimeSpan.FromMinutes(5));
        Assert.Equal("FIRST", pairing.Resolve(lan));
        pairing.Register(lan, "SECOND", clock.GetUtcNow() + TimeSpan.FromMinutes(5));
        Assert.Equal("SECOND", pairing.Resolve(lan));
    }

    sealed class ManualClock : TimeProvider
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => now;
    }
}