using System;
using System.Text.RegularExpressions;

namespace TarkovSurvival
{
    public static class TreeHarvestGeometry
    {
        private static readonly Regex TreeName = new Regex(
            @"(?:^|[^a-z])(?:tree|pine|spruce|fir|birch|aspen|ash|oak|larch|poplar|filbert)(?:[^a-z]|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex NonTreeName = new Regex(
            @"(?:^|[^a-z])(?:branch|stump|impostor|grate|planter)(?:[^a-z]|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static bool IsTree(string name) => !string.IsNullOrEmpty(name) &&
            TreeName.IsMatch(name) && !NonTreeName.IsMatch(name);

        public static bool TryIntersectTrunk((float X, float Y, float Z) origin, (float X, float Y, float Z) direction,
                                             (float X, float Y, float Z) feet, float height, float radius,
                                             float maxDistance, out float depth)
        {
            depth = 0;
            float start = .05f;
            float end = maxDistance;
            const float parallel = 1e-6f;
            float bottom = feet.Y + .1f;
            float top = feet.Y + height;
            if (Math.Abs(direction.Y) < parallel)
            {
                if (origin.Y < bottom || origin.Y > top)
                    return false;
            }
            else
            {
                float first = (bottom - origin.Y) / direction.Y;
                float second = (top - origin.Y) / direction.Y;
                start = Math.Max(start, Math.Min(first, second));
                end = Math.Min(end, Math.Max(first, second));
            }

            float x = origin.X - feet.X;
            float z = origin.Z - feet.Z;
            float a = direction.X * direction.X + direction.Z * direction.Z;
            float c = x * x + z * z - radius * radius;
            if (a < parallel)
            {
                if (c > 0)
                    return false;
            }
            else
            {
                float halfB = x * direction.X + z * direction.Z;
                float discriminant = halfB * halfB - a * c;
                if (discriminant < 0)
                    return false;
                float offset = (float)Math.Sqrt(discriminant);
                start = Math.Max(start, (-halfB - offset) / a);
                end = Math.Min(end, (-halfB + offset) / a);
            }
            if (start > end)
                return false;
            depth = start;
            return true;
        }
    }
}
