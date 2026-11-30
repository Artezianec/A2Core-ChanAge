using Aion.Protocol.Native;

namespace Aion.World;

public sealed partial class GameSession
{
    /// <summary>Player collision capsule (cm): used for Usage=Overlap touch pickup when reach is 0.</summary>
    public const double OverlapPlayerRadius = 45;
    public const double OverlapPlayerHalfHeight = 90;

    long overlapCreditMs = -1;

    /// <summary>Whether cylinders intersect with zero reach (RaidPulse-shaped check; OURS constants for the PC).</summary>
    internal static bool EnvObjCapsulesOverlap(Vector3d playerAt, WorldObject o,
        double playerRadius = OverlapPlayerRadius, double playerHalfHeight = OverlapPlayerHalfHeight)
    {
        var objRadius = o.CollisionRadius > 0 ? o.CollisionRadius : WorldObjects.DefaultCollisionRadius;
        var objHalfHeight = (o.CollisionHeight > 0 ? o.CollisionHeight : WorldObjects.DefaultCollisionHeight) * 0.5;
        var dx = playerAt.X - o.Position[0];
        var dy = playerAt.Y - o.Position[1];
        var horiz = Math.Sqrt(dx * dx + dy * dy);
        var horizGap = Math.Max(0, horiz - playerRadius - objRadius);
        var vertGap = Math.Max(0, Math.Abs(playerAt.Z - o.Position[2]) - (playerHalfHeight + objHalfHeight));
        return horizGap == 0 && vertGap == 0;
    }

    static bool OverlapPickupCandidate(WorldObject o) =>
        o.IsOverlapUsage && o.InteractTime == 0 && o.InteractRange == 0 && !o.FlightRing && !o.Monolith
        && o.Gather is null && o.Portal is null && !o.Cube && !o.SpacetimeRift && o.Pool is null && o.Rift is null;

    async Task<List<byte[]>> MaybeCreditEnvObjOverlapAsync(Vector3d at, long now, CancellationToken ct)
    {
        if (overlapCreditMs == now) return [];
        overlapCreditMs = now;
        return await TryCreditEnvObjOverlapAsync(at, now, ct);
    }

    /// <summary>At most one Overlap UseEnvObj per world tick: walk-in credit without 0x3636.</summary>
    async Task<List<byte[]>> TryCreditEnvObjOverlapAsync(Vector3d at, long now, CancellationToken ct)
    {
        if (reloading || dead || resources is null || shownObjects.Count == 0) return [];
        var objects = WorldObjects.ObjectsOn(worldMap);
        foreach (var index in shownObjects.OrderBy(i => i))
        {
            if (index >= objects.Count || usedObjects.Contains(index)) continue;
            var o = objects[index];
            if (!OverlapPickupCandidate(o) || !EnvObjAvailableForUse(index, o, now)) continue;
            if (Festival is { Started: true, Finished: false } fest && fest.Game.PickupPoints(o.Env) > 0) continue;
            if (!EnvObjCapsulesOverlap(at, o)) continue;
            return await CompleteOverlapUseAsync(index, ct, now);
        }
        return [];
    }

    async Task<List<byte[]>> CompleteOverlapUseAsync(int index, CancellationToken ct, long now)
    {
        var objects = WorldObjects.ObjectsOn(worldMap);
        if (index >= objects.Count || usedObjects.Contains(index)) return [];
        var o = objects[index];
        var key = WorldObjects.FirstKey + index;
        var replies = new List<byte[]>();
        replies.AddRange(await CreditUseEnvObjQuestAsync(o.Env, index, o, ct));
        replies.AddRange(MapEventUsedObject(EventName(o), now, position));
        replies.Add(GamePackets.InteractEnvObjCompleted(key, playerKey));
        replies.Add(GamePackets.InteractEnvObjFinishState(key));
        replies.Add(GamePackets.InteractEnvObjAvailableState(key));
        var consumed = o.Despawn || (CopyOwner ?? this).mapEventRuns.Any(r => r.WantsObject(EventName(o)));
        if (consumed)
        {
            if (o.Despawn)
            {
                carryBoxGoneUntil[index] = o.FinishDuration > 0 ? now + o.FinishDuration : long.MaxValue;
                if (o.FinishDuration <= 0)
                {
                    usedObjects.Add(index);
                    shownObjects.Remove(index);
                    replies.Add(GamePackets.EnvObjDespawn(key, 4, 3));
                }
            }
            else
            {
                usedObjects.Add(index);
                shownObjects.Remove(index);
                replies.Add(GamePackets.EnvObjDespawn(key, 4, 3));
            }
        }
        return replies;
    }

    internal Task<List<byte[]>> CreditEnvObjOverlapForTests(int index, long now, CancellationToken ct) =>
        CompleteOverlapUseAsync(index, ct, now);
}