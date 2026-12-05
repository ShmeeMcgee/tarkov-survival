using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace TarkovSurvival
{
    public sealed class BaseMarkerStore
    {
        private readonly string path;

        public BaseMarkerStore(string directory, string profileId)
        {
            if (!IsTarkovId(profileId))
                throw new ArgumentException("A Tarkov profile ID is required.", nameof(profileId));
            path = Path.Combine(Path.GetFullPath(directory), profileId.ToLowerInvariant() + ".json");
        }

        public int LoadWood()
        {
            if (!Directory.Exists(Path.GetDirectoryName(path)))
                return 0;
            using (Lock())
                return Read()?.Wood ?? 0;
        }

        public WorldPosition Load()
        {
            if (!Directory.Exists(Path.GetDirectoryName(path)))
                return null;
            using (Lock())
                return Read()?.Position;
        }

        public void Save(WorldPosition position)
        {
            if (position?.IsValid != true)
                throw new ArgumentException("The marker needs a finite world position.", nameof(position));
            Change(marker =>
            {
                marker.Position = position;
                marker.IsBedroll = false;
            });
        }

        public WorldPosition LoadBedroll()
        {
            if (!Directory.Exists(Path.GetDirectoryName(path)))
                return null;
            using (Lock())
            {
                var marker = Read();
                var allowed = marker?.Bedrolls.Where(bed => Rules.AllowsBuilding(bed.Position.Map)).ToArray();
                return allowed?.FirstOrDefault(bed => bed.Id == marker.ActiveBedrollId)?.Position ?? allowed?.LastOrDefault()?.Position;
            }
        }

        public IReadOnlyList<Building> LoadBedrolls()
        {
            if (!Directory.Exists(Path.GetDirectoryName(path))) return Array.Empty<Building>();
            using (Lock()) return Read()?.Bedrolls.Where(bed => Rules.AllowsBuilding(bed.Position.Map)).ToArray() ?? Array.Empty<Building>();
        }

        public const int MaximumBedrollNameLength = 40;
        public static bool ValidBedrollName(string name) => !string.IsNullOrWhiteSpace(name) &&
            name.Length <= MaximumBedrollNameLength && name == name.Trim() && !name.Any(char.IsControl);

        public bool RenameBedroll(string id, string name, out string reason)
        {
            string normalized = name?.Trim();
            if (!ValidBedrollName(normalized))
            { reason = "Use a name of 1–40 characters without line breaks."; return false; }
            string failure = null;
            bool changed = Change(marker =>
            {
                var bed = marker.Bedrolls.SingleOrDefault(candidate => candidate.Id == id && Rules.AllowsBuilding(candidate.Position.Map));
                if (bed == null) { failure = "That bedroll is unavailable."; return false; }
                bed.Name = normalized;
                return true;
            });
            reason = failure;
            return changed;
        }

        public IReadOnlyList<Building> LoadFoundations(string map)
        {
            if (!Directory.Exists(Path.GetDirectoryName(path)))
                return Array.Empty<Building>();
            using (Lock())
                return Read()?.Foundations.Where(foundation => foundation.Position.Map == map).ToArray()
                    ?? Array.Empty<Building>();
        }

        public IReadOnlyList<FoundationEdgePiece> LoadEdgePieces(string map)
        {
            if (!Directory.Exists(Path.GetDirectoryName(path)))
                return Array.Empty<FoundationEdgePiece>();
            using (Lock())
                return Read()?.EdgePieces.Where(piece => piece.Position.Map == map).ToArray()
                    ?? Array.Empty<FoundationEdgePiece>();
        }

        public IReadOnlyList<Building> LoadFloors(string map)
        {
            if (!Directory.Exists(Path.GetDirectoryName(path))) return Array.Empty<Building>();
            using (Lock())
                return Read()?.Floors.Where(piece => piece.Position.Map == map).ToArray() ?? Array.Empty<Building>();
        }

        public bool TryPlaceFloor(WorldPosition position, Rules rules, out Building building, out int wood)
        {
            if (position?.IsValid != true) throw new ArgumentException("A floor needs a finite world position.", nameof(position));
            if (!Rules.AllowsBuilding(position.Map)) { building = null; wood = LoadWood(); return false; }
            Building placed = null;
            int total = 0;
            bool succeeded = Change(marker =>
            {
                total = marker.Wood;
                if (!rules.WoodCosts.TryGetValue("floor", out int cost) || total < cost ||
                    !SupportedFloor.HasSupport(position, marker.Foundations) ||
                    marker.Foundations.Concat(marker.Floors).Any(piece => FoundationsOverlap(piece.Position, position)))
                    return false;
                placed = new Building { Id = Guid.NewGuid().ToString("N"), Kind = "floor", Position = position };
                marker.Floors.Add(placed);
                total = marker.Wood -= cost;
                return true;
            });
            building = placed;
            wood = total;
            return succeeded;
        }

        public IReadOnlyList<string> LoadRoofSupports(string map)
        {
            if (!Directory.Exists(Path.GetDirectoryName(path)))
                return Array.Empty<string>();
            using (Lock())
            {
                var marker = Read();
                if (marker == null)
                    return Array.Empty<string>();
                return marker.Foundations.Where(piece => piece.Position.Map == map && marker.RoofSupports.Contains(piece.Id))
                    .Select(piece => piece.Id).ToArray();
            }
        }

        public bool TryPlaceRoof(string foundationId, string map, Rules rules, out int wood)
        {
            if (!Rules.AllowsBuilding(map)) { wood = LoadWood(); return false; }
            int total = 0;
            bool succeeded = Change(marker =>
            {
                total = marker.Wood;
                if (!rules.WoodCosts.TryGetValue("roof", out int cost) || total < cost ||
                    !marker.Foundations.Any(piece => piece.Id == foundationId && piece.Position.Map == map) ||
                    marker.RoofSupports.Contains(foundationId) || marker.Stairs.Any(stairs => stairs.FoundationId == foundationId) ||
                    !FoundationEdgePiece.CanSupportRoof(marker.Foundations.First(piece => piece.Id == foundationId).Position, marker.EdgePieces, 0, Pillars(marker), TriWalls(marker)))
                    return false;
                marker.RoofSupports.Add(foundationId);
                total = marker.Wood -= cost;
                return true;
            });
            wood = total;
            return succeeded;
        }

        public IReadOnlyList<string> LoadUpperRoofs(string map)
        {
            if (!Directory.Exists(Path.GetDirectoryName(path))) return Array.Empty<string>();
            using (Lock())
            {
                var marker = Read();
                if (marker == null) return Array.Empty<string>();
                return marker.Foundations.Where(piece => piece.Position.Map == map && marker.UpperRoofs.Contains(piece.Id)).Select(piece => piece.Id).ToArray();
            }
        }

        // Second-storey roof: needs the first roof (the upper floor) and upper walls/doorways/windows on two opposite edges.
        public bool TryPlaceUpperRoof(string foundationId, string map, Rules rules, out int wood)
        {
            if (!Rules.AllowsBuilding(map)) { wood = LoadWood(); return false; }
            int total = 0;
            bool succeeded = Change(marker =>
            {
                total = marker.Wood;
                if (!rules.WoodCosts.TryGetValue("roof", out int cost) || total < cost ||
                    !marker.Foundations.Any(piece => piece.Id == foundationId && piece.Position.Map == map) ||
                    !marker.RoofSupports.Contains(foundationId) || marker.UpperRoofs.Contains(foundationId) ||
                    !FoundationEdgePiece.CanSupportRoof(marker.Foundations.First(piece => piece.Id == foundationId).Position, marker.EdgePieces, 1, Pillars(marker), TriWalls(marker)) || marker.PitchedRoofs.Contains(foundationId + "|0"))
                    return false;
                marker.UpperRoofs.Add(foundationId);
                total = marker.Wood -= cost;
                return true;
            });
            wood = total;
            return succeeded;
        }

        public IReadOnlyList<Building> LoadDeployables(string map)
        {
            if (!Directory.Exists(Path.GetDirectoryName(path))) return Array.Empty<Building>();
            using (Lock())
                return Read()?.Deployables.Where(piece => piece.Position.Map == map).ToArray() ?? Array.Empty<Building>();
        }

        // Furniture, lights, signs, barricades, pillars: any kind in Deployable.Kinds, quarter-turn yaw, not overlapping
        // another deployable (rugs lie under things and never count). Signs carry their text.
        public bool TryPlaceDeployable(string kind, WorldPosition position, string name, Rules rules, out Building building, out int wood, out string reason)
        {
            if (position?.IsValid != true) throw new ArgumentException("A deployable needs a finite world position.", nameof(position));
            Building placed = null; string why = null;
            if (!Deployable.Kinds.Contains(kind)) { building = null; wood = LoadWood(); reason = "Unknown piece."; return false; }
            if (!Rules.AllowsBuilding(position.Map)) { building = null; wood = LoadWood(); reason = Rules.BuildingMapMessage; return false; }
            if (kind == "sign" && !Deployable.ValidSignText(name)) { building = null; wood = LoadWood(); reason = "Give the sign a name (up to " + Deployable.MaximumSignLength + " characters)."; return false; }
            int total = 0;
            bool succeeded = Change(marker =>
            {
                total = marker.Wood;
                if (!rules.WoodCosts.TryGetValue(kind, out int cost)) { why = "That piece is not available."; return false; }
                var candidate = new Building { Id = Guid.NewGuid().ToString("N"), Kind = kind, Name = kind == "sign" ? name.Trim() : null,
                    Position = new WorldPosition { Map = position.Map, X = position.X, Y = position.Y, Z = position.Z, Yaw = Deployable.Quarter(position.Yaw) * 90 } };
                if (kind != "rug" && marker.Deployables.Any(other => other.Kind != "rug" && Deployable.Overlaps(other, candidate))) { why = "Another piece is in the way."; return false; }
                if (total < cost) { why = "You need " + cost + " wood."; return false; }
                marker.Deployables.Add(candidate);
                placed = candidate;
                total = marker.Wood -= cost;
                return true;
            });
            building = placed; wood = total; reason = succeeded ? null : why ?? "That piece could not be placed.";
            return succeeded;
        }

        public bool TrySetGateOpen(string gateId, string map, bool open)
        {
            return Change(marker =>
            {
                var gate = marker.Deployables.SingleOrDefault(d => d.Id == gateId && d.Kind == "palisade-gate" && d.Position.Map == map);
                if (gate == null) return false;
                gate.Name = open ? "open" : null;
                return true;
            });
        }

        public IReadOnlyList<string> LoadPitchedRoofs(string map)
        {
            if (!Directory.Exists(Path.GetDirectoryName(path))) return Array.Empty<string>();
            using (Lock())
            {
                var marker = Read();
                if (marker == null) return Array.Empty<string>();
                var here = new HashSet<string>(marker.Foundations.Where(piece => piece.Position.Map == map).Select(piece => piece.Id), StringComparer.Ordinal);
                return marker.PitchedRoofs.Where(key => here.Contains(key.Split('|')[0])).ToArray();
            }
        }

        // A pitched (gable) roof over a flat roof: on the ground-floor roof when nothing stands on it, or on an upper roof.
        public bool TryPlacePitchedRoof(string foundationId, int level, string map, Rules rules, out int wood, out string reason)
        {
            string why = null; int total = 0;
            if (!Rules.AllowsBuilding(map)) { wood = LoadWood(); reason = Rules.BuildingMapMessage; return false; }
            bool succeeded = Change(marker =>
            {
                total = marker.Wood;
                string key = foundationId + "|" + level;
                if (!rules.WoodCosts.TryGetValue("pitched-roof", out int cost)) { why = "Pitched roofs are not available."; return false; }
                if (!marker.Foundations.Any(piece => piece.Id == foundationId && piece.Position.Map == map)) { why = "Aim at a roof you built."; return false; }
                if (level == 0 && !marker.RoofSupports.Contains(foundationId) || level == 1 && !marker.UpperRoofs.Contains(foundationId) || level < 0 || level > 1)
                { why = "A pitched roof goes on top of a finished flat roof."; return false; }
                if (level == 0 && (marker.UpperRoofs.Contains(foundationId) || marker.EdgePieces.Any(piece => piece.FoundationId == foundationId && piece.Level == 1)))
                { why = "An upper storey stands on this roof - put the pitched roof on top of that instead."; return false; }
                if (level == 0 && marker.Ramps.Any(ramp => ramp.FoundationId == foundationId)) { why = "A ramp leads onto this roof."; return false; }
                if (marker.PitchedRoofs.Contains(key)) { why = "This roof is already pitched."; return false; }
                if (total < cost) { why = "You need " + cost + " wood."; return false; }
                marker.PitchedRoofs.Add(key);
                total = marker.Wood -= cost;
                return true;
            });
            wood = total; reason = succeeded ? null : why ?? "The pitched roof could not be built.";
            return succeeded;
        }

        public IReadOnlyList<FoundationStairs> LoadStairs(string map)
        {
            if (!Directory.Exists(Path.GetDirectoryName(path))) return Array.Empty<FoundationStairs>();
            using (Lock())
            {
                var marker = Read();
                if (marker == null) return Array.Empty<FoundationStairs>();
                var here = new HashSet<string>(marker.Foundations.Where(piece => piece.Position.Map == map).Select(piece => piece.Id), StringComparer.Ordinal);
                return marker.Stairs.Where(stairs => here.Contains(stairs.FoundationId)).ToArray();
            }
        }

        // Stairs fill a square foundation that has no roof (the stairwell); one set per foundation.
        public bool TryPlaceStairs(string foundationId, FoundationEdge facing, string map, Rules rules, out FoundationStairs stairs, out int wood, out string reason)
        {
            if (!Enum.IsDefined(typeof(FoundationEdge), facing)) throw new ArgumentException("Stairs need a valid direction.", nameof(facing));
            FoundationStairs placed = null; string why = null;
            if (!Rules.AllowsBuilding(map)) { stairs = null; wood = LoadWood(); reason = Rules.BuildingMapMessage; return false; }
            int total = 0;
            bool succeeded = Change(marker =>
            {
                total = marker.Wood;
                if (!rules.WoodCosts.TryGetValue("stairs", out int cost)) { why = "Stairs are not available."; return false; }
                if (!marker.Foundations.Any(piece => piece.Id == foundationId && piece.Position.Map == map)) { why = "Aim at one of your foundations."; return false; }
                if (marker.RoofSupports.Contains(foundationId)) { why = "Stairs need a foundation without a roof (the stairwell)."; return false; }
                if (marker.Stairs.Any(existing => existing.FoundationId == foundationId)) { why = "This foundation already has stairs."; return false; }
                if (total < cost) { why = "You need " + cost + " wood."; return false; }
                placed = new FoundationStairs { Id = Guid.NewGuid().ToString("N"), FoundationId = foundationId, Facing = facing };
                marker.Stairs.Add(placed);
                total = marker.Wood -= cost;
                return true;
            });
            stairs = placed; wood = total; reason = succeeded ? null : why ?? "The stairs could not be built.";
            return succeeded;
        }

        public IReadOnlyList<Building> LoadTriangles(string map)
        {
            if (!Directory.Exists(Path.GetDirectoryName(path))) return Array.Empty<Building>();
            using (Lock())
                return Read()?.Triangles.Where(piece => piece.Position.Map == map).ToArray() ?? Array.Empty<Building>();
        }

        // A triangle must sit exactly on a snap point (an edge of a square foundation or another triangle) and not overlap.
        public bool TryPlaceTriangle(WorldPosition position, Rules rules, out Building building, out int wood, out string reason)
        {
            if (position?.IsValid != true) throw new ArgumentException("A triangle needs a finite world position.", nameof(position));
            Building placed = null; string why = null;
            if (!Rules.AllowsBuilding(position.Map)) { building = null; wood = LoadWood(); reason = Rules.BuildingMapMessage; return false; }
            int total = 0;
            bool succeeded = Change(marker =>
            {
                total = marker.Wood;
                var squares = marker.Foundations.Where(piece => piece.Position.Map == position.Map).ToArray();
                var triangles = marker.Triangles.Where(piece => piece.Position.Map == position.Map).ToArray();
                if (!rules.WoodCosts.TryGetValue("triangle", out int cost)) { why = "Triangle foundations are not available."; return false; }
                if (!TriangleFoundation.IsSnapped(position, squares, triangles)) { why = "A triangle snaps to the edge of a foundation."; return false; }
                if (TriangleFoundation.Overlaps(position, squares.Concat(marker.Floors), triangles)) { why = "Another foundation is in the way."; return false; }
                if (total < cost) { why = "You need " + cost + " wood."; return false; }
                placed = new Building { Id = Guid.NewGuid().ToString("N"), Kind = "triangle",
                    Position = new WorldPosition { Map = position.Map, X = position.X, Y = position.Y, Z = position.Z, Yaw = TriangleFoundation.Normalize(position.Yaw) } };
                marker.Triangles.Add(placed);
                total = marker.Wood -= cost;
                return true;
            });
            building = placed; wood = total; reason = succeeded ? null : why ?? "The triangle could not be built.";
            return succeeded;
        }

        // Walls on triangle foundation edges (Nov 24): Kind "tri-wall" or "tri-halfwall", Name "<triangle id>|<edge 0-2>",
        // Position the edge midpoint at deck top with Yaw = the outward normal. An edge shared with a square foundation
        // takes one wall only (either kind of piece).
        public IReadOnlyList<Building> LoadTriangleWalls(string map)
        {
            if (!Directory.Exists(Path.GetDirectoryName(path))) return Array.Empty<Building>();
            using (Lock())
                return Read()?.TriangleWalls.Where(piece => piece.Position.Map == map).ToArray() ?? Array.Empty<Building>();
        }

        public bool TryPlaceTriangleWall(string triangleId, int index, string map, bool half, Rules rules, out Building wall, out int wood, out string reason)
        {
            if (string.IsNullOrWhiteSpace(triangleId) || index < 0 || index > 2) throw new ArgumentException("A triangle wall needs a triangle and an edge 0-2.");
            Building placed = null; string why = null; int total = 0;
            if (!Rules.AllowsBuilding(map)) { wall = null; wood = LoadWood(); reason = Rules.BuildingMapMessage; return false; }
            bool succeeded = Change(marker =>
            {
                total = marker.Wood;
                var triangle = marker.Triangles.SingleOrDefault(piece => piece.Id == triangleId && piece.Position.Map == map);
                if (triangle == null) { why = "That triangle foundation no longer exists."; return false; }
                string recipe = half ? "halfwall" : "wall";
                if (!rules.WoodCosts.TryGetValue(recipe, out int cost)) { why = "Walls are not available."; return false; }
                var position = TriangleFoundation.EdgeMidpoint(triangle.Position, index);
                if (marker.TriangleWalls.Any(existing => TriangleFoundation.SameEdge(existing.Position, position)) ||
                    marker.EdgePieces.Any(existing => existing.Level == 0 && TriangleFoundation.SameEdge(existing.Position, position)))
                { why = "There is already a wall on that edge."; return false; }
                if (total < cost) { why = "You need " + cost + " wood."; return false; }
                placed = new Building { Id = Guid.NewGuid().ToString("N"), Kind = half ? "tri-halfwall" : "tri-wall", Name = triangleId + "|" + index, Position = position };
                marker.TriangleWalls.Add(placed);
                total = marker.Wood -= cost;
                return true;
            });
            wall = placed; wood = total; reason = succeeded ? null : why ?? "The wall could not be built.";
            return succeeded;
        }

        // Flat roofs on triangle foundations (Nov 24): held up by two full-height walls (or doorways / window walls)
        // on the triangle's edges - its own triangle walls or a square's edge pieces on a shared edge.
        public IReadOnlyList<string> LoadTriangleRoofs(string map)
        {
            if (!Directory.Exists(Path.GetDirectoryName(path))) return Array.Empty<string>();
            using (Lock())
            {
                var marker = Read();
                if (marker == null) return Array.Empty<string>();
                return marker.TriangleRoofs.Where(id => marker.Triangles.Any(t => t.Id == id && t.Position.Map == map)).ToArray();
            }
        }

        public static int TriangleRoofSupports(Building triangle, IEnumerable<Building> triangleWalls, IEnumerable<FoundationEdgePiece> edgePieces) =>
            TriangleRoofSupports(triangle, triangleWalls, edgePieces, null);

        // An edge of a triangle carries its roof when a full wall stands on it, or (Dec 3) when a pillar stands in both of
        // its corners - like square foundations: three corner pillars hold a triangle roof with no walls.
        public static int TriangleRoofSupports(Building triangle, IEnumerable<Building> triangleWalls, IEnumerable<FoundationEdgePiece> edgePieces, IEnumerable<WorldPosition> pillars)
        {
            int supported = 0;
            var list = pillars?.ToList();
            for (int index = 0; index < 3; index++)
            {
                var edge = TriangleFoundation.EdgeMidpoint(triangle.Position, index);
                var (a, b) = TriangleFoundation.EdgeCorners(index);
                if (triangleWalls.Any(w => w.Kind == "tri-wall" && TriangleFoundation.SameEdge(w.Position, edge)) ||
                    edgePieces.Any(p => p.Level == 0 && !p.IsHalf && TriangleFoundation.SameEdge(p.Position, edge)) ||
                    (list != null && TriangleFoundation.PillarAt(triangle.Position, a, list) && TriangleFoundation.PillarAt(triangle.Position, b, list)))
                    supported++;
            }
            return supported;
        }

        public bool TryPlaceTriangleRoof(string triangleId, string map, Rules rules, out int wood, out string reason)
        {
            string why = null; int total = 0;
            if (!Rules.AllowsBuilding(map)) { wood = LoadWood(); reason = Rules.BuildingMapMessage; return false; }
            bool succeeded = Change(marker =>
            {
                total = marker.Wood;
                var triangle = marker.Triangles.SingleOrDefault(t => t.Id == triangleId && t.Position.Map == map);
                if (triangle == null) { why = "That triangle foundation no longer exists."; return false; }
                if (marker.TriangleRoofs.Contains(triangleId)) { why = "This triangle already has a roof."; return false; }
                if (TriangleRoofSupports(triangle, marker.TriangleWalls, marker.EdgePieces, Pillars(marker)) < 2) { why = "A roof needs two sides of the triangle to rest on: full walls, or a pillar in both corners of a side."; return false; }
                if (!rules.WoodCosts.TryGetValue("triangle-roof", out int cost)) { why = "Triangle roofs are not available."; return false; }
                if (total < cost) { why = "You need " + cost + " wood."; return false; }
                marker.TriangleRoofs.Add(triangleId);
                total = marker.Wood -= cost;
                return true;
            });
            wood = total; reason = succeeded ? null : why ?? "The roof could not be built.";
            return succeeded;
        }

        // Foundation steps (Rust): short wooden steps outside an outer foundation edge, from the ground up to the deck
        // (the client sizes the treads to the drop there). Kind "steps", Name "<foundation>|<edge>", Position = the edge.
        public IReadOnlyList<Building> LoadSteps(string map)
        {
            if (!Directory.Exists(Path.GetDirectoryName(path))) return Array.Empty<Building>();
            using (Lock())
                return Read()?.Steps.Where(piece => piece.Position.Map == map).ToArray() ?? Array.Empty<Building>();
        }

        public bool TryPlaceSteps(string foundationId, FoundationEdge edge, string map, Rules rules, out Building steps, out int wood, out string reason)
        {
            Building placed = null; string why = null; int total = 0;
            if (!Rules.AllowsBuilding(map)) { steps = null; wood = LoadWood(); reason = Rules.BuildingMapMessage; return false; }
            bool succeeded = Change(marker =>
            {
                total = marker.Wood;
                var foundation = marker.Foundations.SingleOrDefault(piece => piece.Id == foundationId && piece.Position.Map == map);
                if (foundation == null) { why = "That foundation no longer exists."; return false; }
                string name = foundationId + "|" + (int)edge;
                if (marker.Steps.Any(piece => piece.Name == name)) { why = "There are already steps on that edge."; return false; }
                var next = FoundationEdgePiece.AdjacentFoundation(foundation.Position, edge);
                if (marker.Foundations.Concat(marker.Floors).Any(piece => piece.Position.Map == map && Math.Abs(piece.Position.X - next.X) < .05f && Math.Abs(piece.Position.Z - next.Z) < .05f &&
                    Math.Abs(piece.Position.Y - foundation.Position.Y) < 1f))
                { why = "Steps go on an outer edge."; return false; }
                var at = FoundationEdgePiece.OnEdge(foundation.Position, edge);
                if (marker.Triangles.Any(t => t.Position.Map == map && Math.Sqrt((t.Position.X - at.X) * (t.Position.X - at.X) + (t.Position.Z - at.Z) * (t.Position.Z - at.Z)) < TriangleFoundation.Inradius + .05f))
                { why = "A triangle foundation is on that edge."; return false; }
                if (!rules.WoodCosts.TryGetValue("steps", out int cost)) { why = "Steps are not available."; return false; }
                if (total < cost) { why = "You need " + cost + " wood."; return false; }
                placed = new Building { Id = Guid.NewGuid().ToString("N"), Kind = "steps", Name = name,
                    Position = new WorldPosition { Map = map, X = at.X, Y = foundation.Position.Y, Z = at.Z, Yaw = (int)edge * 90 } };
                marker.Steps.Add(placed);
                total = marker.Wood -= cost;
                return true;
            });
            steps = placed; wood = total; reason = succeeded ? null : why ?? "The steps could not be built.";
            return succeeded;
        }

        public IReadOnlyList<RoofRamp> LoadRoofRamps(string map)
        {
            if (!Directory.Exists(Path.GetDirectoryName(path)))
                return Array.Empty<RoofRamp>();
            using (Lock())
            {
                var marker = Read();
                if (marker == null)
                    return Array.Empty<RoofRamp>();
                var foundations = new HashSet<string>(marker.Foundations.Where(piece => piece.Position.Map == map)
                    .Select(piece => piece.Id), StringComparer.Ordinal);
                return marker.Ramps.Where(ramp => foundations.Contains(ramp.FoundationId)).ToArray();
            }
        }

        public bool TryPlaceRoofRamp(RoofRamp ramp, string map, Rules rules, out int wood)
        {
            if (!Rules.AllowsBuilding(map)) { wood = LoadWood(); return false; }
            if (ramp == null || !Enum.IsDefined(typeof(FoundationEdge), ramp.Edge))
                throw new ArgumentException("A ramp requires a valid roof edge.", nameof(ramp));
            int total = 0;
            bool succeeded = Change(marker =>
            {
                total = marker.Wood;
                var foundation = marker.Foundations.SingleOrDefault(piece => piece.Id == ramp.FoundationId && piece.Position.Map == map);
                if (foundation == null || !rules.WoodCosts.TryGetValue("ramp", out int cost) || total < cost ||
                    marker.Ramps.Any(existing => existing.FoundationId == ramp.FoundationId) || !CanAttachRamp(marker, foundation, ramp))
                    return false;
                marker.Ramps.Add(ramp);
                total = marker.Wood -= cost;
                return true;
            });
            wood = total;
            return succeeded;
        }

        private static List<WorldPosition> TriWalls(Marker marker) =>
            marker.TriangleWalls == null ? new List<WorldPosition>() : marker.TriangleWalls.Where(piece => piece != null && piece.Kind == "tri-wall").Select(piece => piece.Position).ToList();

        private static List<WorldPosition> Pillars(Marker marker) =>
            marker.Deployables == null ? new List<WorldPosition>() : marker.Deployables.Where(piece => piece != null && piece.Kind == "pillar").Select(piece => piece.Position).ToList();

        private static bool CanAttachRamp(Marker marker, Building foundation, RoofRamp ramp)
        {
            var edge = FoundationEdgePiece.OnEdge(foundation.Position, ramp.Edge);
            return marker.RoofSupports.Contains(foundation.Id) && ramp.CanReach(foundation.Position) &&
                !marker.EdgePieces.Any(piece => piece.Occupies(edge)) &&
                // An upper-storey wall or window on that edge would close off the ramp's landing (a doorway is fine).
                !marker.EdgePieces.Any(piece => piece.FoundationId == foundation.Id && piece.Edge == ramp.Edge && piece.Level == 1 && (piece.IsWall || piece.IsWindow));
        }

        public bool TryPlaceEdgePiece(string foundationId, FoundationEdge edge, string map, bool wall, Rules rules,
                                      out FoundationEdgePiece piece, out int wood) =>
            TryPlaceEdgePiece(foundationId, edge, map, wall ? "wall" : "doorway", rules, out piece, out wood);

        // kind: "wall" | "doorway" | "window".
        public bool TryPlaceEdgePiece(string foundationId, FoundationEdge edge, string map, string kind, Rules rules,
                                      out FoundationEdgePiece piece, out int wood) =>
            TryPlaceEdgePiece(foundationId, edge, map, kind, 0, rules, out piece, out wood);

        // level 1 = second storey: needs the foundation's roof to stand on, and no ramp arriving at that roof edge.
        public bool TryPlaceEdgePiece(string foundationId, FoundationEdge edge, string map, string kind, int level, Rules rules,
                                      out FoundationEdgePiece piece, out int wood)
        {
            if (level < 0 || level > 1) throw new ArgumentOutOfRangeException(nameof(level));
            if (kind != "wall" && kind != "doorway" && kind != "window" && kind != "halfwall" && kind != "hatch") throw new ArgumentException("Unknown edge piece kind.", nameof(kind));
            bool wall = kind == "wall" || kind == "halfwall";
            if (!Rules.AllowsBuilding(map)) { piece = null; wood = LoadWood(); return false; }
            if (string.IsNullOrWhiteSpace(foundationId) || !Enum.IsDefined(typeof(FoundationEdge), edge))
                throw new ArgumentException("A wall or doorway requires a foundation and a valid edge.");
            FoundationEdgePiece placed = null;
            int total = 0;
            bool succeeded = Change(marker =>
            {
                total = marker.Wood;
                var foundation = marker.Foundations.SingleOrDefault(piece => piece.Id == foundationId && piece.Position.Map == map);
                if (foundation == null || !rules.WoodCosts.TryGetValue(kind, out int cost) || total < cost)
                    return false;
                // An upper wall/window would block a ramp that arrives at that roof edge; an upper doorway is the way in.
                if (level == 1 && marker.PitchedRoofs.Contains(foundationId + "|0")) return false;
                if (level == 1 && (!marker.RoofSupports.Contains(foundationId) ||
                    (kind != "doorway" && marker.Ramps.Any(ramp => ramp.FoundationId == foundationId && ramp.Edge == edge))))
                    return false;
                var position = FoundationEdgePiece.OnEdge(foundation.Position, edge, level);
                if (marker.EdgePieces.Any(existing => existing.Occupies(position)) ||
                    (level == 0 && marker.TriangleWalls.Any(existing => TriangleFoundation.SameEdge(existing.Position, position))) ||
                    marker.Ramps.Any(ramp => RampUsesEdge(marker, ramp, position)))
                    return false;
                placed = new FoundationEdgePiece
                {
                    Id = Guid.NewGuid().ToString("N"), FoundationId = foundationId, Edge = edge, Position = position, IsWall = wall,
                    IsWindow = kind == "window" || kind == "hatch", Level = level, IsHalf = kind == "halfwall", IsHatch = kind == "hatch"
                };
                marker.EdgePieces.Add(placed);
                total = marker.Wood -= cost;
                return true;
            });
            piece = placed;
            wood = total;
            return succeeded;
        }

        private static bool RampUsesEdge(Marker marker, RoofRamp ramp, WorldPosition position)
        {
            var foundation = marker.Foundations.Single(piece => piece.Id == ramp.FoundationId);
            var edge = FoundationEdgePiece.OnEdge(foundation.Position, ramp.Edge);
            return edge.Map == position.Map && edge.X == position.X && edge.Z == position.Z &&
                Math.Abs(edge.Y - position.Y) < .3f;
        }

        public bool TryFitBars(string windowId, string map, Rules rules, out FoundationEdgePiece window, out int wood, out string reason)
        {
            FoundationEdgePiece fitted = null; string why = null; int total = 0;
            if (!Rules.AllowsBuilding(map)) { window = null; wood = LoadWood(); reason = Rules.BuildingMapMessage; return false; }
            bool succeeded = Change(marker =>
            {
                total = marker.Wood;
                var frame = marker.EdgePieces.SingleOrDefault(piece => piece.Id == windowId && piece.Position.Map == map);
                if (frame == null || !frame.IsWindow || frame.IsHatch) { why = "Window bars fit a window frame."; return false; }
                if (frame.DoorId != null) { why = "This window has a shutter. Remove it first."; return false; }
                if (frame.HasBars) { why = "This window already has bars."; return false; }
                if (!rules.WoodCosts.TryGetValue("window-bars", out int cost)) { why = "Window bars are not available."; return false; }
                if (total < cost) { why = "You need " + cost + " wood."; return false; }
                frame.HasBars = true;
                fitted = frame;
                total = marker.Wood -= cost;
                return true;
            });
            window = fitted; wood = total; reason = succeeded ? null : why ?? "The bars could not be fitted.";
            return succeeded;
        }

        // Reinforce a full wall with log braces (bullets no longer pass it). Paid once; demolishing the wall refunds it too.
        public bool TryReinforce(string wallId, string map, Rules rules, out FoundationEdgePiece wall, out int wood, out string reason)
        {
            FoundationEdgePiece braced = null; string why = null; int total = 0;
            if (!Rules.AllowsBuilding(map)) { wall = null; wood = LoadWood(); reason = Rules.BuildingMapMessage; return false; }
            bool succeeded = Change(marker =>
            {
                total = marker.Wood;
                var frame = marker.EdgePieces.SingleOrDefault(piece => piece.Id == wallId && piece.Position.Map == map);
                if (frame == null || !frame.IsWall || frame.IsHalf) { why = "Only a full wall can be reinforced."; return false; }
                if (frame.IsReinforced) { why = "This wall is already reinforced."; return false; }
                if (!rules.WoodCosts.TryGetValue("reinforce", out int cost)) { why = "Reinforcing is not available."; return false; }
                if (total < cost) { why = "You need " + cost + " wood."; return false; }
                frame.IsReinforced = true;
                braced = frame;
                total = marker.Wood -= cost;
                return true;
            });
            wall = braced; wood = total; reason = succeeded ? null : why ?? "The wall could not be reinforced.";
            return succeeded;
        }

        public bool TryFitDoor(string doorwayId, string map, Rules rules, out FoundationEdgePiece doorway, out int wood)
        {
            if (!Rules.AllowsBuilding(map)) { doorway = null; wood = LoadWood(); return false; }
            FoundationEdgePiece fitted = null;
            int total = 0;
            bool succeeded = Change(marker =>
            {
                total = marker.Wood;
                var frame = marker.EdgePieces.SingleOrDefault(piece => !piece.IsWall && piece.Id == doorwayId &&
                    piece.Position.Map == map);
                if (frame == null || frame.DoorId != null || frame.HasBars || !rules.WoodCosts.TryGetValue(frame.IsWindow ? "shutter" : "door", out int cost) || total < cost)
                    return false;
                frame.DoorId = Guid.NewGuid().ToString("N");
                fitted = frame;
                total = marker.Wood -= cost;
                return true;
            });
            doorway = fitted;
            wood = total;
            return succeeded;
        }

        public bool TrySetDoorOpen(string doorId, string map, bool open) => TrySetDoorOpen(doorId, map, open, null);

        // inward: when opening, which way the door swings (null keeps the saved direction).
        public bool TrySetDoorOpen(string doorId, string map, bool open, bool? inward)
        {
            if (string.IsNullOrWhiteSpace(doorId))
                return false;
            return Change(marker =>
            {
                var frame = marker.EdgePieces.SingleOrDefault(piece => piece.DoorId == doorId && piece.Position.Map == map);
                if (frame == null || frame.IsOpen == open)
                    return false;
                frame.IsOpen = open;
                if (open && inward.HasValue && !frame.IsWindow) frame.OpenInward = inward.Value;
                return true;
            });
        }

        // Demolish (Rust-style, wood only): removes one placed piece and refunds part of its wood. Pieces that something
        // rests on are refused with the reason (a simple structural rule): a foundation with walls/doorways, a roof,
        // a floor that needs it, or a storage box/workbench/bedroll on top; a wall/doorway that holds up a roof; a roof
        // with a ramp; a doorway keeps its door (the door is removed with it and refunded too).
        // kind: "foundation" | "edge" | "door" | "roof" | "ramp" | "floor"; id: the piece id (foundation id for roof/ramp,
        // doorway id for door). refundFraction 0..1 of the piece's current wood cost (rounded down).
        public bool TryDemolish(string kind, string id, string map, Rules rules, float refundFraction, out int wood, out string reason) =>
            Demolish(kind, id, map, rules, refundFraction, true, out wood, out reason);

        // Why demolishing this piece would be refused right now (null = it would go), without changing anything.
        public string DemolishProblem(string kind, string id, string map, Rules rules) =>
            Demolish(kind, id, map, rules, 1f, false, out _, out string reason) ? null : reason;

        private bool Demolish(string kind, string id, string map, Rules rules, float refundFraction, bool commit, out int wood, out string reason)
        {
            if (string.IsNullOrWhiteSpace(kind) || string.IsNullOrWhiteSpace(id) || rules == null)
                throw new ArgumentException("Demolishing needs a piece kind, id and rules.");
            float fraction = Math.Max(0f, Math.Min(1f, refundFraction));
            string why = null;
            int total = 0;
            bool succeeded = Change(marker =>
            {
                total = marker.Wood;
                int Refund(string recipe) => rules.WoodCosts.TryGetValue(recipe, out int cost) ? (int)Math.Floor(cost * fraction) : 0;
                switch (kind)
                {
                    case "bars":
                    {
                        var barred = marker.EdgePieces.SingleOrDefault(piece => piece.Id == id && piece.Position.Map == map && piece.HasBars);
                        if (barred == null) { why = "There are no window bars here."; return false; }
                        barred.HasBars = false;
                        total = marker.Wood += Refund("window-bars");
                        return true;
                    }
                    case "door":
                    {
                        var frame = marker.EdgePieces.SingleOrDefault(piece => piece.Id == id && piece.Position.Map == map && piece.DoorId != null);
                        if (frame == null) { why = "There is no door here."; return false; }
                        frame.DoorId = null; frame.IsOpen = false;
                        total = marker.Wood += Refund(frame.IsWindow ? "shutter" : "door");
                        return true;
                    }
                    case "edge":
                    {
                        var piece = marker.EdgePieces.SingleOrDefault(p => p.Id == id && p.Position.Map == map);
                        if (piece == null) { why = "That piece no longer exists."; return false; }
                        // The roof it holds up may be its own foundation's or the neighbour's across a shared edge.
                        var roofed = piece.Level == 0 ? marker.RoofSupports : marker.UpperRoofs;
                        var remaining = marker.EdgePieces.Where(p => p.Id != id).ToList();
                        if (marker.Foundations.Any(f => roofed.Contains(f.Id) && f.Position.Map == map &&
                                FoundationEdgePiece.CanSupportRoof(f.Position, marker.EdgePieces, piece.Level, Pillars(marker), TriWalls(marker)) &&
                                !FoundationEdgePiece.CanSupportRoof(f.Position, remaining, piece.Level, Pillars(marker), TriWalls(marker))))
                        { why = "It holds up a roof. Remove the roof first."; return false; }
                        if (piece.Level == 0 && marker.Triangles.Any(t => marker.TriangleRoofs.Contains(t.Id) &&
                                TriangleRoofSupports(t, marker.TriangleWalls, marker.EdgePieces, Pillars(marker)) >= 2 &&
                                TriangleRoofSupports(t, marker.TriangleWalls, marker.EdgePieces.Where(p => p.Id != id), Pillars(marker)) < 2))
                        { why = "It holds up a triangle roof. Remove that roof first."; return false; }
                        int refund = Refund(piece.IsHalf ? "halfwall" : piece.IsWall ? "wall" : piece.IsHatch ? "hatch" : piece.IsWindow ? "window" : "doorway") + (piece.DoorId != null ? Refund(piece.IsWindow ? "shutter" : "door") : 0) +
                            (piece.HasBars ? Refund("window-bars") : 0) + (piece.IsReinforced ? Refund("reinforce") : 0);
                        marker.EdgePieces.Remove(piece);
                        total = marker.Wood += refund;
                        return true;
                    }
                    case "roof":
                    {
                        if (!marker.Foundations.Any(p => p.Id == id && p.Position.Map == map) || !marker.RoofSupports.Contains(id)) { why = "There is no roof here."; return false; }
                        if (marker.Ramps.Any(ramp => ramp.FoundationId == id)) { why = "A ramp leads onto this roof. Remove the ramp first."; return false; }
                        if (marker.PitchedRoofs.Contains(id + "|0")) { why = "A pitched roof sits on it. Remove that first."; return false; }
                        if (marker.EdgePieces.Any(p => p.FoundationId == id && p.Level == 1) || marker.UpperRoofs.Contains(id))
                        { why = "An upper storey stands on this roof. Remove it first."; return false; }
                        marker.RoofSupports.Remove(id);
                        total = marker.Wood += Refund("roof");
                        return true;
                    }
                    case "upper-roof":
                    {
                        if (!marker.Foundations.Any(p => p.Id == id && p.Position.Map == map) || !marker.UpperRoofs.Contains(id)) { why = "There is no upper roof here."; return false; }
                        if (marker.PitchedRoofs.Contains(id + "|1")) { why = "A pitched roof sits on it. Remove that first."; return false; }
                        marker.UpperRoofs.Remove(id);
                        total = marker.Wood += Refund("roof");
                        return true;
                    }
                    case "ramp":
                    {
                        var ramp = marker.Ramps.FirstOrDefault(r => r.FoundationId == id && marker.Foundations.Any(p => p.Id == id && p.Position.Map == map));
                        if (ramp == null) { why = "There is no ramp here."; return false; }
                        marker.Ramps.Remove(ramp);
                        total = marker.Wood += Refund("ramp");
                        return true;
                    }
                    case "storage":
                    {
                        var box = marker.Storage.SingleOrDefault(p => p.Id == id && p.Position.Map == map);
                        if (box == null) { why = "That storage box no longer exists."; return false; }
                        marker.Storage.Remove(box);
                        total = marker.Wood += Refund("storage");
                        return true;
                    }
                    case "workbench":
                    {
                        var bench = marker.Workbenches.SingleOrDefault(p => p.Id == id && p.Position.Map == map);
                        if (bench == null) { why = "That workbench no longer exists."; return false; }
                        marker.Workbenches.Remove(bench);
                        total = marker.Wood += Refund("workbench");
                        return true;
                    }
                    case "deployable":
                    {
                        var item = marker.Deployables.SingleOrDefault(p => p.Id == id && p.Position.Map == map);
                        if (item == null) { why = "That piece no longer exists."; return false; }
                        if (item.Kind == "pillar")
                        {
                            var others = marker.Deployables.Where(p => p.Kind == "pillar" && p.Id != id).Select(p => p.Position).ToList();
                            for (int level = 0; level <= 1; level++)
                            {
                                var roofed = level == 0 ? marker.RoofSupports : marker.UpperRoofs;
                                if (marker.Foundations.Any(f => roofed.Contains(f.Id) && f.Position.Map == map &&
                                        FoundationEdgePiece.CanSupportRoof(f.Position, marker.EdgePieces, level, Pillars(marker), TriWalls(marker)) &&
                                        !FoundationEdgePiece.CanSupportRoof(f.Position, marker.EdgePieces, level, others, TriWalls(marker))))
                                { why = "It holds up a roof. Remove the roof first."; return false; }
                            }
                            if (marker.Triangles.Any(t => marker.TriangleRoofs.Contains(t.Id) && t.Position.Map == map &&
                                    TriangleRoofSupports(t, marker.TriangleWalls, marker.EdgePieces, Pillars(marker)) >= 2 &&
                                    TriangleRoofSupports(t, marker.TriangleWalls, marker.EdgePieces, others) < 2))
                            { why = "It holds up a roof. Remove the roof first."; return false; }
                        }
                        marker.Deployables.Remove(item);
                        total = marker.Wood += Refund(item.Kind);
                        return true;
                    }
                    case "pitched-roof":
                    {
                        if (!marker.PitchedRoofs.Contains(id) || !marker.Foundations.Any(p => id.StartsWith(p.Id + "|", StringComparison.Ordinal) && p.Position.Map == map)) { why = "There is no pitched roof here."; return false; }
                        marker.PitchedRoofs.Remove(id);
                        total = marker.Wood += Refund("pitched-roof");
                        return true;
                    }
                    case "stairs":
                    {
                        var stairs = marker.Stairs.SingleOrDefault(p => p.Id == id && marker.Foundations.Any(f => f.Id == p.FoundationId && f.Position.Map == map));
                        if (stairs == null) { why = "There are no stairs here."; return false; }
                        marker.Stairs.Remove(stairs);
                        total = marker.Wood += Refund("stairs");
                        return true;
                    }
                    case "steps":
                    {
                        var steps = marker.Steps.SingleOrDefault(p => p.Id == id && p.Position.Map == map);
                        if (steps == null) { why = "Those steps no longer exist."; return false; }
                        marker.Steps.Remove(steps);
                        total = marker.Wood += Refund("steps");
                        return true;
                    }
                    case "triangle-roof":
                    {
                        if (!marker.TriangleRoofs.Contains(id) || !marker.Triangles.Any(t => t.Id == id && t.Position.Map == map)) { why = "There is no roof here."; return false; }
                        marker.TriangleRoofs.Remove(id);
                        total = marker.Wood += Refund("triangle-roof");
                        return true;
                    }
                    case "triangle-wall":
                    {
                        var wall = marker.TriangleWalls.SingleOrDefault(p => p.Id == id && p.Position.Map == map);
                        if (wall == null) { why = "That piece no longer exists."; return false; }
                        // Any roofed triangle this wall helps hold up (its own, or the neighbour on a shared edge).
                        if (marker.Triangles.Any(t => marker.TriangleRoofs.Contains(t.Id) && t.Position.Map == map &&
                                TriangleRoofSupports(t, marker.TriangleWalls, marker.EdgePieces, Pillars(marker)) >= 2 &&
                                TriangleRoofSupports(t, marker.TriangleWalls.Where(w => w.Id != id), marker.EdgePieces, Pillars(marker)) < 2))
                        { why = "It holds up a roof. Remove the roof first."; return false; }
                        var otherTriWalls = marker.TriangleWalls.Where(w => w.Id != id && w.Kind == "tri-wall").Select(w => w.Position).ToList();
                        if (wall.Kind == "tri-wall" && marker.Foundations.Any(f => marker.RoofSupports.Contains(f.Id) && f.Position.Map == map &&
                                FoundationEdgePiece.CanSupportRoof(f.Position, marker.EdgePieces, 0, Pillars(marker), TriWalls(marker)) &&
                                !FoundationEdgePiece.CanSupportRoof(f.Position, marker.EdgePieces, 0, Pillars(marker), otherTriWalls)))
                        { why = "It holds up the roof next to it. Remove that roof first."; return false; }
                        marker.TriangleWalls.Remove(wall);
                        total = marker.Wood += Refund(wall.Kind == "tri-halfwall" ? "halfwall" : "wall");
                        return true;
                    }
                    case "triangle":
                    {
                        var triangle = marker.Triangles.SingleOrDefault(p => p.Id == id && p.Position.Map == map);
                        if (triangle == null) { why = "That triangle foundation no longer exists."; return false; }
                        if (marker.TriangleWalls.Any(p => p.Name != null && p.Name.StartsWith(id + "|", StringComparison.Ordinal)))
                        { why = "Walls stand on it. Remove them first."; return false; }
                        if (marker.TriangleRoofs.Contains(id)) { why = "It has a roof. Remove the roof first."; return false; }
                        marker.Triangles.Remove(triangle);
                        total = marker.Wood += Refund("triangle");
                        return true;
                    }
                    case "floor":
                    {
                        var floor = marker.Floors.SingleOrDefault(p => p.Id == id && p.Position.Map == map);
                        if (floor == null) { why = "That floor no longer exists."; return false; }
                        marker.Floors.Remove(floor);
                        total = marker.Wood += Refund("floor");
                        return true;
                    }
                    case "foundation":
                    {
                        var foundation = marker.Foundations.SingleOrDefault(p => p.Id == id && p.Position.Map == map);
                        if (foundation == null) { why = "That foundation no longer exists."; return false; }
                        if (marker.EdgePieces.Any(p => p.FoundationId == id)) { why = "Walls or doorways stand on it. Remove them first."; return false; }
                        if (marker.RoofSupports.Contains(id)) { why = "It has a roof. Remove the roof first."; return false; }
                        if (marker.Stairs.Any(stairs => stairs.FoundationId == id)) { why = "Stairs stand on it. Remove them first."; return false; }
                        if (marker.Steps.Any(steps => steps.Name != null && steps.Name.StartsWith(id + "|", StringComparison.Ordinal))) { why = "Steps lead up to it. Remove them first."; return false; }
                        var rest = marker.Foundations.Where(p => p.Id != id).ToList();
                        if (marker.Floors.Any(floor => floor.Position.Map == map && !SupportedFloor.HasSupport(floor.Position, rest)))
                        { why = "A floor rests on it. Remove the floor first."; return false; }
                        bool OnTop(WorldPosition item) => item != null && item.Map == map &&
                            Math.Abs(item.X - foundation.Position.X) < FoundationWidth * .5f && Math.Abs(item.Z - foundation.Position.Z) < FoundationWidth * .5f &&
                            item.Y > foundation.Position.Y - .2f && item.Y < foundation.Position.Y + 2.6f;
                        if (marker.Storage.Any(p => OnTop(p.Position)) || marker.Workbenches.Any(p => OnTop(p.Position)) || marker.Bedrolls.Any(p => OnTop(p.Position)))
                        { why = "Something you placed stands on it (storage, workbench or bedroll)."; return false; }
                        marker.Foundations.Remove(foundation);
                        total = marker.Wood += Refund("foundation");
                        return true;
                    }
                    default:
                        why = "That can't be demolished."; return false;
                }
            }, commit);
            wood = total;
            reason = succeeded ? null : why ?? "That can't be demolished right now.";
            return succeeded;
        }

        public const float FoundationWidth = 2f;
        public const float FoundationHeight = .3f;
        public const float StorageWidth = .65f;
        public const int StorageColumns = 12;
        public const int StorageRows = 25;
        public const float StorageHeight = .35f;
        public const float StorageDepth = .42f;
        public const float WorkbenchWidth = 1.2f, WorkbenchDepth = .65f, WorkbenchHeight = .9f;
        public const int MaximumWorkbenches = 64;

        public IReadOnlyList<Building> LoadWorkbenches(string map)
        {
            if (!Directory.Exists(Path.GetDirectoryName(path))) return Array.Empty<Building>();
            using (Lock()) return Read()?.Workbenches.Where(piece => piece.Position.Map == map).ToArray() ?? Array.Empty<Building>();
        }

        public bool TryPlaceWorkbench(WorldPosition position, Rules rules, out Building building, out int wood)
        {
            if (position?.IsValid != true) throw new ArgumentException("Workbench needs a finite position.");
            if (position.Yaw != 0) { building = null; wood = LoadWood(); return false; }
            Building placed = null; int total = 0;
            bool result = Change(marker =>
            {
                total = marker.Wood;
                if (!Rules.AllowsBuilding(position.Map) || !rules.WoodCosts.TryGetValue("workbench", out int cost) ||
                    total < cost || marker.Workbenches.Count >= MaximumWorkbenches ||
                    marker.Workbenches.Any(piece => FurnitureOverlaps(piece.Position, position)) ||
                    marker.Bedrolls.Any(bed => bed.Position.Map == position.Map && Math.Abs(bed.Position.Y-position.Y)<WorkbenchHeight &&
                        Math.Abs(bed.Position.X-position.X)<1 && Math.Abs(bed.Position.Z-position.Z)<1)) return false;
                placed = new Building { Id = Guid.NewGuid().ToString("N"), Kind = "workbench", Position = position };
                marker.Workbenches.Add(placed);
                total = marker.Wood -= cost;
                return true;
            });
            building = result ? placed : null; wood = total; return result;
        }

        private static bool FurnitureOverlaps(WorldPosition a, WorldPosition b) => a.Map == b.Map &&
            Math.Abs(a.Y-b.Y)<WorkbenchHeight && Math.Abs(a.X-b.X)<WorkbenchWidth && Math.Abs(a.Z-b.Z)<WorkbenchDepth;

        public IReadOnlyList<Building> LoadStorage(string map)
        {
            if (!Directory.Exists(Path.GetDirectoryName(path)))
                return Array.Empty<Building>();
            using (Lock())
                return Read()?.Storage.Where(box => box.Position.Map == map).ToArray() ?? Array.Empty<Building>();
        }

        public IReadOnlyList<Building> LoadSolidPlacements(string map)
        {
            if (!Directory.Exists(Path.GetDirectoryName(path)))
                return Array.Empty<Building>();
            using (Lock())
            {
                var marker = Read();
                return marker?.Foundations.Concat(marker.Storage).Concat(marker.Workbenches).Where(piece => piece.Position.Map == map).ToArray()
                    ?? Array.Empty<Building>();
            }
        }

        public static bool HasStandingClearance(WorldPosition feet, IReadOnlyList<Building> solidPlacements)
        {
            if (feet?.IsValid != true)
                return false;
            const float radius = .3f;
            foreach (var placement in solidPlacements)
            {
                if (placement.Position.Map != feet.Map)
                    continue;
                bool isStorage = placement.Kind == "storage";
                bool isWorkbench = placement.Kind == "workbench";
                float centerX = placement.Position.X;
                float centerZ = placement.Position.Z;
                float minY = isStorage ? placement.Position.Y - StorageHeight / 2 : placement.Position.Y;
                float maxY = minY + (isStorage ? StorageHeight : isWorkbench ? WorkbenchHeight : FoundationHeight);
                if (feet.Y + .15f >= maxY || feet.Y + 1.8f <= minY)
                    continue;
                float halfWidth = (isStorage ? StorageWidth : isWorkbench ? WorkbenchWidth : FoundationWidth) / 2;
                float halfDepth = (isStorage ? StorageDepth : isWorkbench ? WorkbenchDepth : FoundationWidth) / 2;
                float dx = Math.Max(Math.Abs(feet.X - centerX) - halfWidth, 0);
                float dz = Math.Max(Math.Abs(feet.Z - centerZ) - halfDepth, 0);
                if (dx * dx + dz * dz < radius * radius)
                    return false;
            }
            return true;
        }

        public bool TryPlaceStorage(string id, WorldPosition position, Rules rules, out int wood)
        {
            if (!IsTarkovId(id) || position?.IsValid != true)
                throw new ArgumentException("Storage needs a Tarkov item ID and finite world position.");
            if (!Rules.AllowsBuilding(position.Map)) { wood = LoadWood(); return false; }
            int total = 0;
            bool succeeded = Change(marker =>
            {
                total = marker.Wood;
                if (!rules.WoodCosts.TryGetValue("storage", out int cost) || total < cost ||
                    marker.Storage.Any(box => string.Equals(box.Id, id, StringComparison.OrdinalIgnoreCase) ||
                        StorageOverlaps(box.Position, position)))
                    return false;
                marker.Storage.Add(new Building { Id = id, Kind = "storage", Position = position });
                total = marker.Wood -= cost;
                return true;
            });
            wood = total;
            return succeeded;
        }

        private static bool StorageOverlaps(WorldPosition left, WorldPosition right)
        {
            return left.Map == right.Map && Math.Abs(left.Y - right.Y) < StorageHeight &&
                Math.Abs(left.X - right.X) < StorageWidth && Math.Abs(left.Z - right.Z) < StorageDepth;
        }

        public bool TryPlaceFoundation(WorldPosition position, Rules rules, out Building building, out int wood)
        {
            if (position?.IsValid != true)
                throw new ArgumentException("The foundation needs a finite world position.", nameof(position));
            if (!Rules.AllowsBuilding(position.Map)) { building = null; wood = LoadWood(); return false; }
            Building placed = null;
            int total = 0;
            bool succeeded = Change(marker =>
            {
                total = marker.Wood;
                if (!rules.WoodCosts.TryGetValue("foundation", out int cost) || total < cost ||
                    marker.Foundations.Concat(marker.Floors).Any(existing => FoundationsOverlap(existing.Position, position)))
                    return false;
                placed = new Building { Id = Guid.NewGuid().ToString("N"), Kind = "foundation", Position = position };
                marker.Foundations.Add(placed);
                total = marker.Wood -= cost;
                return true;
            });
            building = placed;
            wood = total;
            return succeeded;
        }

        private static bool FoundationsOverlap(WorldPosition left, WorldPosition right)
        {
            return left.Map == right.Map && Math.Abs(left.Y - right.Y) < FoundationHeight &&
                Math.Abs(left.X - right.X) < FoundationWidth && Math.Abs(left.Z - right.Z) < FoundationWidth;
        }

        public const int MeleeStrikesPerHarvest = 6;

        // Soft start: the starter cabin is paid for like any other build, from wood granted here.
        public int GrantWood(int amount)
        {
            if (amount <= 0) throw new ArgumentOutOfRangeException(nameof(amount));
            int total = 0;
            Change(marker => { total = marker.Wood += amount; return true; });
            return total;
        }

        // Takes this much carried wood, or nothing at all. carried = what you hold afterwards (or now, when refused).
        public bool TrySpendWood(int amount, out int carried)
        {
            if (amount <= 0) throw new ArgumentOutOfRangeException(nameof(amount));
            int have = 0;
            bool spent = Change(marker =>
            {
                if (marker.Wood < amount) { have = marker.Wood; return false; }
                have = marker.Wood -= amount; return true;
            });
            carried = have; return spent;
        }

        public void ClearCarriedWood() => Change(marker =>
        {
            if (marker.Wood == 0)
                return false;
            marker.Wood = 0;
            return true;
        });

        public TreeHarvestResult StrikeTree(string map, string treeId, long time, Rules rules, out int wood, out int strikes)
        {
            if (string.IsNullOrWhiteSpace(map) || string.IsNullOrWhiteSpace(treeId) || time <= 0)
                throw new ArgumentException("Harvest needs a known tree, map and time.");
            int total = 0;
            int progress = 0;
            var result = TreeHarvestResult.Depleted;
            var key = map.ToLowerInvariant() + "/" + treeId;
            Change(marker =>
            {
                total = marker.Wood;
                if (marker.Trees.TryGetValue(key, out long readyAt) && time < readyAt)
                    return false;
                if (marker.TreeStrikes == null)
                    marker.TreeStrikes = new Dictionary<string, int>();
                marker.TreeStrikes.TryGetValue(key, out progress);
                progress++;
                if (progress < MeleeStrikesPerHarvest)
                {
                    marker.TreeStrikes[key] = progress;
                    result = TreeHarvestResult.Damaged;
                    return true;
                }
                marker.TreeStrikes.Remove(key);
                marker.Trees[key] = checked(time + rules.TreeRegrowthSeconds);
                total = marker.Wood = checked(marker.Wood + rules.MeleeYield);
                result = TreeHarvestResult.Harvested;
                return true;
            });
            wood = total;
            strikes = progress;
            return result;
        }

        public const int MaximumBedrolls = 64;
        public bool TryCraftBedroll(WorldPosition position, Rules rules, out int wood) => TryCraftBedroll(position, rules, out wood, out _);

        public bool TryCraftBedroll(WorldPosition position, Rules rules, out int wood, out string reason)
        {
            if (position?.IsValid != true)
                throw new ArgumentException("The bedroll needs a finite world position.", nameof(position));
            if (!Rules.AllowsBuilding(position.Map)) { wood = LoadWood(); reason = Rules.BuildingMapMessage; return false; }
            int total = 0;
            string failure = null;
            bool crafted = Change(marker =>
            {
                total = marker.Wood;
                if (!rules.WoodCosts.TryGetValue("bedroll", out int cost) || total < cost)
                {
                    failure = "Not enough wood for a bedroll.";
                    return false;
                }
                if (marker.Bedrolls.Count >= MaximumBedrolls)
                { failure = "The limit of 64 saved bedrolls has been reached."; return false; }
                if (marker.Bedrolls.Any(bed => string.Equals(bed.Position.Map, position.Map, StringComparison.OrdinalIgnoreCase) &&
                    Math.Abs(bed.Position.Y - position.Y) < 1 &&
                    (bed.Position.X - position.X) * (bed.Position.X - position.X) + (bed.Position.Z - position.Z) * (bed.Position.Z - position.Z) < 4))
                { failure = "Place the bedroll at least two metres from another bedroll."; return false; }
                var placed = new Building { Id = Guid.NewGuid().ToString("N"), Kind = "bedroll", Name = "Bedroll " + (marker.Bedrolls.Count + 1), Position = position };
                marker.Bedrolls.Add(placed);
                marker.ActiveBedrollId = placed.Id;
                marker.Position = position;
                marker.IsBedroll = true;
                total = marker.Wood -= cost;
                return true;
            });
            wood = total;
            reason = failure;
            return crafted;
        }

        private void Change(Action<Marker> apply)
        {
            Change(marker => { apply(marker); return true; });
        }

        private bool Change(Func<Marker, bool> apply) => Change(apply, true);

        // commit = false runs the same checks on a fresh read and never writes (a dry run for hints).
        private bool Change(Func<Marker, bool> apply, bool commit)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (Lock())
            {
                var marker = Read() ?? new Marker
                {
                    Version = 2,
                    Bedrolls = new List<Building>(),
                    Trees = new Dictionary<string, long>(),
                    Foundations = new List<Building>(),
                    Storage = new List<Building>(),
                    EdgePieces = new List<FoundationEdgePiece>(),
                    RoofSupports = new HashSet<string>(StringComparer.Ordinal),
                    Ramps = new List<RoofRamp>(),
                    Floors = new List<Building>(),
                    Workbenches = new List<Building>(),
                    UpperRoofs = new HashSet<string>(StringComparer.Ordinal),
                    Stairs = new List<FoundationStairs>(),
                    Triangles = new List<Building>(),
                    TriangleWalls = new List<Building>(),
                    TriangleRoofs = new HashSet<string>(StringComparer.Ordinal),
                    Steps = new List<Building>(),
                    Deployables = new List<Building>(),
                    PitchedRoofs = new HashSet<string>(StringComparer.Ordinal)
                };
                if (!apply(marker))
                    return false;
                if (commit) SnapshotFile<Marker>.Write(path, marker, path + ".bak");
                return true;
            }
        }

        private FileStream Lock()
        {
            return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        }

        private Marker Read()
        {
            if (!File.Exists(path))
            {
                if (File.Exists(path + ".bak"))
                    throw new InvalidDataException("The base marker file is missing and a backup exists.");
                return null;
            }
            var marker = SnapshotFile<Marker>.Read(path);
            if ((marker.Version != 1 && marker.Version != 2) || (marker.Position != null && !marker.Position.IsValid) ||
                (marker.IsBedroll && marker.Position == null) || marker.Wood < 0)
                throw new InvalidDataException("The base marker version or position is invalid.");
            if (marker.Version == 1)
            {
                if (marker.Bedrolls != null || marker.ActiveBedrollId != null)
                    throw new InvalidDataException("Legacy markers cannot contain a bedroll catalog.");
                marker.Bedrolls = new List<Building>();
                if (marker.IsBedroll)
                {
                    marker.Bedrolls.Add(new Building { Id = "legacy-bedroll", Kind = "bedroll", Position = marker.Position });
                    marker.ActiveBedrollId = "legacy-bedroll";
                }
                marker.Version = 2;
            }
            if (marker.Bedrolls == null || marker.Bedrolls.Count > MaximumBedrolls ||
                marker.Bedrolls.Any(bed => bed == null || bed.Kind != "bedroll" || string.IsNullOrWhiteSpace(bed.Id) ||
                    bed.Position?.IsValid != true || bed.Items?.Count > 0 || (bed.Name != null && !ValidBedrollName(bed.Name))) ||
                marker.Bedrolls.Select(bed => bed.Id).Distinct(StringComparer.Ordinal).Count() != marker.Bedrolls.Count ||
                (marker.ActiveBedrollId != null && !marker.Bedrolls.Any(bed => bed.Id == marker.ActiveBedrollId)))
                throw new InvalidDataException("The bedroll catalog contains an invalid placement or identity.");
            marker.Trees = marker.Trees ?? new Dictionary<string, long>();
            if (marker.TreeStrikes != null && marker.TreeStrikes.Any(tree =>
                string.IsNullOrWhiteSpace(tree.Key) || tree.Value <= 0 || tree.Value >= MeleeStrikesPerHarvest))
                throw new InvalidDataException("The tree save contains invalid melee progress.");
            marker.Foundations = marker.Foundations ?? new List<Building>();
            marker.Storage = marker.Storage ?? new List<Building>();
            marker.EdgePieces = marker.EdgePieces ?? new List<FoundationEdgePiece>();
            marker.RoofSupports = marker.RoofSupports ?? new HashSet<string>(StringComparer.Ordinal);
            marker.Ramps = marker.Ramps ?? new List<RoofRamp>();
            marker.Floors = marker.Floors ?? new List<Building>();
            marker.Workbenches = marker.Workbenches ?? new List<Building>();
            marker.UpperRoofs = marker.UpperRoofs ?? new HashSet<string>(StringComparer.Ordinal);
            marker.Stairs = marker.Stairs ?? new List<FoundationStairs>();
            marker.Triangles = marker.Triangles ?? new List<Building>();
            marker.TriangleWalls = marker.TriangleWalls ?? new List<Building>();
            marker.TriangleRoofs = marker.TriangleRoofs ?? new HashSet<string>(StringComparer.Ordinal);
            marker.Steps = marker.Steps ?? new List<Building>();
            marker.Deployables = marker.Deployables ?? new List<Building>();
            marker.PitchedRoofs = marker.PitchedRoofs ?? new HashSet<string>(StringComparer.Ordinal);
            if (marker.Workbenches.Count > MaximumWorkbenches || marker.Workbenches.Any(piece => piece == null ||
                piece.Kind != "workbench" || string.IsNullOrWhiteSpace(piece.Id) || piece.Position?.IsValid != true ||
                piece.Position.Yaw != 0 || !Rules.AllowsBuilding(piece.Position.Map) || piece.Items?.Count > 0) ||
                marker.Workbenches.Select(piece => piece.Id).Distinct(StringComparer.Ordinal).Count() != marker.Workbenches.Count)
                throw new InvalidDataException("Invalid saved workbench catalog.");
            if (marker.Foundations.Any(foundation => foundation == null || foundation.Kind != "foundation" ||
                string.IsNullOrWhiteSpace(foundation.Id) || foundation.Position?.IsValid != true))
                throw new InvalidDataException("The foundation save contains an invalid placement.");
            var floorIds = new HashSet<string>(marker.Foundations.Select(piece => piece.Id), StringComparer.Ordinal);
            var checkedFloors = new List<Building>();
            foreach (var floor in marker.Floors)
            {
                if (floor == null || floor.Kind != "floor" || string.IsNullOrWhiteSpace(floor.Id) || !floorIds.Add(floor.Id) ||
                    floor.Position?.IsValid != true || !SupportedFloor.HasSupport(floor.Position, marker.Foundations) ||
                    marker.Foundations.Concat(checkedFloors).Any(piece => FoundationsOverlap(piece.Position, floor.Position)))
                    throw new InvalidDataException("A saved floor is invalid, unsupported or overlapping another tile.");
                checkedFloors.Add(floor);
            }
            var storageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (marker.Storage.Any(box => box == null || box.Kind != "storage" || !IsTarkovId(box.Id) ||
                !storageIds.Add(box.Id) || box.Position?.IsValid != true))
                throw new InvalidDataException("The storage save contains an invalid placement.");
            var doorwayIds = new HashSet<string>(StringComparer.Ordinal);
            var checkedDoorways = new List<FoundationEdgePiece>();
            foreach (var doorway in marker.EdgePieces)
            {
                if (doorway == null || string.IsNullOrWhiteSpace(doorway.Id) || !doorwayIds.Add(doorway.Id) ||
                    doorway.Position?.IsValid != true || !Enum.IsDefined(typeof(FoundationEdge), doorway.Edge) ||
                    (doorway.IsWall && doorway.DoorId != null) ||
                    (doorway.DoorId == null ? doorway.IsOpen : string.IsNullOrWhiteSpace(doorway.DoorId) || !doorwayIds.Add(doorway.DoorId)))
                    throw new InvalidDataException("The door save contains an invalid placement or identity.");
                var support = marker.Foundations.SingleOrDefault(piece => piece.Id == doorway.FoundationId);
                // Second-storey pieces (Level 1) stand on the roof of their foundation.
                if (doorway.Level < 0 || doorway.Level > 1 || (doorway.Level == 1 && !marker.RoofSupports.Contains(doorway.FoundationId)))
                    throw new InvalidDataException("A saved upper-storey piece has no roof to stand on.");
                var edgePosition = support == null ? null : FoundationEdgePiece.OnEdge(support.Position, doorway.Edge, doorway.Level);
                if (edgePosition == null || edgePosition.Map != doorway.Position.Map ||
                    edgePosition.X != doorway.Position.X || edgePosition.Y != doorway.Position.Y ||
                    edgePosition.Z != doorway.Position.Z || edgePosition.Yaw != doorway.Position.Yaw ||
                    checkedDoorways.Any(existing => existing.Occupies(doorway.Position)))
                    throw new InvalidDataException("A saved wall or doorway is unsupported or overlaps another edge piece.");
                checkedDoorways.Add(doorway);
            }
            foreach (var foundationId in marker.RoofSupports)
                if (!marker.Foundations.Any(piece => piece.Id == foundationId) ||
                    !FoundationEdgePiece.CanSupportRoof(marker.Foundations.First(piece => piece.Id == foundationId).Position, marker.EdgePieces, 0, Pillars(marker), TriWalls(marker)))
                    throw new InvalidDataException("The saved roof has no opposing supports.");
            var rampSupports = new HashSet<string>(StringComparer.Ordinal);
            foreach (var ramp in marker.Ramps)
            {
                if (ramp == null || !Enum.IsDefined(typeof(FoundationEdge), ramp.Edge) || !rampSupports.Add(ramp.FoundationId))
                    throw new InvalidDataException("The saved roof ramp has an invalid supporting edge.");
                var foundation = marker.Foundations.SingleOrDefault(piece => piece.Id == ramp.FoundationId);
                if (foundation == null || !CanAttachRamp(marker, foundation, ramp))
                    throw new InvalidDataException("The saved roof ramp cannot reach a supported roof from clear ground.");
            }
            var stairFoundations = new HashSet<string>(StringComparer.Ordinal);
            foreach (var stairs in marker.Stairs)
                if (stairs == null || string.IsNullOrWhiteSpace(stairs.Id) || !Enum.IsDefined(typeof(FoundationEdge), stairs.Facing) ||
                    !stairFoundations.Add(stairs.FoundationId ?? "") || !marker.Foundations.Any(piece => piece.Id == stairs.FoundationId) ||
                    marker.RoofSupports.Contains(stairs.FoundationId))
                    throw new InvalidDataException("Saved stairs are invalid or under a roof.");
            var triangleIds = new HashSet<string>(StringComparer.Ordinal);
            if (marker.Triangles.Any(piece => piece == null || piece.Kind != "triangle" || string.IsNullOrWhiteSpace(piece.Id) ||
                !triangleIds.Add(piece.Id) || piece.Position?.IsValid != true))
                throw new InvalidDataException("A saved triangle foundation is invalid.");
            var triangleWallIds = new HashSet<string>(StringComparer.Ordinal);
            if (marker.TriangleWalls.Any(piece => piece == null || (piece.Kind != "tri-wall" && piece.Kind != "tri-halfwall") ||
                string.IsNullOrWhiteSpace(piece.Id) || !triangleWallIds.Add(piece.Id) || piece.Position?.IsValid != true ||
                piece.Name == null || !triangleIds.Contains(piece.Name.Split('|')[0])))
                throw new InvalidDataException("A saved triangle wall is invalid.");
            if (marker.TriangleRoofs.Any(id => !triangleIds.Contains(id)))
                throw new InvalidDataException("A saved triangle roof has no triangle.");
            var stepIds = new HashSet<string>(StringComparer.Ordinal);
            if (marker.Steps.Any(piece => piece == null || piece.Kind != "steps" || string.IsNullOrWhiteSpace(piece.Id) || !stepIds.Add(piece.Id) ||
                piece.Position?.IsValid != true || piece.Name == null || !marker.Foundations.Any(f => piece.Name.StartsWith(f.Id + "|", StringComparison.Ordinal))))
                throw new InvalidDataException("Saved foundation steps are invalid.");
            var deployIds = new HashSet<string>(StringComparer.Ordinal);
            if (marker.Deployables.Any(piece => piece == null || !Deployable.Kinds.Contains(piece.Kind) || string.IsNullOrWhiteSpace(piece.Id) ||
                !deployIds.Add(piece.Id) || piece.Position?.IsValid != true || (piece.Kind == "sign" && !Deployable.ValidSignText(piece.Name))))
                throw new InvalidDataException("A saved base deployable is invalid.");
            foreach (string pitched in marker.PitchedRoofs)
            {
                var split = pitched?.Split('|');
                if (split == null || split.Length != 2 || !(split[1] == "0" ? marker.RoofSupports.Contains(split[0]) : split[1] == "1" && marker.UpperRoofs.Contains(split[0])))
                    throw new InvalidDataException("A saved pitched roof has no flat roof under it.");
            }
            return marker;
        }

        private static bool IsTarkovId(string id) => id != null && id.Length == 24 && id.All(Uri.IsHexDigit);

        [DataContract]
        private sealed class Marker
        {
            [DataMember(IsRequired = true)] public int Version { get; set; }
            [DataMember] public WorldPosition Position { get; set; }
            [DataMember] public int Wood { get; set; }
            [DataMember] public bool IsBedroll { get; set; }
            [DataMember(EmitDefaultValue = false)] public List<Building> Bedrolls { get; set; }
            [DataMember(EmitDefaultValue = false)] public string ActiveBedrollId { get; set; }
            [DataMember] public Dictionary<string, long> Trees { get; set; }
            [DataMember(EmitDefaultValue = false)] public Dictionary<string, int> TreeStrikes { get; set; }
            [DataMember] public List<Building> Foundations { get; set; }
            [DataMember(EmitDefaultValue = false)] public List<Building> Storage { get; set; }
            [DataMember(Name = "Doorways", EmitDefaultValue = false)] public List<FoundationEdgePiece> EdgePieces { get; set; }
            [DataMember(EmitDefaultValue = false)] public HashSet<string> RoofSupports { get; set; }
            [DataMember(EmitDefaultValue = false)] public List<RoofRamp> Ramps { get; set; }
            [DataMember(EmitDefaultValue = false)] public List<Building> Floors { get; set; }
            [DataMember(EmitDefaultValue = false)] public List<Building> Workbenches { get; set; }
            [DataMember(EmitDefaultValue = false)] public HashSet<string> UpperRoofs { get; set; }
            [DataMember(EmitDefaultValue = false)] public List<FoundationStairs> Stairs { get; set; }
            [DataMember(EmitDefaultValue = false)] public List<Building> Triangles { get; set; }
            [DataMember(EmitDefaultValue = false)] public List<Building> TriangleWalls { get; set; }
            [DataMember(EmitDefaultValue = false)] public HashSet<string> TriangleRoofs { get; set; }
            [DataMember(EmitDefaultValue = false)] public List<Building> Steps { get; set; }
            [DataMember(EmitDefaultValue = false)] public List<Building> Deployables { get; set; }
            // Pitched (gable) roofs over a flat roof: "foundationId|level".
            [DataMember(EmitDefaultValue = false)] public HashSet<string> PitchedRoofs { get; set; }
        }
    }

    public enum TreeHarvestResult { Depleted, Damaged, Harvested }
}
