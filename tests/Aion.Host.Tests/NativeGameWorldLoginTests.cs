using Aion.Core;
using Aion.Protocol.Native;
using Xunit;

namespace Aion.Host.Tests;

/// <summary>Non-development 2.0.9 game-port login: ticket in 0x3613 must match the login-port handoff.</summary>
public sealed class NativeGameWorldLoginTests
{
    [Fact]
    public void Game_login_0x3613_identity_matches_login_port_ticket()
    {
        const string ticket = "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789";
        var grant = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        const long wire = 1000042;
        var session = $"{wire}:{grant:D}";
        var body = PacketWriter.Opcode(0x3613).String(session).String("").String(ticket).String("").Raw(new byte[9]).ToArray();

        var identity = ClientIdentity.Parse(body, game: true);
        Assert.Equal(ticket, identity.AuthnToken);
        var parsed = identity.Session();
        Assert.Equal(wire, parsed.WireAccountId);
        Assert.Equal(grant.ToString("D"), parsed.Grant);
    }

    [Fact]
    public void Login_and_game_ticket_align_for_legacy_np_login()
    {
        const string ticket = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        var loginBody = PacketWriter.Opcode(0x3905).String("").String(ticket).String("x").String("").String("").String("").ToArray();
        var login = ClientIdentity.Parse(loginBody, game: false, tryVarintNpLogin: true);
        var grant = Guid.NewGuid();
        var gameBody = PacketWriter.Opcode(0x3613).String($"42:{grant:D}").String("").String(ticket).String("").Raw(new byte[9]).ToArray();
        var game = ClientIdentity.Parse(gameBody, game: true);
        Assert.Equal(login.AuthnToken, game.AuthnToken);
    }

    [Fact]
    public void Pinned_2_0_9_entry_npc_appear_keeps_legacy_mask()
    {
        var previousProtocol = ClientProtocolRuntime.Current;
        var previousWire = WireContext.Current;
        try
        {
            ClientProtocolRuntime.Initialize(ClientProtocolSettings.Parse("2.0.9"));
            WireContext.Current = WireVersion.V213;
            var npc = new NpcAppearance(42, 1001001, new Vector3d(1, 2, 3), 0, 50, 50, 1, 3, false, false);
            var wire = GamePackets.NpcAppear(npc);
            var reader = new PacketReader(wire) { Offset = 2 };
            _ = reader.Varint();
            Assert.Equal(0x2004, BitConverter.ToUInt16(wire, reader.Offset));
        }
        finally
        {
            ClientProtocolRuntime.Initialize(previousProtocol);
            WireContext.Current = previousWire;
        }
    }
}