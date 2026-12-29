using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using P2 = System.Numerics.Vector2;
using P3 = System.Numerics.Vector3;

namespace Yesla.Visual
{
    /// <summary>
    /// Buildings as plain blocks that grow out of the ground once the car has seen them. They are cut to a low height, so
    /// they frame the street and do not hide it; one that still stands between the viewer and the car turns see-through. The shapes come
    /// from the buildings' collision geometry: a box collider becomes a box, a mesh collider shows its own simplified
    /// mesh. Footprint and roof line stay true, and the detailed render meshes, which the scene has statically
    /// batched into large combined meshes, are not needed.
    ///
    /// The town has about 8000 colliders within 120 m of a street, and reading them all at once took 80 ms. The
    /// world is cut into square cells instead; one cell is read per picture and kept, since buildings do
    /// not move. Driving on only reads the cells that come into range.
    ///
    /// A block shows only once the car has seen it: a ray from the car's camera height reaches it before anything
    /// else. Foundations under the road, cellars, interior walls and the back row behind a facade never get a clear
    /// line and stay out of the picture. A block seen once stays, the way the car remembers what it drove past.
    /// </summary>
    internal static class VizBuildings
    {
        /// <summary>Lower than this is a kerb, a bench or a low wall, not a building.</summary>
        private const float MinHeight = 2.5f;
        /// <summary>Narrower than this on its longer side is a pole or a sign.</summary>
        private const float MinFootprint = 2.5f;
        /// <summary>Wider than this is ground or a terrain piece, not a building.</summary>
        private const float MaxFootprint = 150f;
        /// <summary>A bottom this far above the car hangs in the air: a shelter roof or an awning the car drives under.</summary>
        private const float Overhead = 2f;
        /// <summary>What stands out of a road less than this belongs to the road: a bridge's pillars.</summary>
        private const float InRoad = 0.8f;
        private const float CellSize = 25f;
        /// <summary>A cell that takes longer than this to read is reported.</summary>
        private const double SlowCellMs = 6.0;
        /// <summary>Height of the car's cameras above its pivot.</summary>
        private const float EyeHeight = 1.4f;
        /// <summary>Unseen blocks checked for a clear line per picture, three rays each.</summary>
        private const int LooksPerTick = 4;
        /// <summary>No block is drawn higher than this.</summary>
        private const float Tallest = 4.5f;
        /// <summary>A collider with more triangles than this is drawn as its bounding box.</summary>
        private const int MostTriangles = 1500;
        private const float GrowSeconds = 0.45f;
        /// <summary>A building the car passes this close is in plain view even where its collider hides behind
        /// a fence or a hedge.</summary>
        private const float SeenUpClose = 4f;

        private sealed class Block
        {
            internal Collider Collider;
            internal IntPtr Pointer;
            /// <summary>The collider's own mesh, or null for a plain box.</summary>
            internal Mesh Source;
            internal Vector3 Position, Scale;
            internal Quaternion Rotation;
            internal Bounds Bounds;
            internal bool Seen;
            /// <summary>What is drawn: the block in world size, its foot at zero.</summary>
            internal Mesh Shown;
            internal bool Failed;
            internal float Since;
            internal P3 Min, Max;
        }

        private static readonly Dictionary<(int, int), List<Block>> Cells = new Dictionary<(int, int), List<Block>>();
        private static readonly HashSet<IntPtr> Taken = new HashSet<IntPtr>();
        private static readonly List<Block> Unseen = new List<Block>();
        private static readonly List<Block> Active = new List<Block>();
        private static readonly int Invisible = LayerMask.NameToLayer("Invisible");
        /// <summary>What blocks the view: everything but cars, people and invisible walls.</summary>
        private static readonly int Solid = Physics.DefaultRaycastLayers & ~LayerMask.GetMask("Invisible", "Vehicle", "NPC", "Player");
        private static (int, int) _shownAround = (int.MinValue, int.MinValue);
        private static int _shownCells = -1;
        private static int _look;
        private static bool _reported;
        private static int _boxed, _overRoad, _small, _overhead, _huge, _moving, _shape, _hidden, _colliders, _seen, _seenLogged;
        private static float _nextSeenLog;
        private static double _slowest;

