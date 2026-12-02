using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace TarkovSurvival
{
    public enum FoundationEdge { North, East, South, West }

    [DataContract(Name = "FoundationDoorway")]
    public sealed class FoundationEdgePiece
    {
        private const float Height = 2.25f;
        private const float OpeningHeight = 2.02f;
        private const float OpeningWidth = 1.08f;
        private const float FrameDepth = .14f;
        private const float DoorWidth = 1.04f;
        private const float DoorDepth = .08f;
        public const float RoofThickness = .14f;
        // A second storey stands on the roof of the first: walls start on the roof's top surface.
        public const float StoreyHeight = Height + RoofThickness;

        public static EdgePiecePart RoofBounds(WorldPosition foundation) => RoofBounds(foundation, 0);

        public static EdgePiecePart RoofBounds(WorldPosition foundation, int level) => new EdgePiecePart
        {
            X = foundation.X, Y = foundation.Y + BaseMarkerStore.FoundationHeight + Height + RoofThickness * .5f + level * StoreyHeight,
            Z = foundation.Z, Width = BaseMarkerStore.FoundationWidth, Height = RoofThickness,
            Depth = BaseMarkerStore.FoundationWidth
        };

        public static bool CanSupportRoof(WorldPosition foundation, IEnumerable<FoundationEdgePiece> pieces) => CanSupportRoof(foundation, pieces, 0, null);

        public static bool CanSupportRoof(WorldPosition foundation, IEnumerable<FoundationEdgePiece> pieces, int level) => CanSupportRoof(foundation, pieces, level, null);

        // Corner pillars: a log pillar standing in a corner of the deck (or of the roof, for the upper storey) carries the
        // roof there. The four corners are numbered 0-3: bit 0 = east side, bit 1 = north side. A pillar stands just inside
        // the corner, clear of the walls that meet there.
        public const float PillarInset = .18f;
        public const float PillarSnapRange = .7f;

        public static WorldPosition PillarSpot(WorldPosition foundation, int corner, int level)
        {
            float reach = BaseMarkerStore.FoundationWidth * .5f - PillarInset;
            return new WorldPosition
            {
                Map = foundation.Map,
                X = foundation.X + ((corner & 1) != 0 ? reach : -reach),
                Y = foundation.Y + BaseMarkerStore.FoundationHeight + level * StoreyHeight,
                Z = foundation.Z + ((corner & 2) != 0 ? reach : -reach)
            };
        }

        public static bool PillarAt(WorldPosition foundation, int corner, int level, IEnumerable<WorldPosition> pillars)
        {
            if (pillars == null) return false;
            var spot = PillarSpot(foundation, corner, level);
            foreach (var pillar in pillars)
                if (pillar != null && pillar.Map == spot.Map && Math.Abs(pillar.X - spot.X) < .12f && Math.Abs(pillar.Z - spot.Z) < .12f &&
                    Math.Abs(pillar.Y - spot.Y) < .15f)
                    return true;
            return false;
        }

        // A roof rests on two opposite edges of its storey. An edge carries it when a wall, doorway or window stands on
        // it, or when a pillar stands in both of its corners - so four corner pillars hold a roof with no walls at all,
        // and one wall plus the two pillars across from it do as well. A piece counts by where it stands, not by which
        // foundation it was built from: the piece on an edge shared by two foundations is saved under only one of them,
        // yet it holds up the roof on both sides (an inner room whose doorways were all placed from the neighbouring
        // rooms could not be roofed).
        public static bool CanSupportRoof(WorldPosition foundation, IEnumerable<FoundationEdgePiece> pieces, int level, IEnumerable<WorldPosition> pillars) =>
            CanSupportRoof(foundation, pieces, level, pillars, null);

        // otherWalls: full-height walls standing on an edge that are saved elsewhere - the wall of a triangle foundation
        // built against this one. On the ground storey they carry this roof like any other wall.
        public static bool CanSupportRoof(WorldPosition foundation, IEnumerable<FoundationEdgePiece> pieces, int level, IEnumerable<WorldPosition> pillars, IEnumerable<WorldPosition> otherWalls)
        {
            if (foundation == null) return false;
            var standing = new List<FoundationEdgePiece>();
            foreach (var piece in pieces)
                if (piece != null && piece.Level == level && !piece.IsHalf && piece.Position != null && piece.Position.Map == foundation.Map)
                    standing.Add(piece);
            int corners = 0;
            for (int corner = 0; corner < 4; corner++)
                if (PillarAt(foundation, corner, level, pillars)) corners |= 1 << corner;
            int supported = 0;
            foreach (FoundationEdge edge in Enum.GetValues(typeof(FoundationEdge)))
            {
                // North: corners 2,3. East: 1,3. South: 0,1. West: 0,2.
                int ends = edge == FoundationEdge.North ? 12 : edge == FoundationEdge.East ? 10 : edge == FoundationEdge.South ? 3 : 5;
                if ((corners & ends) == ends) { supported |= 1 << (int)edge; continue; }
                var spot = OnEdge(foundation, edge, level);
                if (level == 0 && otherWalls != null)
                {
                    bool shared = false;
                    foreach (var wall in otherWalls) if (wall != null && TriangleFoundation.SameEdge(wall, spot)) { shared = true; break; }
                    if (shared) { supported |= 1 << (int)edge; continue; }
                }
                foreach (var piece in standing)
                    if (Math.Abs(piece.Position.X - spot.X) < .05f && Math.Abs(piece.Position.Z - spot.Z) < .05f &&
                        Math.Abs(piece.Position.Y - spot.Y) < .05f)
                    { supported |= 1 << (int)edge; break; }
            }
            const int northSouth = (1 << (int)FoundationEdge.North) | (1 << (int)FoundationEdge.South);
            const int eastWest = (1 << (int)FoundationEdge.East) | (1 << (int)FoundationEdge.West);
            return (supported & northSouth) == northSouth || (supported & eastWest) == eastWest;
        }

        [DataMember(IsRequired = true)] public string Id { get; set; }
        [DataMember(IsRequired = true)] public string FoundationId { get; set; }
        [DataMember(IsRequired = true)] public FoundationEdge Edge { get; set; }
        [DataMember(IsRequired = true)] public WorldPosition Position { get; set; }
        [DataMember(EmitDefaultValue = false)] public string DoorId { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool IsOpen { get; set; }
        // An open door swings into the building (away from a player standing outside) instead of out.
        [DataMember(EmitDefaultValue = false)] public bool OpenInward { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool IsWall { get; set; }
        // Window frame (wall with a window opening); its DoorId/IsOpen describe the wooden shutter.
        [DataMember(EmitDefaultValue = false)] public bool IsWindow { get; set; }
        // Half (low) wall: a 1.1 m board wall - a railing, a counter or a parapet. It does not hold up a roof.
        [DataMember(EmitDefaultValue = false)] public bool IsHalf { get; set; }
        public const float HalfHeight = 1.1f;
        // 0 = on the foundation, 1 = second storey standing on the foundation's roof.
        [DataMember(EmitDefaultValue = false)] public int Level { get; set; }
        private const float FullWindowWidth = .9f, FullSillHeight = .95f, FullWindowTop = 1.85f;
        // Hatch wall: a wall with a small square hatch (0.5 x 0.45 m at chest height) - a lookout or shooting port; its
        // DoorId/IsOpen describe the little wooden hatch, fitted like a shutter.
        [DataMember(EmitDefaultValue = false)] public bool IsHatch { get; set; }
        // Wooden window bars (Rust): fixed bars in a window frame instead of a shutter - you can see and shoot out,
        // nobody climbs in.
        [DataMember(EmitDefaultValue = false)] public bool HasBars { get; set; }
        // Runtime only (never saved): a ground-floor doorway between a room and a stairwell is built wider (1.56 m instead
        // of 1.08 m) so a player can step from the doorway straight onto the first flight of U-stairs without hitting the
        // upper flight overhead. The game sets it from the stairs next to the doorway; saves are unchanged.
        [IgnoreDataMember] public bool IntoStairwell { get; set; }
        // Reinforced (Dec 2): a full wall braced with three logs across its outer face. Bullets do not pass it.
        [DataMember(EmitDefaultValue = false)] public bool IsReinforced { get; set; }

        public IEnumerable<EdgePiecePart> BraceParts()
        {
            if (!IsWall || IsHalf) yield break;
            float width = BaseMarkerStore.FoundationWidth - FrameDepth;
            foreach (float bottom in new[] { .32f, 1.04f, 1.76f })
                yield return Part(0, bottom, FrameDepth * .5f + .035f, width, .16f, .07f);
        }
        public const float StairwellOpeningWidth = 1.56f;
        private float Opening => IntoStairwell && !IsWall && !IsWindow && Level == 0 ? StairwellOpeningWidth : OpeningWidth;
        private float LeafWidth => Opening - (OpeningWidth - DoorWidth);
        // ...and its lintel sits higher (2.15 m instead of 2.02 m; the wall itself keeps its height), so the head clears it
        // on the second stair.
        public const float StairwellOpeningHeight = 2.15f;
        private float OpenTop => IntoStairwell && !IsWall && !IsWindow && Level == 0 ? StairwellOpeningHeight : OpeningHeight;
        private float WindowWidth => IsHatch ? .5f : FullWindowWidth;
        private float SillHeight => IsHatch ? 1.2f : FullSillHeight;
        private float WindowTop => IsHatch ? 1.65f : FullWindowTop;

        public static WorldPosition OnEdge(WorldPosition foundation, FoundationEdge edge) => OnEdge(foundation, edge, 0);

        public static WorldPosition OnEdge(WorldPosition foundation, FoundationEdge edge, int level)
        {
            float half = BaseMarkerStore.FoundationWidth * .5f;
            var outward = Axis(edge);
            return new WorldPosition
            {
                Map = foundation.Map,
                X = foundation.X + outward.X * half,
                Y = foundation.Y + BaseMarkerStore.FoundationHeight + level * StoreyHeight,
                Z = foundation.Z + outward.Z * half,
                Yaw = (int)edge * 90
            };
        }

        public static FoundationEdge ClosestEdge(float offsetX, float offsetZ)
        {
            if (Math.Abs(offsetX) >= Math.Abs(offsetZ))
                return offsetX >= 0 ? FoundationEdge.East : FoundationEdge.West;
            return offsetZ >= 0 ? FoundationEdge.North : FoundationEdge.South;
        }

        public static WorldPosition AdjacentFoundation(WorldPosition foundation, FoundationEdge edge)
        {
            var axis = Axis(edge);
            return new WorldPosition
            {
                Map = foundation.Map, Y = foundation.Y,
                X = foundation.X + axis.X * BaseMarkerStore.FoundationWidth,
                Z = foundation.Z + axis.Z * BaseMarkerStore.FoundationWidth
            };
        }

        public bool Occupies(WorldPosition other) =>
            other.Map == Position.Map && other.X == Position.X && other.Z == Position.Z &&
            Math.Abs(other.Y - Position.Y) < Height;

        public IEnumerable<EdgePiecePart> StructureParts()
        {
            // Adjacent perpendicular pieces meet at the inside corners without intersecting.
            float width = BaseMarkerStore.FoundationWidth - FrameDepth;
            if (IsWall)
            {
                yield return Part(0, 0, 0, width, IsHalf ? HalfHeight : Height, FrameDepth);
                yield break;
            }
            if (IsWindow)
            {
                float side = (width - WindowWidth) * .5f, sideOffset = (WindowWidth + side) * .5f;
                yield return Part(-sideOffset, 0, 0, side, Height, FrameDepth);
                yield return Part(sideOffset, 0, 0, side, Height, FrameDepth);
                yield return Part(0, 0, 0, WindowWidth, SillHeight, FrameDepth);
                yield return Part(0, WindowTop, 0, WindowWidth, Height - WindowTop, FrameDepth);
                yield break;
            }
            float postWidth = (width - Opening) * .5f;
            float postOffset = (Opening + postWidth) * .5f;
            yield return Part(-postOffset, 0, 0, postWidth, Height, FrameDepth);
            yield return Part(postOffset, 0, 0, postWidth, Height, FrameDepth);
            yield return Part(0, OpenTop, 0, Opening, Height - OpenTop, FrameDepth);
        }

        // Four upright bars and a cross rail across the window opening, in the middle of the frame's depth.
        public IEnumerable<EdgePiecePart> BarParts()
        {
            if (!IsWindow || IsHatch) yield break;
            float height = WindowTop - SillHeight;
            for (int index = 1; index <= 4; index++)
                yield return Part(-WindowWidth * .5f + index * WindowWidth / 5f, SillHeight, 0, .045f, height, .05f);
            yield return Part(0, SillHeight + height * .5f - .025f, 0, WindowWidth, .05f, .06f);
        }

        public EdgePiecePart DoorPart(bool open) => IsWindow
            ? (open ? Part(-(WindowWidth - .05f) * .5f, SillHeight + .01f, (WindowWidth - .02f) * .5f + FrameDepth * .5f, .05f, WindowTop - SillHeight - .02f, WindowWidth - .02f)
                    : Part(0, SillHeight + .01f, FrameDepth * .5f + .03f, WindowWidth - .02f, WindowTop - SillHeight - .02f, .05f))
            : open
            ? Part(-(Opening - DoorDepth) * .5f, .02f, (OpenInward ? -1f : 1f) * LeafWidth * .5f, DoorDepth, OpenTop - .04f, LeafWidth)
            : Part(0, .02f, 0, LeafWidth, OpenTop - .04f, DoorDepth);

        private EdgePiecePart Part(float localX, float bottom, float localZ, float width, float height, float depth)
        {
            var outward = Axis(Edge);
            return new EdgePiecePart
            {
                X = Position.X + outward.Z * localX + outward.X * localZ,
                Y = Position.Y + bottom + height * .5f,
                Z = Position.Z - outward.X * localX + outward.Z * localZ,
                Width = outward.X == 0 ? width : depth,
                Height = height,
                Depth = outward.X == 0 ? depth : width
            };
        }

        internal static (float X, float Z) Axis(FoundationEdge edge)
        {
            switch (edge)
            {
                case FoundationEdge.North: return (0, 1);
                case FoundationEdge.East: return (1, 0);
                case FoundationEdge.South: return (0, -1);
                case FoundationEdge.West: return (-1, 0);
                default: throw new ArgumentOutOfRangeException(nameof(edge));
            }
        }
    }

    public struct EdgePiecePart
    {
        public float X, Y, Z, Width, Height, Depth;

        public bool BlocksStanding(WorldPosition feet, float radius)
        {
            if (feet.Y + .15f >= Y + Height * .5f || feet.Y + 1.8f <= Y - Height * .5f)
                return false;
            var dx = Math.Max(Math.Abs(feet.X - X) - Width * .5f, 0);
            var dz = Math.Max(Math.Abs(feet.Z - Z) - Depth * .5f, 0);
            return dx * dx + dz * dz < radius * radius;
        }
    }
}
