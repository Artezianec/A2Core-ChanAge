using Aion.Core;
using Aion.Protocol.Native;

namespace Aion.World;

/// <summary>
/// World-entry NpcAppear extras derived from client spawn data (MapData routes, NpcData skills,
/// relationship) rather than invented per-capture values.
/// </summary>
static class NpcAppearPresentation
{
    const double ZeroYawEpsilon = 0.01;

    /// <summary>
    /// Story and quest companions use official 999999 HP on the wire even when
    /// <see cref="NpcSpawn.Untouchable"/> (Galond and other NPC_Companion citizens).
    /// </summary>
    public static bool UsesOfficialCompanionHp(NpcSpawn spawn) =>
        spawn.Relationship == 13 && !spawn.HitCount;

    /// <summary>
    /// Patrol roamers should appear with move_state Walk before the first AI tick (official 0x3641 mask 0x0001).</summary>
    public static bool PatrolWalkingAtAppear(NpcSpawn spawn) => spawn.Route is not null && !spawn.Route.Run;

    /// <summary>
    /// MapData often stores yaw 0; face along the assigned patrol route when present.</summary>
    public static double ResolveSpawnYaw(NpcSpawn spawn)
    {
        if (Math.Abs(spawn.Yaw) > ZeroYawEpsilon) return spawn.Yaw;
        if (spawn.Route is { Points.Length: > 0 } route)
            return HeadingAlongRoute(spawn.Position, route);
        return spawn.Yaw;
    }

    static double HeadingAlongRoute(double[] position, NpcRoute route)
    {
        var points = route.Points;
        var at = (position[0], position[1]);
        var nearest = 0;
        var best = double.MaxValue;
        for (var i = 0; i < points.Length; i++)
        {
            var d = (points[i][0] - at.Item1) * (points[i][0] - at.Item1) + (points[i][1] - at.Item2) * (points[i][1] - at.Item2);
            if (d < best) { best = d; nearest = i; }
        }
        var next = (nearest + 1) % points.Length;
        if (route.Traverse.Equals("TwoWay", StringComparison.OrdinalIgnoreCase) && points.Length > 1)
        {
            var prev = (nearest + points.Length - 1) % points.Length;
            var toNext = SkillMoves.Facing(new Vector3d(at.Item1, at.Item2, position[2]), new Vector3d(points[next][0], points[next][1], points[next][2]));
            var toPrev = SkillMoves.Facing(new Vector3d(at.Item1, at.Item2, position[2]), new Vector3d(points[prev][0], points[prev][1], points[prev][2]));
            return AngleDelta(toNext, toPrev) <= 90 ? toNext : toPrev;
        }
        return SkillMoves.Facing(new Vector3d(at.Item1, at.Item2, position[2]), new Vector3d(points[next][0], points[next][1], points[next][2]));
    }

    /// <summary>
    /// VeilJewel and similar props apply their NpcData skill's appear abnormal (ported SkillAbnormal rows, e.g. 12390900).
    /// </summary>
    public static IReadOnlyList<AbnormalWire>? SpawnAppearAbnormals(int entityKey, Vector3d position, IReadOnlyList<int> skills, GameData data, bool airMonster)
    {
        if (airMonster) return null;
        foreach (var skillId in skills)
        {
            if (!data.NpcAppearBuffSkill(skillId)) continue;
            var row = PortedSkillAbnormals.NpcRows(skillId).FirstOrDefault();
            if (row.Abnormal == 0) continue;
            return
            [
                new AbnormalWire(1, row.Abnormal, -1, Target.PermanentExpiry, CasterKey: entityKey, Level: (byte)row.Level,
                    RangeBase: position),
            ];
        }
        return null;
    }

    static double AngleDelta(double a, double b) => Math.Abs(GamePackets.PyMod(a - b + 180, 360) - 180);

    static IEnumerable<AbnormalWire> MergeAbnormals(IReadOnlyList<AbnormalWire>? baseList, IReadOnlyList<AbnormalWire>? extra)
    {
        if (baseList is { Count: > 0 })
            foreach (var a in baseList) yield return a;
        if (extra is { Count: > 0 })
            foreach (var a in extra) yield return a;
    }

    public static IReadOnlyList<AbnormalWire>? MergeAppearAbnormals(IReadOnlyList<AbnormalWire>? existing, IReadOnlyList<AbnormalWire>? extra) =>
        MergeAbnormals(existing, extra).ToList() is { Count: > 0 } merged ? merged : existing;
}