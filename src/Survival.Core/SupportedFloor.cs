using System;
using System.Collections.Generic;
using System.Linq;

namespace TarkovSurvival
{
    // A single tile may bridge two opposing foundations. Floors do not recursively
    // support other floors, so a chain cannot extend indefinitely over empty space.
    public static class SupportedFloor
    {
        public const float Thickness = .14f;

        public static EdgePiecePart Bounds(WorldPosition position) => new EdgePiecePart
        {
            X = position.X, Y = position.Y + BaseMarkerStore.FoundationHeight - Thickness * .5f,
            Z = position.Z, Width = BaseMarkerStore.FoundationWidth, Height = Thickness,
            Depth = BaseMarkerStore.FoundationWidth
        };

        public static bool HasSupport(WorldPosition position, IEnumerable<Building> foundations)
        {
            if (position?.IsValid != true) return false;
            var anchors = foundations.Where(piece => piece.Kind == "foundation" &&
                piece.Position.Map == position.Map && Math.Abs(piece.Position.Y - position.Y) < .01f).ToArray();
            return Opposite(position, anchors, FoundationEdge.North, FoundationEdge.South) ||
                Opposite(position, anchors, FoundationEdge.East, FoundationEdge.West);
        }

        private static bool Opposite(WorldPosition position, Building[] anchors, FoundationEdge first, FoundationEdge second) =>
            HasAnchor(FoundationEdgePiece.AdjacentFoundation(position, first), anchors) &&
            HasAnchor(FoundationEdgePiece.AdjacentFoundation(position, second), anchors);

        private static bool HasAnchor(WorldPosition position, Building[] anchors) => anchors.Any(piece =>
            Math.Abs(piece.Position.X - position.X) < .01f && Math.Abs(piece.Position.Z - position.Z) < .01f);
    }
}
