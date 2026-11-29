using System;

namespace TarkovSurvival
{
    public interface IArrivalTerrain
    {
        string LoadedMap { get; }

        // Return a walkable floor near the expected height. Reject excessive drops and steep slopes.
        bool TryGetFeetHeight(float x, float expectedY, float z, out float height);

        // Check a standing player capsule against level, structure and actor collision.
        bool CanStandAt(WorldPosition position);
    }

    public static class ArrivalResolver
    {
        private const int Rings = 4;
        private const int Directions = 8;
        private const float Step = 0.75f;

        public static bool TryResolve(IArrivalTerrain terrain, WorldPosition preferred,
                                      WorldPosition fallback, out WorldPosition destination)
        {
            if (terrain == null)
                throw new ArgumentNullException(nameof(terrain));
            destination = null;
            if (preferred?.IsValid != true || preferred.Map != terrain.LoadedMap)
                return false;

            if (TryCandidate(terrain, preferred, preferred.X, preferred.Z, out destination))
                return true;

            for (int ring = 1; ring <= Rings; ring++)
            {
                for (int direction = 0; direction < Directions; direction++)
                {
                    double angle = direction * (Math.PI * 2 / Directions);
                    float x = preferred.X + (float)(Math.Cos(angle) * ring * Step);
                    float z = preferred.Z + (float)(Math.Sin(angle) * ring * Step);
                    if (TryCandidate(terrain, preferred, x, z, out destination))
                        return true;
                }
            }

            return fallback?.IsValid == true && fallback.Map == terrain.LoadedMap &&
                   TryCandidate(terrain, fallback, fallback.X, fallback.Z, out destination);
        }

        // Wider search (Claude, Nov 24) when nothing near the saved spot can be stood on (saved over water, on a rock, on
        // something that has gone): rings 1.5 m apart out to maxRadius, 16 directions, and at each spot floors from
        // 8 m below to 4 m above the saved height. Returns the nearest spot (smallest ring, then smallest height change).
        public static readonly float[] HeightOffsets = { 0f, -1f, 1f, -2f, 2f, -3f, 3f, -4f, 4f, -6f, -8f };
        public const float NearestStep = 1.5f;

        public static bool TryResolveNearest(IArrivalTerrain terrain, WorldPosition preferred, float maxRadius,
                                             out WorldPosition destination, out float distance)
        {
            if (terrain == null)
                throw new ArgumentNullException(nameof(terrain));
            destination = null; distance = 0;
            if (preferred?.IsValid != true || preferred.Map != terrain.LoadedMap || maxRadius < 0)
                return false;
            for (float radius = 0; radius <= maxRadius + .001f; radius += NearestStep)
            {
                int directions = radius == 0 ? 1 : 16;
                WorldPosition best = null; float bestRise = float.MaxValue;
                for (int direction = 0; direction < directions; direction++)
                {
                    double angle = direction * (Math.PI * 2 / directions);
                    float x = preferred.X + (float)(Math.Cos(angle) * radius);
                    float z = preferred.Z + (float)(Math.Sin(angle) * radius);
                    foreach (float offset in HeightOffsets)
                    {
                        var anchor = new WorldPosition { Map = preferred.Map, X = preferred.X, Y = preferred.Y + offset, Z = preferred.Z, Yaw = preferred.Yaw };
                        if (!TryCandidate(terrain, anchor, x, z, out var found)) continue;
                        float rise = Math.Abs(found.Y - preferred.Y);
                        if (rise < bestRise) { best = found; bestRise = rise; }
                        break;
                    }
                }
                if (best != null)
                {
                    destination = best;
                    distance = (float)Math.Sqrt((best.X - preferred.X) * (best.X - preferred.X) + (best.Z - preferred.Z) * (best.Z - preferred.Z));
                    return true;
                }
            }
            return false;
        }

        private static bool TryCandidate(IArrivalTerrain terrain, WorldPosition anchor, float x, float z,
                                         out WorldPosition destination)
        {
            destination = null;
            if (!terrain.TryGetFeetHeight(x, anchor.Y, z, out float height))
                return false;

            var position = new WorldPosition { Map = anchor.Map, X = x, Y = height, Z = z, Yaw = anchor.Yaw };
            if (!position.IsValid || !terrain.CanStandAt(position))
                return false;

            destination = position;
            return true;
        }
    }
}
