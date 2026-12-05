using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;

namespace TarkovSurvival
{
    // U-shaped wooden stairs filling one square foundation that has no roof (Nov 24): the first flight climbs
    // toward Facing along the left half, a full-width landing turns, the second flight climbs back along the right half
    // and arrives at roof height at the opposite edge, onto the roof of the tile behind (a second storey).
    [DataContract]
    public sealed class FoundationStairs
    {
        public const int Risers = 12;
        public const float Going = .26f;
        public const float FlightWidth = .84f;
        public const int FlightSteps = 5;
        public static float Rise => FoundationEdgePiece.StoreyHeight / Risers;

        [DataMember(IsRequired = true)] public string Id { get; set; }
        [DataMember(IsRequired = true)] public string FoundationId { get; set; }
        [DataMember(IsRequired = true)] public FoundationEdge Facing { get; set; }

        // Solid step blocks (deck to tread top) in world space: 5 steps, the landing, 5 steps.
        public IEnumerable<EdgePiecePart> Blocks(WorldPosition foundation)
        {
            float half = (BaseMarkerStore.FoundationWidth - .14f) * .5f;      // inside the wall line
            float deck = foundation.Y + BaseMarkerStore.FoundationHeight;
            float start = -half, landingStart = start + FlightSteps * Going;
            float across = half - FlightWidth * .5f;
            for (int step = 1; step <= FlightSteps; step++)
                yield return Part(foundation, deck, start + Going * (step - .5f), -across, Going, FlightWidth, step * Rise);
            yield return Part(foundation, deck, (landingStart + half) * .5f, 0, half - landingStart, half * 2, (FlightSteps + 1) * Rise);
            for (int index = 0; index < FlightSteps; index++)
                yield return Part(foundation, deck, landingStart - Going * (index + .5f), across, Going, FlightWidth, (FlightSteps + 2 + index) * Rise);
        }

        // The exit: where the second flight arrives (the back edge, right half), at roof height.
        public WorldPosition Exit(WorldPosition foundation)
        {
            var (fx, fz) = FoundationEdgePiece.Axis(Facing);
            float half = BaseMarkerStore.FoundationWidth * .5f;
            float across = (BaseMarkerStore.FoundationWidth - .14f) * .5f - FlightWidth * .5f;
            return new WorldPosition { Map = foundation.Map, Y = foundation.Y + BaseMarkerStore.FoundationHeight + FoundationEdgePiece.StoreyHeight,
                X = foundation.X - fx * half + fz * across, Z = foundation.Z - fz * half - fx * across };
        }

        private EdgePiecePart Part(WorldPosition foundation, float deck, float along, float side, float alongSize, float sideSize, float top)
        {
            var (fx, fz) = FoundationEdgePiece.Axis(Facing);
            // right-hand side of the facing direction: (fz, -fx)
            return new EdgePiecePart
            {
                X = foundation.X + fx * along + fz * side,
                Z = foundation.Z + fz * along - fx * side,
                Y = deck + top * .5f, Height = top,
                Width = fx != 0 ? alongSize : sideSize,
                Depth = fx != 0 ? sideSize : alongSize
            };
        }

        // Surface height of the stairs at a point (for saved-position checks), if the point is over a block.
        public bool TrySurfaceHeight(WorldPosition foundation, float x, float z, out float height)
        {
            height = float.NegativeInfinity;
            foreach (var block in Blocks(foundation))
                if (Math.Abs(x - block.X) <= block.Width * .5f && Math.Abs(z - block.Z) <= block.Depth * .5f)
                    height = Math.Max(height, block.Y + block.Height * .5f);
            return !float.IsNegativeInfinity(height);
        }
    }

    // Triangle foundations (Nov 24): equilateral 2 m decks that snap onto any edge of a square foundation or of
    // another triangle. Position is the centroid; Yaw is the direction (degrees, 0 = north, 90 = east) from the edge
    // it was snapped to toward its apex.
    public static class TriangleFoundation
    {
        public const float Side = 2f;
        public static readonly float Inradius = Side / (2f * (float)Math.Sqrt(3));
        public static readonly float Circumradius = Side / (float)Math.Sqrt(3);

        public static (float X, float Z) Direction(float yaw)
        {
            double radians = yaw * Math.PI / 180.0;
            return ((float)Math.Sin(radians), (float)Math.Cos(radians));
        }

        public static float Normalize(float yaw)
        {
            float value = (float)Math.Round(yaw) % 360f;
            return value < 0 ? value + 360f : value;
        }

        // Corners (x, z) of a triangle.
        public static IEnumerable<(float X, float Z)> Corners(WorldPosition triangle)
        {
            for (int index = 0; index < 3; index++)
            {
                var (dx, dz) = Direction(triangle.Yaw + index * 120f);
                yield return (triangle.X + dx * Circumradius, triangle.Z + dz * Circumradius);
            }
        }

        // Corner pillars on a triangle deck (Dec 3): corner c (0 = apex, 1 and 2 as in Corners) moved in along its bisector
        // so a 20 cm post stays on the deck - twice the square deck's inset, because a triangle's corner is only 60 degrees.
        public static WorldPosition PillarSpot(WorldPosition triangle, int corner)
        {
            var (cx, cz) = Corners(triangle).ElementAt(corner);
            float dx = triangle.X - cx, dz = triangle.Z - cz, length = (float)Math.Sqrt(dx * dx + dz * dz);
            float inset = FoundationEdgePiece.PillarInset * 2f;
            return new WorldPosition { Map = triangle.Map, X = cx + dx / length * inset, Z = cz + dz / length * inset,
                Y = triangle.Y + BaseMarkerStore.FoundationHeight };
        }

