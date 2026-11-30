using System;
using System.Collections.Generic;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Real-looking geometry for Survival building pieces and camp props, generated at runtime (nothing shipped).
    // Every piece is still the same scaled cube GameObject with the same BoxCollider and save data; only its visible
    // mesh is replaced by boards, battens, nails, logs or timbers built in real metres. The mesh is authored in the
    // piece's normalised local space (vertex / piece size) so the piece's own scale restores true proportions; UVs are
    // in metres per face so the native Tarkov wood tiles at the same size as on the metre-UV cubes.
    internal static class SurvivalModels
    {
        private struct Part
        {
            public Vector3 Center, Size; public Quaternion Rotation; public bool Prism; public float UvShift;
        }

        private static readonly Dictionary<string, Mesh> Cache = new Dictionary<string, Mesh>(StringComparer.Ordinal);
        private const string Prefix = "Tarkov Survival model ";

        internal static bool IsModel(Mesh mesh) => mesh != null && mesh.name.StartsWith(Prefix, StringComparison.Ordinal);

        // Returns null when the piece should stay a simple (metre-UV) timber, e.g. thin posts and small props.
        internal static Mesh For(SurfaceKind kind, Vector3 size)
        {
            // The bedroll (0.75 x 0.1 x 1.85 m canvas piece): padded mat, rolled head end and a folded blanket.
            if (kind == SurfaceKind.Canvas && Mathf.Abs(size.x - .75f) < .02f && Mathf.Abs(size.y - .1f) < .02f && Mathf.Abs(size.z - 1.85f) < .03f)
            {
                const string bedKey = "bedroll";
                if (Cache.TryGetValue(bedKey, out var bed) && bed != null) return bed;
                var bedParts = new List<Part>
                {
                    new Part { Center = new Vector3(0, -.025f, .08f), Size = new Vector3(.7f, .045f, 1.62f), Rotation = Quaternion.identity },
                    new Part { Center = new Vector3(0, .02f, -.78f), Size = new Vector3(.72f, .15f, .15f), Rotation = Quaternion.identity, Prism = true, UvShift = .3f },
                    new Part { Center = new Vector3(.01f, .012f, .42f), Size = new Vector3(.66f, .03f, .78f), Rotation = Quaternion.Euler(0, 2f, 0), UvShift = .7f },
                    new Part { Center = new Vector3(.01f, .03f, .06f), Size = new Vector3(.66f, .025f, .08f), Rotation = Quaternion.identity, Prism = true, UvShift = .5f }
                };
                bed = Build(bedParts, size, Prefix + bedKey);
                Cache[bedKey] = bed;
                return bed;
            }
            if (kind == SurfaceKind.Canvas || kind == SurfaceKind.Stone) return null;
            var sorted = new List<float> { size.x, size.y, size.z }; sorted.Sort();
            if (sorted[1] < .3f) return null;                 // posts, rails, legs: a single timber reads best
            string style = kind == SurfaceKind.Logs ? "deck" : kind == SurfaceKind.Door ? "door" : kind == SurfaceKind.Crate ? "crate" : "panel";
            if (style == "deck" && sorted[0] > .9f) style = "panel";
            if (style == "panel" && sorted[0] > .25f) return null; // thick blocks (camp counters' bases etc.)
            string key = style + "|" + Mathf.Round(size.x * 100) + "|" + Mathf.Round(size.y * 100) + "|" + Mathf.Round(size.z * 100);
            if (Cache.TryGetValue(key, out var cached) && cached != null) return cached;
            var parts = new List<Part>();
            var seed = new System.Random(key.GetHashCode());
            switch (style)
            {
                case "deck": Deck(parts, size, seed); break;
                case "door": Door(parts, size, seed); break;
                case "crate": Crate(parts, size, seed); break;
                default: Panel(parts, size, seed, false); break;
            }
            var mesh = Build(parts, size, Prefix + key);
            Cache[key] = mesh;
            return mesh;
        }

        // Metal bits (hinges, handle, nails' heads would be too small) for doors: separate mesh drawn with a dark material.
        internal static Mesh DoorHardware(Vector3 size)
        {
            string key = "hardware|" + Mathf.Round(size.x * 100) + "|" + Mathf.Round(size.y * 100) + "|" + Mathf.Round(size.z * 100);
            if (Cache.TryGetValue(key, out var cached) && cached != null) return cached;
            Axes(size, out int across, out int along, out int normal);
            float w = size[across], h = size[along], t = size[normal];
            var parts = new List<Part>();
            float hingeX = -w / 2 + .14f;
            foreach (float y in new[] { -h / 2 + .32f, h / 2 - .32f })
                parts.Add(Box(Map(across, along, normal, hingeX, y, -t / 2 - .006f), Map3(across, along, normal, .26f, .05f, .012f)));
            parts.Add(Box(Map(across, along, normal, w / 2 - .12f, -.02f, -t / 2 - .02f), Map3(across, along, normal, .03f, .16f, .03f)));
            parts.Add(Box(Map(across, along, normal, w / 2 - .12f, -.02f, t / 2 + .02f), Map3(across, along, normal, .03f, .16f, .03f)));
            var mesh = Build(parts, size, Prefix + key);
            Cache[key] = mesh;
            return mesh;
        }

        // ---- styles (all in metres, piece centred at the origin) ----

        // Boards with small gaps along the panel's longer face axis, battens across them on the back, nail heads.
        private static void Panel(List<Part> parts, Vector3 size, System.Random seed, bool doorLike)
        {
            Axes(size, out int across, out int along, out int normal);
            float w = size[across], h = size[along], t = size[normal];
            float boardT = t * .62f, battenT = t - boardT;
            // Boards on the face side, battens behind. Horizontal panels (tables, roofs, floors) face up: battens go underneath.
            float face = normal == 1 ? 1f : -1f;
            int count = Mathf.Max(2, Mathf.RoundToInt(w / .19f));
            float pitch = w / count, gap = Mathf.Min(.012f, pitch * .08f);
            for (int i = 0; i < count; i++)
            {
                float jitter = (float)(seed.NextDouble() - .5) * .003f + (i % 2 == 0 ? .003f : -.003f);
                float x = -w / 2 + pitch * (i + .5f);
                float len = h - (float)seed.NextDouble() * .015f;
                parts.Add(new Part { Center = Map(across, along, normal, x, 0, face * (t / 2 - boardT / 2) + jitter), Size = Map3(across, along, normal, pitch - gap, len, boardT), Rotation = Quaternion.identity, UvShift = BoardShift(seed) });
            }
            if (h > .6f && battenT > .01f)
            {
                int battens = h > 1.6f ? 3 : 2;
                for (int b = 0; b < battens; b++)
                {
                    float y = battens == 2 ? (b == 0 ? -h / 2 + .18f : h / 2 - .18f) : -h / 2 + .2f + b * (h - .4f) / 2f;
                    parts.Add(Box(Map(across, along, normal, 0, y, -face * (t / 2 - battenT / 2)), Map3(across, along, normal, w - .02f, .11f, battenT)));
                    for (int i = 0; i < count; i++)
                    {
                        float x = -w / 2 + pitch * (i + .5f);
                        foreach (float dy in new[] { -.03f, .03f })
                            parts.Add(Box(Map(across, along, normal, x, y + dy, face * (t / 2 + .002f)), Map3(across, along, normal, .012f, .012f, .006f)));
                    }
                }
            }
            // Upright wall panels get a timber frame on the face side: a top plate, a sill and end studs, so a wall reads
            // as a built wall (framed, with shadow lines) rather than a slab of boards, and neighbouring walls meet on a
            // stud. Doors keep their plain ledged-and-braced look.
            if (!doorLike && normal != 1 && along == 1 && h > 1.2f && w > .8f)
            {
                float frame = Mathf.Min(.09f, w * .06f), proud = Mathf.Min(.012f, t * .15f);
                float zFace = face * (t / 2 + proud / 2 - .001f);
                parts.Add(new Part { Center = Map(across, along, normal, 0, h / 2 - frame / 2, zFace), Size = Map3(across, along, normal, w, frame, boardT * .5f + proud), Rotation = Quaternion.identity, UvShift = 1.3f });
                parts.Add(new Part { Center = Map(across, along, normal, 0, -h / 2 + frame * .6f, zFace), Size = Map3(across, along, normal, w, frame * 1.2f, boardT * .5f + proud), Rotation = Quaternion.identity, UvShift = 2.1f });
                foreach (float sx in new[] { -1f, 1f })
                    parts.Add(new Part { Center = Map(across, along, normal, sx * (w / 2 - frame / 2), 0, zFace), Size = Map3(across, along, normal, frame, h, boardT * .5f + proud), Rotation = Quaternion.identity, UvShift = sx > 0 ? .4f : 2.7f });
            }
            if (doorLike && h > 1f)
            {
                // Diagonal brace between the battens on the back (classic ledged-and-braced door).
                float rise = h - .4f, run = w - .12f;
                float angle = Mathf.Atan2(rise, run) * Mathf.Rad2Deg;
                var rotation = Quaternion.AngleAxis(angle, AxisVector(normal));
                parts.Add(new Part { Center = Map(across, along, normal, 0, 0, -face * (t / 2 - battenT / 2)), Size = Map3(across, along, normal, Mathf.Sqrt(rise * rise + run * run), .1f, battenT * .95f), Rotation = rotation });
            }
        }

        // Per-board texture offset for plank panels. The Woods/Shoreline/Lighthouse plank surface (sarai01-wood) is a
        // 1024 px atlas whose right ~10% is a bark strip; at the planks' 0.45 repeats per metre a board that landed there
        // showed as a column of bark in the wall. Offsets keep every board's U inside the plank band [0.02, 0.88] of the
        // texture (whole repeats added for variety); on other textures the band is simply a narrower random range.
        private static float BoardShift(System.Random seed) => ((int)(seed.NextDouble() * 4) + .02f + (float)seed.NextDouble() * .77f) / .45f;

        private static void Door(List<Part> parts, Vector3 size, System.Random seed) => Panel(parts, size, seed, true);

        // Foundation: a plank deck on top of a log crib (perimeter logs + one middle sleeper).
        private static void Deck(List<Part> parts, Vector3 size, System.Random seed)
        {
            float w = size.x, h = size.y, d = size.z;
            float deckT = Mathf.Min(.07f, h * .3f), logR = Mathf.Min(.14f, (h - deckT) * .55f);
            int count = Mathf.Max(2, Mathf.RoundToInt(w / .2f));
            float pitch = w / count;
            for (int i = 0; i < count; i++)
                parts.Add(new Part { Center = new Vector3(-w / 2 + pitch * (i + .5f), h / 2 - deckT / 2, 0), Size = new Vector3(pitch - .01f, deckT, d - (float)seed.NextDouble() * .02f), Rotation = Quaternion.identity, UvShift = (float)seed.NextDouble() * 3f });
            float y = h / 2 - deckT - logR;
            // Logs along Z under the board ends and the middle, and along X at the front/back edges.
            foreach (float x in new[] { -w / 2 + logR, 0f, w / 2 - logR })
                parts.Add(new Part { Center = new Vector3(x, y, 0), Size = new Vector3(logR * 2, logR * 2, d), Rotation = Quaternion.identity, Prism = true, UvShift = (float)seed.NextDouble() * 2f });
            foreach (float z in new[] { -d / 2 + logR, d / 2 - logR })
                parts.Add(new Part { Center = new Vector3(0, y - logR * .9f, z), Size = new Vector3(w, logR * 2, logR * 2), Rotation = Quaternion.identity, Prism = true, UvShift = (float)seed.NextDouble() * 2f });
            // Fill the rest of the height below the logs so the collider footprint still looks solid from the side.
            float skirt = h / 2 + y - logR * 1.9f;
            if (skirt > .02f) parts.Add(Box(new Vector3(0, -h / 2 + skirt / 2, 0), new Vector3(w - .1f, skirt, d - .1f)));
        }

        // Storage crate: boards on every side plus corner posts.
        private static void Crate(List<Part> parts, Vector3 size, System.Random seed)
        {
            float post = Mathf.Min(.07f, Mathf.Min(size.x, size.z) * .12f);
            for (int sx = -1; sx <= 1; sx += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                    parts.Add(Box(new Vector3(sx * (size.x / 2 - post / 2), 0, sz * (size.z / 2 - post / 2)), new Vector3(post, size.y, post)));
            float board = .02f;
            int rows = Mathf.Max(2, Mathf.RoundToInt(size.y / .14f));
            float rowH = size.y / rows;
            for (int r = 0; r < rows; r++)
            {
                float y = -size.y / 2 + rowH * (r + .5f), hh = rowH - .008f;
                parts.Add(new Part { Center = new Vector3(0, y, size.z / 2 - board / 2), Size = new Vector3(size.x - post * 2, hh, board), Rotation = Quaternion.identity, UvShift = r * .7f });
                parts.Add(new Part { Center = new Vector3(0, y, -size.z / 2 + board / 2), Size = new Vector3(size.x - post * 2, hh, board), Rotation = Quaternion.identity, UvShift = r * .9f });
                parts.Add(new Part { Center = new Vector3(size.x / 2 - board / 2, y, 0), Size = new Vector3(board, hh, size.z - post * 2), Rotation = Quaternion.identity, UvShift = r * 1.1f });
                parts.Add(new Part { Center = new Vector3(-size.x / 2 + board / 2, y, 0), Size = new Vector3(board, hh, size.z - post * 2), Rotation = Quaternion.identity, UvShift = r * 1.3f });
            }
            int lid = Mathf.Max(2, Mathf.RoundToInt(size.x / .16f));
            for (int i = 0; i < lid; i++)
                parts.Add(new Part { Center = new Vector3(-size.x / 2 + size.x / lid * (i + .5f), size.y / 2 - board / 2, 0), Size = new Vector3(size.x / lid - .008f, board, size.z), Rotation = Quaternion.identity, UvShift = i * .5f });
            parts.Add(Box(new Vector3(0, 0, 0), new Vector3(size.x - .06f, size.y - .06f, size.z - .06f)));   // dark inside
        }

        // ---- geometry ----

        private static Part Box(Vector3 center, Vector3 size) => new Part { Center = center, Size = size, Rotation = Quaternion.identity };

        // Thinnest axis is the panel normal; boards run along the longer of the other two.
        private static void Axes(Vector3 size, out int across, out int along, out int normal)
        {
            normal = size.x <= size.y && size.x <= size.z ? 0 : size.y <= size.z ? 1 : 2;
            int a = normal == 0 ? 1 : 0, b = normal == 2 ? 1 : 2;
            if (size[a] >= size[b]) { along = a; across = b; } else { along = b; across = a; }
            // Walls/doors: boards vertical when the panel is upright.
            if (normal != 1 && (a == 1 || b == 1))
            {
                int horizontal = a == 1 ? b : a;
                // Tall panels (walls, doors): vertical boards; wide low ones (signs, bench backs): horizontal boards.
                if (size[1] >= .8f * size[horizontal]) { along = 1; across = horizontal; } else { along = horizontal; across = 1; }
            }
            // Long narrow flat pieces (ramps): boards run across as treads.
            else if (normal == 1 && size[along] > 2.5f * size[across]) { int swap = along; along = across; across = swap; }
        }

        private static Vector3 AxisVector(int axis) => axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward;

        private static Vector3 Map(int across, int along, int normal, float x, float y, float z)
        { var v = Vector3.zero; v[across] = x; v[along] = y; v[normal] = z; return v; }

        private static Vector3 Map3(int across, int along, int normal, float x, float y, float z)
        { var v = Vector3.zero; v[across] = x; v[along] = y; v[normal] = z; return v; }

        private static Mesh Build(List<Part> parts, Vector3 pieceSize, string name)
        {
            var vertices = new List<Vector3>(); var normals = new List<Vector3>(); var tangents = new List<Vector4>();
            var uvs = new List<Vector2>(); var triangles = new List<int>();
            var inv = new Vector3(1f / Mathf.Max(pieceSize.x, 1e-4f), 1f / Mathf.Max(pieceSize.y, 1e-4f), 1f / Mathf.Max(pieceSize.z, 1e-4f));
            foreach (var part in parts)
            {
                if (part.Prism) AddPrism(part, vertices, normals, tangents, uvs, triangles);
                else AddBox(part, vertices, normals, tangents, uvs, triangles);
            }
            // Into the piece's normalised space: positions shrink by the size, normals/tangents compensate so the
            // piece's non-uniform scale gives the true shading.
            for (int i = 0; i < vertices.Count; i++)
            {
                vertices[i] = Vector3.Scale(vertices[i], inv);
                normals[i] = Vector3.Scale(normals[i], pieceSize).normalized;
                var t = tangents[i];
                var tv = Vector3.Scale(new Vector3(t.x, t.y, t.z), inv).normalized;
                tangents[i] = new Vector4(tv.x, tv.y, tv.z, t.w);
            }
            var mesh = new Mesh { name = name };
            if (vertices.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(vertices); mesh.SetNormals(normals); mesh.SetTangents(tangents); mesh.SetUVs(0, uvs); mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void AddBox(Part part, List<Vector3> v, List<Vector3> n, List<Vector4> tg, List<Vector2> uv, List<int> tri)
        {
            var faces = new[] { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
            foreach (var face in faces)
            {
                Vector3 u = face.x != 0 ? Vector3.forward : Vector3.right;
                Vector3 w = face.y != 0 ? Vector3.forward : Vector3.up;
                float su = Vector3.Scale(u, part.Size).magnitude, sw = Vector3.Scale(w, part.Size).magnitude;
                int start = v.Count;
                var corners = new[] { -u - w, u - w, u + w, -u + w };
                bool swap = su > sw * 1.5f;
                Vector3 tu = swap ? w : u, tv = swap ? u : w;   // texture U / V directions on this face
                float sign = Vector3.Dot(Vector3.Cross(face, tu), tv) >= 0f ? 1f : -1f;
                foreach (var c in corners)
                {
                    var local = Vector3.Scale(face * .5f + c * .5f, part.Size);
                    v.Add(part.Center + part.Rotation * local);
                    n.Add(part.Rotation * face);
                    var tw = part.Rotation * tu; tg.Add(new Vector4(tw.x, tw.y, tw.z, sign));
                    // Native plank textures run their boards along V: put V along the board's long side on every face
                    // (horizontal boards on table tops, roofs and floors otherwise looked like tiles).
                    float cu = (Vector3.Dot(c, u) * .5f + .5f) * su, cw = (Vector3.Dot(c, w) * .5f + .5f) * sw;
                    uv.Add(swap ? new Vector2(cw + part.UvShift * .37f, cu + part.UvShift) : new Vector2(cu + part.UvShift, cw + part.UvShift * .37f));
                }
                if (Vector3.Dot(Vector3.Cross(u, w), face) > 0f) tri.AddRange(new[] { start, start + 1, start + 2, start, start + 2, start + 3 });
                else tri.AddRange(new[] { start, start + 2, start + 1, start, start + 3, start + 2 });
            }
        }

        // Eight-sided log along the part's longest axis.
        private static void AddPrism(Part part, List<Vector3> v, List<Vector3> n, List<Vector4> tg, List<Vector2> uv, List<int> tri)
        {
            int axis = part.Size.x >= part.Size.y && part.Size.x >= part.Size.z ? 0 : part.Size.y >= part.Size.z ? 1 : 2;
            Vector3 dir = AxisVector(axis), a = AxisVector((axis + 1) % 3), b = AxisVector((axis + 2) % 3);
            float length = part.Size[axis], ra = part.Size[(axis + 1) % 3] * .5f, rb = part.Size[(axis + 2) % 3] * .5f;
            const int sides = 8;
            float circumference = Mathf.PI * (ra + rb);
            for (int s = 0; s < sides; s++)
            {
                float a0 = s * Mathf.PI * 2 / sides, a1 = (s + 1) * Mathf.PI * 2 / sides, am = (a0 + a1) * .5f;
                var p0 = a * (Mathf.Cos(a0) * ra) + b * (Mathf.Sin(a0) * rb);
                var p1 = a * (Mathf.Cos(a1) * ra) + b * (Mathf.Sin(a1) * rb);
                var normal = (a * Mathf.Cos(am) + b * Mathf.Sin(am)).normalized;
                int start = v.Count;
                var quad = new[] { p0 - dir * length / 2, p1 - dir * length / 2, p1 + dir * length / 2, p0 + dir * length / 2 };
                float u0 = s * circumference / sides, u1 = (s + 1) * circumference / sides;
                var uvq = new[] { new Vector2(u0 + part.UvShift, 0), new Vector2(u1 + part.UvShift, 0), new Vector2(u1 + part.UvShift, length), new Vector2(u0 + part.UvShift, length) };
                for (int k = 0; k < 4; k++)
                {
                    v.Add(part.Center + part.Rotation * quad[k]); n.Add(part.Rotation * normal);
                    var tw = part.Rotation * (p1 - p0).normalized; tg.Add(new Vector4(tw.x, tw.y, tw.z, 1f)); uv.Add(uvq[k]);
                }
                if (Vector3.Dot(Vector3.Cross(quad[1] - quad[0], quad[2] - quad[0]), normal) > 0f) tri.AddRange(new[] { start, start + 1, start + 2, start, start + 2, start + 3 });
                else tri.AddRange(new[] { start, start + 2, start + 1, start, start + 3, start + 2 });
            }
            // End caps (octagon fans).
            foreach (float end in new[] { -1f, 1f })
            {
                int center = v.Count; var normal = dir * end;
                v.Add(part.Center + part.Rotation * (dir * end * length / 2)); n.Add(part.Rotation * normal); tg.Add(new Vector4(a.x, a.y, a.z, 1)); uv.Add(new Vector2(.5f, .5f));
                for (int s = 0; s < sides; s++)
                {
                    float an = s * Mathf.PI * 2 / sides;
                    var p = a * (Mathf.Cos(an) * ra) + b * (Mathf.Sin(an) * rb) + dir * end * length / 2;
                    v.Add(part.Center + part.Rotation * p); n.Add(part.Rotation * normal); tg.Add(new Vector4(a.x, a.y, a.z, 1)); uv.Add(new Vector2(.5f + Mathf.Cos(an) * ra, .5f + Mathf.Sin(an) * rb));
                }
                for (int s = 0; s < sides; s++)
                {
                    int i0 = center + 1 + s, i1 = center + 1 + (s + 1) % sides;
                    if (Vector3.Dot(Vector3.Cross(v[i0] - v[center], v[i1] - v[center]), part.Rotation * normal) > 0f) tri.AddRange(new[] { center, i0, i1 });
                    else tri.AddRange(new[] { center, i1, i0 });
                }
            }
        }
    }
}
