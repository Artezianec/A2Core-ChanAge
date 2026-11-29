using Aion.Application.Authentication;

namespace Aion.Host.Native;

/// <summary>Game-port world session open: ticket+grant, grant-only (0xD456), or ticket miss then single-use grant.</summary>
internal static class NativeGameWorldSessionOpen
{
    internal static async Task<WorldSession?> OpenAsync(
        IWorldSessions sessions,
        bool worldLogin,
        string ticket,
        long wireAccount,
        string grant,
        int worldId,
        ILogger logger,
        CancellationToken ct)
    {
        if (worldLogin)
            return await sessions.OpenByGrantAsync(wireAccount, grant, worldId, ct);
        var opened = await sessions.OpenAsync(ticket, wireAccount, grant, worldId, ct);
        if (opened is not null)
            return opened;
        logger.LogInformation(
            "Legacy world login: ticket validation failed, trying single-use grant (worldId={WorldId})",
            worldId);
        return await sessions.OpenByGrantAsync(wireAccount, grant, worldId, ct);
    }
}