        /// <summary>
        /// Reads at most one missing cell within <paramref name="radius"/>, nearest first, looks for a clear line to
        /// some of the blocks not seen yet, and lines up the seen blocks of every read cell in range for <see cref="Draw"/>.
        /// </summary>
        internal static void Tick(Vector3 centre, float radius)
        {
            (int, int) here = CellOf(centre);
            int reach = Mathf.CeilToInt(radius / CellSize);
            (int, int) next = (0, 0);
            bool missing = false;
            float best = float.MaxValue;
            int inRange = 0;
            for (int dx = -reach; dx <= reach; dx++)
                for (int dz = -reach; dz <= reach; dz++)
                {
                    var cell = (here.Item1 + dx, here.Item2 + dz);
                    if (Flat(CellCentre(cell, centre.y) - centre).magnitude > radius + CellSize * 0.71f) continue;
                    if (Cells.ContainsKey(cell)) { inRange++; continue; }
                    float d = dx * dx + dz * dz;
                    if (d < best) { best = d; next = cell; missing = true; }
                }

            if (missing)
            {
                Read(next, centre.y);
                inRange++;
            }
            if (missing || here != _shownAround || inRange != _shownCells) Show(here, reach, centre, radius, inRange);
            Look(centre + Vector3.up * EyeHeight);
            if (!missing && !_reported)
            {
                _reported = true;
                Core.Log.Msg("[Viz] buildings: " + Cells.Values.Sum(l => l.Count) + " block(s) in " + Cells.Count + " cell(s) of " + CellSize + " m from "
                             + _colliders + " collider(s); skipped " + _small + " small, " + _overhead + " overhead, " + _huge + " ground-sized, "
                             + _moving + " moving, " + _hidden + " invisible, " + _shape + " other shapes; slowest cell " + _slowest.ToString("F1") + " ms.");
            }
            if (_seen != _seenLogged && Time.unscaledTime >= _nextSeenLog)
            {
                _seenLogged = _seen;
                _nextSeenLog = Time.unscaledTime + 10f;
                Core.Log.Msg("[Viz] buildings: " + _seen + " of " + Cells.Values.Sum(l => l.Count) + " block(s) seen so far, " + _boxed + " drawn as a box, " + _overRoad + " left out over the road, " + Unseen.Count + " in range still hidden from the car.");
            }
        }

        /// <summary>
        /// Casts rays from <paramref name="eye"/> at a few unseen blocks in range, in turn: to the middle of the
        /// block, to its top middle and to its closest point. The first solid thing a ray meets decides; cars,
        /// people and invisible walls are looked through.
        /// </summary>
        private static void Look(Vector3 eye)
        {
            if (Unseen.Count == 0) return;
            int looks = Mathf.Min(LooksPerTick, Unseen.Count);
            for (int n = 0; n < looks && Unseen.Count > 0; n++)
            {
                if (_look >= Unseen.Count) _look = 0;
                Block b = Unseen[_look];
                if (b.Seen) { Unseen.RemoveAt(_look); continue; }
                bool clear;
                try { clear = Visible(eye, b); }
                catch (Exception e)
                {
                    Core.Log.Error("[Viz] buildings: line-of-sight check failed, the block stays hidden: " + e.Message);
                    Unseen.RemoveAt(_look);
                    continue;
                }
                if (!clear) { _look++; continue; }
                b.Seen = true;
                _seen++;
                Unseen.RemoveAt(_look);
                b.Since = Time.unscaledTime;
                Active.Add(b);
            }
        }