        // The two corners at the ends of edge index (0 = back, 1 and 2 = sides; see EdgeMidpoint).
        public static (int, int) EdgeCorners(int index) => index == 0 ? (1, 2) : index == 1 ? (0, 1) : (0, 2);

        public static bool PillarAt(WorldPosition triangle, int corner, IEnumerable<WorldPosition> pillars)
        {
            if (pillars == null) return false;
            var spot = PillarSpot(triangle, corner);
            foreach (var pillar in pillars)
                if (pillar != null && pillar.Map == spot.Map && Math.Abs(pillar.X - spot.X) < .12f && Math.Abs(pillar.Z - spot.Z) < .12f && Math.Abs(pillar.Y - spot.Y) < .15f)
                    return true;
            return false;
        }

        // Outward edge normals (yaw) of a triangle: the back edge and the two side edges.
        public static IEnumerable<float> EdgeYaws(float yaw)
        {
            yield return Normalize(yaw + 180f);
            yield return Normalize(yaw + 60f);
            yield return Normalize(yaw - 60f);
        }

        // Midpoint of a triangle edge (0 = back, 1 and 2 = sides) at deck top; Yaw = the edge's outward normal.
        public static WorldPosition EdgeMidpoint(WorldPosition triangle, int index)
        {
            float normal = EdgeYaws(triangle.Yaw).ElementAt(index);
            var (nx, nz) = Direction(normal);
            return new WorldPosition { Map = triangle.Map, X = triangle.X + nx * Inradius, Z = triangle.Z + nz * Inradius,
                Y = triangle.Y + BaseMarkerStore.FoundationHeight, Yaw = normal };
        }

        // The triangle edge closest to a point (by direction from the centroid).
        public static int ClosestEdge(WorldPosition triangle, float x, float z)
        {
            int best = 0; float bestDistance = float.MaxValue;
            for (int index = 0; index < 3; index++)
            {
                var mid = EdgeMidpoint(triangle, index);
                float distance = (mid.X - x) * (mid.X - x) + (mid.Z - z) * (mid.Z - z);
                if (distance < bestDistance) { bestDistance = distance; best = index; }
            }
            return best;
        }

        public static bool SameEdge(WorldPosition a, WorldPosition b) => a.Map == b.Map && Math.Abs(a.Y - b.Y) < .3f &&
            Math.Abs(a.X - b.X) < .1f && Math.Abs(a.Z - b.Z) < .1f;

        // Every place a triangle can snap: onto the four edges of each square foundation and the three of each triangle.
        public static IEnumerable<WorldPosition> Snaps(IEnumerable<Building> squares, IEnumerable<Building> triangles)
        {
            foreach (var square in squares)
                foreach (FoundationEdge edge in Enum.GetValues(typeof(FoundationEdge)))
                {
                    var (ax, az) = FoundationEdgePiece.Axis(edge);
                    float distance = BaseMarkerStore.FoundationWidth * .5f + Inradius;
                    yield return new WorldPosition { Map = square.Position.Map, Y = square.Position.Y,
                        X = square.Position.X + ax * distance, Z = square.Position.Z + az * distance, Yaw = (int)edge * 90 };
                }
            foreach (var triangle in triangles)
                foreach (float normal in EdgeYaws(triangle.Position.Yaw))
                {
                    var (nx, nz) = Direction(normal);
                    yield return new WorldPosition { Map = triangle.Position.Map, Y = triangle.Position.Y,
                        X = triangle.Position.X + nx * Inradius * 2f, Z = triangle.Position.Z + nz * Inradius * 2f, Yaw = normal };
                }
        }

        // A triangle overlaps a square foundation/floor or another triangle (centre-distance test; snapped neighbours
        // sit exactly at 1 + r from a square and 2r from a triangle).
        public static bool Overlaps(WorldPosition candidate, IEnumerable<Building> squares, IEnumerable<Building> triangles)
        {
            bool Near(WorldPosition other, float limit) => other.Map == candidate.Map && Math.Abs(other.Y - candidate.Y) < 1f &&
                Math.Sqrt((other.X - candidate.X) * (other.X - candidate.X) + (other.Z - candidate.Z) * (other.Z - candidate.Z)) < limit;
            return squares.Any(square => Near(square.Position, BaseMarkerStore.FoundationWidth * .5f + Inradius - .05f)) ||
                triangles.Any(triangle => Near(triangle.Position, Inradius * 2f - .05f));
        }

        public static bool IsSnapped(WorldPosition candidate, IEnumerable<Building> squares, IEnumerable<Building> triangles) =>
            Snaps(squares, triangles).Any(snap => snap.Map == candidate.Map && Math.Abs(snap.X - candidate.X) < .01f &&
                Math.Abs(snap.Z - candidate.Z) < .01f && Math.Abs(snap.Y - candidate.Y) < .01f &&
                Math.Abs(Normalize(snap.Yaw) - Normalize(candidate.Yaw)) < .5f);
    }

    // Structural stability shown in the placement hint (Nov 24): a simple, honest score - ground pieces 100%,
    // foundations on legs lose 10% per 0.5 m of leg, second-storey pieces 75%, floors bridging a gap 85%.
    public static class Stability
    {
        public static int Foundation(float legLength) => Math.Max(40, 100 - (int)Math.Round(Math.Max(0f, legLength) / .5f) * 10);
        public static int Level(int level) => level == 0 ? 100 : 75;
        public const int Floor = 85;
        public static string Text(int percent) => " Stability " + percent + "%.";
    }
}