        private static bool Visible(Vector3 eye, Block b)
        {
            if (b.Collider == null) return false;
            Vector3 near = b.Bounds.ClosestPoint(eye);
            if (Flat(near - eye).magnitude < SeenUpClose && near.y > eye.y - EyeHeight - 0.5f) return true;
            Vector3 top = b.Bounds.center;
            top.y = b.Bounds.max.y - 0.3f;
            return Clear(eye, b.Bounds.center, b.Pointer) || Clear(eye, top, b.Pointer) || Clear(eye, near, b.Pointer);
        }

#if DEBUG
        /// <summary>The <paramref name="count"/> nearest blocks in range the car has not seen, each with what the
        /// ray to its middle meets first instead.</summary>
        internal static string DescribeHidden(Vector3 pos, int count)
        {
            Vector3 eye = pos + Vector3.up * EyeHeight;
            var sb = new System.Text.StringBuilder();
            sb.Append(Unseen.Count).Append(" unseen in range, ").Append(Active.Count).Append(" shown");
            foreach (Block b in Unseen.Where(x => x.Collider != null).OrderBy(x => (x.Bounds.ClosestPoint(eye) - eye).sqrMagnitude).Take(count))
            {
                Vector3 d = b.Bounds.center - eye;
                string first = "nothing";
                RaycastHit[] hits = Physics.RaycastAll(eye, d.normalized, d.magnitude + 1f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                float best = float.MaxValue;
                for (int i = 0; i < hits.Length; i++)
                {
                    Collider c = hits[i].collider;
                    if (c == null || c.attachedRigidbody != null || c.gameObject.layer == Invisible) continue;
                    if (hits[i].distance < best) { best = hits[i].distance; first = Name(c) + " at " + best.ToString("F1") + " m"; }
                }
                sb.Append("\n  ").Append(Name(b.Collider)).Append(" ").Append(b.Bounds.size.ToString("F1")).Append(" top ")
                  .Append((b.Bounds.max.y - pos.y).ToString("F1")).Append(" m, ").Append(d.magnitude.ToString("F0")).Append(" m away: ray meets ").Append(first);
            }
            return sb.ToString();
        }

        private static string Name(Collider c)
        {
            Transform up = c.transform.parent;
            return (up != null ? up.name + "/" : "") + c.name + " [" + LayerMask.LayerToName(c.gameObject.layer) + "]";
        }
#endif

        /// <summary>Whether the first solid thing on the line from <paramref name="eye"/> towards
        /// <paramref name="at"/> is the collider <paramref name="target"/>.</summary>
        private static bool Clear(Vector3 eye, Vector3 at, IntPtr target)
        {
            Vector3 d = at - eye;
            float len = d.magnitude;
            if (len < 0.01f) return true;
            if (!Physics.Raycast(eye, d / len, out RaycastHit hit, len + 1f, Solid, QueryTriggerInteraction.Ignore)) return false;
            Collider c = hit.collider;
            return c != null && c.Pointer == target;
        }

        private static void Read((int, int) cell, float y)
        {
            var sw = Stopwatch.StartNew();
            var blocks = new List<Block>();
            Cells[cell] = blocks;
            Collider[] hits;
            try
            {
                Vector3 c = CellCentre(cell, y);
                hits = Physics.OverlapBox(c, new Vector3(CellSize * 0.5f, 300f, CellSize * 0.5f), Quaternion.identity,
                                          Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            }
            catch (Exception e)
            {
                Core.Log.Error("[Viz] reading the buildings of cell " + cell + " failed, the cell stays empty: " + e);
                return;
            }

            foreach (Collider c in hits)
            {
                if (c == null || !Taken.Add(c.Pointer)) continue;
                _colliders++;
                // Cars, people and anything else that moves carries a rigidbody; the world's buildings do not.
                if (c.attachedRigidbody != null) { _moving++; continue; }
                if (c.gameObject.layer == Invisible) { _hidden++; continue; }
                Bounds b = c.bounds;
                float wide = Mathf.Max(b.size.x, b.size.z);
                if (b.size.y < MinHeight || wide < MinFootprint) { _small++; continue; }
                if (wide > MaxFootprint) { _huge++; continue; }
                if (b.min.y > y + Overhead) { _overhead++; continue; }

                Transform t = c.transform;
                BoxCollider box = c.TryCast<BoxCollider>();
                MeshCollider mc = box == null ? c.TryCast<MeshCollider>() : null;
                if (box != null)
                    blocks.Add(new Block { Collider = c, Pointer = c.Pointer, Bounds = b, Position = t.TransformPoint(box.center), Rotation = t.rotation, Scale = Vector3.Scale(t.lossyScale, box.size) });
                else if (mc != null && mc.sharedMesh != null)
                    blocks.Add(new Block { Collider = c, Pointer = c.Pointer, Bounds = b, Source = mc.sharedMesh, Position = t.position, Rotation = t.rotation, Scale = t.lossyScale });
                else _shape++;
            }
            double ms = sw.Elapsed.TotalMilliseconds;
            if (ms > _slowest) _slowest = ms;
            if (ms > SlowCellMs) Core.Log.Warning("[Viz] buildings: cell " + cell + " took " + ms.ToString("F1") + " ms for " + hits.Length + " collider(s).");
        }

        /// <summary>Shows the seen blocks of the cells in range, hides those that left it, and lines up the unseen
        /// ones in range for <see cref="Look"/>.</summary>
        private static void Show((int, int) here, int reach, Vector3 centre, float radius, int inRange)
        {
            Active.Clear();
            Unseen.Clear();
            for (int dx = -reach; dx <= reach; dx++)
                for (int dz = -reach; dz <= reach; dz++)
                {
                    var cell = (here.Item1 + dx, here.Item2 + dz);
                    if (!Cells.TryGetValue(cell, out List<Block> blocks)) continue;
                    if (Flat(CellCentre(cell, centre.y) - centre).magnitude > radius + CellSize * 0.71f) continue;
                    foreach (Block b in blocks)
                    {
                        if (!b.Seen) { Unseen.Add(b); continue; }
                        Active.Add(b);
                    }
                }
            _look = 0;
            _shownAround = here;
            _shownCells = inRange;
        }

        /// <summary>
        /// Adds the blocks in view to the picture: with <paramref name="ghosts"/> false those that stand clear, with true
        /// those between <paramref name="eye"/> and the car at <paramref name="car"/>.
        /// </summary>
        internal static void Draw(Vector3 eye, Vector3 look, Vector3 car, Material mat, bool ghosts)
        {
            P3 e = Sheet.Of(eye), l = Sheet.Of(look), to = Sheet.Of(car) + new P3(0f, 1f, 0f);
            float now = Time.unscaledTime;
            foreach (Block b in Active)
            {
                if (b.Failed) continue;
                if (b.Shown == null)
                {
                    // Building a block's mesh takes a moment, so a new street spreads over several pictures.
                    if (ghosts || _built >= 3) continue;
                    // What crosses a road is settled once, so the road there has to be known: after getting into another car it is still the old place's.
                    if (VizScene.Ground == null || !VizScene.Ground.Covers(Sheet.Of(b.Bounds.min), Sheet.Of(b.Bounds.max))) continue;
                    _built++;
                    try { Make(b); }
                    catch (Exception x) { b.Failed = true; Core.Log.Error("[Viz] buildings: a block could not be built and stays out: " + x.Message); continue; }
                    if (b.Failed) continue;
                }
                P3 mid = (b.Min + b.Max) * 0.5f, d = mid - e;
                float reach = (b.Max - b.Min).Length() * 0.5f, ahead = P3.Dot(d, l);
                if (ahead < -reach || d.Length() - reach > 95f) continue;
                if (MathF.Sqrt(MathF.Max(0f, d.LengthSquared() - ahead * ahead)) > reach * 1.4f + MathF.Max(0f, ahead) * 0.65f + 2f) continue;
                if (Between(b, e, to) != ghosts) continue;
                float k = Math.Clamp((now - b.Since) / GrowSeconds, 0.02f, 1f);
                k = 1f - (1f - k) * (1f - k) * (1f - k);
                VizPaint.Draw(b.Shown, Matrix4x4.TRS(new Vector3(b.Position.x, b.Min.Y, b.Position.z), Quaternion.identity, new Vector3(1f, k, 1f)), mat);
            }
            if (!ghosts) _built = 0;
        }

        private static int _built;

        /// <summary>Whether the line from <paramref name="a"/> to <paramref name="b"/> passes through the block's bounds.</summary>
        private static bool Between(Block k, P3 a, P3 b)
        {
            P3 d = b - a;
            float from = 0f, to = 1f;
            for (int i = 0; i < 3; i++)
            {
                float o = i == 0 ? a.X : i == 1 ? a.Y : a.Z, v = i == 0 ? d.X : i == 1 ? d.Y : d.Z;
                float lo = (i == 0 ? k.Min.X : i == 1 ? k.Min.Y : k.Min.Z) - 0.5f, hi = (i == 0 ? k.Max.X : i == 1 ? k.Max.Y : k.Max.Z) + 0.5f;
                if (MathF.Abs(v) < 1e-5f) { if (o < lo || o > hi) return false; continue; }
                float t0 = (lo - o) / v, t1 = (hi - o) / v;
                from = MathF.Max(from, MathF.Min(t0, t1));
                to = MathF.Min(to, MathF.Max(t0, t1));
                if (from > to) return false;
            }
            return true;
        }

        /// <summary>
        /// The block's faces in world size with their shading in the UVs. A collider whose mesh the game keeps to itself,
        /// or that is very detailed, becomes its box - unless that box would lie across the road.
        /// </summary>
        private static void Make(Block b)
        {
            var points = new List<P3>();
            Matrix4x4 m = Matrix4x4.TRS(b.Position, b.Rotation, b.Scale);
            bool own = b.Source != null && b.Source.isReadable && b.Source.vertexCount < MostTriangles * 3;
            if (own)
            {
                Vector3[] v = b.Source.vertices;
                int[] t = b.Source.triangles;
                own = t.Length > 0 && t.Length <= MostTriangles * 3;
                if (own)
                {
                    var world = new P3[v.Length];
                    for (int i = 0; i < v.Length; i++) world[i] = Sheet.Of(m.MultiplyPoint3x4(v[i]));
                    foreach (int i in t) points.Add(world[i]);
                }
            }
            {
                Vector3 c = b.Source != null ? b.Source.bounds.center : Vector3.zero, h = b.Source != null ? b.Source.bounds.extents : Vector3.one * 0.5f;
                var k = new P3[8];
                for (int i = 0; i < 8; i++) k[i] = Sheet.Of(m.MultiplyPoint3x4(new Vector3(c.x + ((i & 1) == 0 ? -h.x : h.x), c.y + ((i & 2) == 0 ? -h.y : h.y), c.z + ((i & 4) == 0 ? -h.z : h.z))));
                if (!own && b.Source != null) _boxed++;
                if (OverRoad(k, out bool clear) && (clear || !own && b.Source != null)) { b.Failed = true; _overRoad++; return; }
                if (!own) foreach (int i in Cube) points.Add(k[i]);
            }

            float low = float.MaxValue, high = float.MinValue;
            foreach (P3 p in points) { low = MathF.Min(low, p.Y); high = MathF.Max(high, p.Y); }
            float squash = MathF.Min(1f, Tallest / MathF.Max(0.1f, high - low)), tall = (high - low) * squash;
            P3 middle = Sheet.Of(b.Bounds.center);
            var s = new Sheet();
            b.Min = new P3(float.MaxValue, low, float.MaxValue);
            b.Max = new P3(float.MinValue, low + tall, float.MinValue);
            for (int i = 0; i + 2 < points.Count; i += 3)
            {
                P3 n = P3.Cross(points[i + 1] - points[i], points[i + 2] - points[i]);
                if (n.LengthSquared() < 1e-8f) continue;
                n = P3.Normalize(n);
                // Which way a face looks is not certain in a collision mesh: walls are taken as facing away from the middle.
                P3 face = (points[i] + points[i + 1] + points[i + 2]) / 3f - middle;
                if (P3.Dot(face, n) < 0f) n = -n;
                if (n.Y < -0.7f) continue;
                for (int k = 0; k < 3; k++)
                {
                    P3 p = points[i + k];
                    b.Min.X = MathF.Min(b.Min.X, p.X); b.Min.Z = MathF.Min(b.Min.Z, p.Z);
                    b.Max.X = MathF.Max(b.Max.X, p.X); b.Max.Z = MathF.Max(b.Max.Z, p.Z);
                    float y = (p.Y - low) * squash;
                    s.T.Add(s.V.Count);
                    s.V.Add(new P3(p.X - b.Position.x, y, p.Z - b.Position.z));
                    s.Uv.Add(VizPaint.Lit(n, y / MathF.Max(0.1f, tall)));
                }
            }
            if (s.V.Count == 0) { b.Failed = true; return; }
            b.Shown = VizPaint.From("Building", s);
        }

        /// <summary>The faces of a box whose corners count up in X, then Y, then Z.</summary>
        private static readonly int[] Cube = { 0, 1, 3, 0, 3, 2, 4, 5, 7, 4, 7, 6, 0, 2, 6, 0, 6, 4, 1, 3, 7, 1, 7, 5, 2, 3, 7, 2, 7, 6 };

        /// <summary>Whether a road runs through the footprint; <paramref name="clear"/> when it stays below the road, like a bridge's pillar, or the car drives under it.</summary>
        private static bool OverRoad(P3[] k, out bool clear)
        {
            VizRoads.Ground g = VizScene.Ground;
            bool road = false, below = true, above = true;
            float low = float.MaxValue, top = float.MinValue;
            foreach (P3 c in k) { low = MathF.Min(low, c.Y); top = MathF.Max(top, c.Y); }
            // A net of points finds a road that runs through. It fills the whole box: many meshes, the bridges too, lie on
            // their side in their own axes, so no fixed four corners are the footprint.
            for (int n = 0; n < 9 * 9 * 9; n++)
            {
                float x = n % 9 / 8f, y = n / 9 % 9 / 8f, z = n / 81 / 8f;
                P3 p = P3.Lerp(P3.Lerp(P3.Lerp(k[0], k[1], x), P3.Lerp(k[2], k[3], x), y), P3.Lerp(P3.Lerp(k[4], k[5], x), P3.Lerp(k[6], k[7], x), y), z);
                if (!g.OnRoad(p.X, p.Z)) continue;
                road = true;
                below &= g.Above(new P3(p.X, top, p.Z)) < InRoad;
                above &= g.Above(new P3(p.X, low, p.Z)) > Overhead;
            }
            clear = below || above;
            return road;
        }

        private static (int, int) CellOf(Vector3 p) => (Mathf.FloorToInt(p.x / CellSize), Mathf.FloorToInt(p.z / CellSize));
        private static Vector3 CellCentre((int, int) c, float y) => new Vector3((c.Item1 + 0.5f) * CellSize, y, (c.Item2 + 0.5f) * CellSize);
        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

        /// <summary>A new world or a torn-down visualisation: forget the cells and the blocks; their meshes went with <see cref="VizPaint"/>.</summary>
        internal static void Reset()
        {
            Cells.Clear();
            Taken.Clear();
            Unseen.Clear();
            Active.Clear();
            _shownAround = (int.MinValue, int.MinValue);
            _shownCells = -1;
            _look = 0;
            _reported = false;
            _nextSeenLog = 0f;
            _built = _boxed = _overRoad = _small = _overhead = _huge = _moving = _shape = _hidden = _colliders = _seen = _seenLogged = 0;
            _slowest = 0;
        }
    }
}
