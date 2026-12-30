using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Il2CppPathfinding;
using P2 = System.Numerics.Vector2;
using P3 = System.Numerics.Vector3;

namespace Yesla.Visual
{
    /// <summary>
    /// A flat piece of the picture while it is put together: plain numbers, so it can be filled on any thread. Only
    /// <see cref="To"/> touches the game.
    /// </summary>
    internal sealed class Sheet
    {
        internal readonly List<P3> V = new List<P3>();
        internal readonly List<P2> Uv = new List<P2>();
        internal readonly List<int> T = new List<int>();

        /// <summary>A flat strip from <paramref name="a"/> to <paramref name="b"/>, its centre shifted sideways by <paramref name="offset"/>.</summary>
        internal void Quad(P3 a, P3 b, P3 right, float offset, float width)
        {
            P3 c = right * offset, h = right * (width * 0.5f);
            Four(a + c - h, a + c + h, b + c - h, b + c + h);
        }

        internal void Four(P3 a, P3 b, P3 c, P3 d)
        {
            int i = V.Count;
            V.Add(a); V.Add(b); V.Add(c); V.Add(d);
            T.Add(i); T.Add(i + 2); T.Add(i + 1);
            T.Add(i + 1); T.Add(i + 2); T.Add(i + 3);
        }

        internal void To(Mesh m)
        {
            m.Clear();
            if (V.Count > 65000) m.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            var v = new Vector3[V.Count];
            for (int i = 0; i < v.Length; i++) { v[i].x = V[i].X; v[i].y = V[i].Y; v[i].z = V[i].Z; }
            m.vertices = v;
            if (Uv.Count == V.Count)
            {
                var uv = new Vector2[v.Length];
                for (int i = 0; i < uv.Length; i++) { uv[i].x = Uv[i].X; uv[i].y = Uv[i].Y; }
                m.uv = uv;
            }
            m.triangles = T.ToArray();
            m.RecalculateBounds();
        }

        internal static P3 Of(Vector3 v) => new P3(v.x, v.y, v.z);
    }

    /// <summary>
    /// The ground around the car for the visualisation: asphalt, pavement, kerbs and paint, from the game's road links.
    /// Every link is one lane in one direction, 3 m apart on a two-lane road.
    ///
    /// The outline of the asphalt comes from a height field: for every point of a 1 m grid the distance to the nearest
    /// lane. All lanes together are widened by <see cref="Corner"/> and shrunk again by the same amount. That closes the
    /// gaps between the turns of a junction and gives every inner corner a round kerb, as a real street has. Kerb and
    /// pavement are the same field cut at two other distances.
    ///
    /// The lanes are read on the main thread; the rest runs in the background, since a street of 200 m takes several
    /// milliseconds.
    /// </summary>
    internal static class VizRoads
    {
        private const float LaneWidth = 3.4f;
        private const float Corner = 3f;           // radius of the kerb in a junction's corner
        private const float WalkWidth = 2.6f;
        private const float KerbWidth = 0.13f;
        private const float LineWidth = 0.14f;
        private const float CentreWidth = 0.09f, CentreGap = 0.11f;   // two thin lines, this far from the middle
        private const float OppositeMin = 1.5f, OppositeMax = 5f;     // sideways gap to a lane running the other way
        private const float MinLinedLength = 8f;   // short links are the turns inside junctions, drawn without lines
        private const float Dash = 3f, Gap = 6f;
        private const float JunctionLink = 3.5f;   // junction points closer than this belong to one junction
        private const float JunctionSpan = 16f;    // a link shorter than this between two junction points lies inside one
        private const float JunctionPad = 2f;      // the patch reaches this far past its outermost points
        private const float StopWidth = 0.4f;
        private const float StopBack = 0.8f;       // the stop line sits this far before the lane's end
        private const int PadSides = 8;
        private const float Cell = 1f;
        private const float Far = 9f;              // distances beyond this are not told apart
        private const float ZebraBar = 0.45f, ZebraGap = 0.41f;

        private struct Lane { internal P3 A, B, Dir; internal float Length; }
        private struct Zebra { internal P3 Centre, Along, Across; internal float HalfAlong, HalfAcross; }

        /// <summary>One finished stretch of ground.</summary>
        internal sealed class Ground
        {
            internal readonly Sheet Road = new Sheet(), Walk = new Sheet(), Kerb = new Sheet(), Lines = new Sheet(), Centre = new Sheet(), Bars = new Sheet();
            internal int Lanes, TwoWay, Junctions, Crossings;
            internal double Ms;
            internal float X0, Z0;
            internal int N;
            internal float[] Field, Height;

            /// <summary>Whether the asphalt covers this point; false outside the stretch.</summary>
            internal bool OnRoad(float x, float z)
            {
                int i = (int)((x - X0) / Cell), j = (int)((z - Z0) / Cell);
                return i >= 0 && j >= 0 && i < N && j < N && Field[j * N + i] < -0.5f;
            }

            internal bool Covers(P3 min, P3 max) => min.X >= X0 && min.Z >= Z0 && max.X < X0 + (N - 1) * Cell && max.Z < Z0 + (N - 1) * Cell;

            /// <summary>How far this point is above the asphalt; only where <see cref="OnRoad"/>.</summary>
            internal float Above(P3 p) => p.Y - Height[(int)((p.Z - Z0) / Cell) * N + (int)((p.X - X0) / Cell)];
        }

        /// <summary>Reads the lanes and crossings around <paramref name="centre"/> and starts working out the ground. Null when the game has no roads yet.</summary>
        internal static Task<Ground> Start(Vector3 centre, float radius)
        {
            var links = NodeLink.validNodeLinks;
            if (links == null) { Core.Log.Warning("[Viz] the game has no road links yet - the road stays empty."); return null; }
            P3 c = Sheet.Of(centre);
            var near = new List<Lane>();
            for (int i = 0; i < links.Count; i++)
            {
                NodeLink link = links[i];
                if (link == null || link.Start == null || link.End == null) continue;
                P3 a = Sheet.Of(link.Start.position), b = Sheet.Of(link.End.position);
                if (DistSqToSegment(c, a, b) > radius * radius) continue;
                P3 d = b - a; d.Y = 0f;
                float len = d.Length();
                if (len < 0.1f) continue;
                near.Add(new Lane { A = a, B = b, Dir = d / len, Length = len });
            }
            var zebras = new List<Zebra>();
            foreach (Driving.Crosswalks.Walk w in Driving.Crosswalks.All)
            {
                P3 d = Sheet.Of(w.Centre) - c; d.Y = 0f;
                if (d.Length() > radius + w.HalfAcross) continue;
                zebras.Add(new Zebra { Centre = Sheet.Of(w.Centre), Along = Sheet.Of(w.Along), Across = Sheet.Of(w.Across), HalfAlong = w.HalfAlong, HalfAcross = w.HalfAcross });
            }
            return Task.Run(() => new Builder(c, radius, near, zebras).Build());
        }

        private static float DistSqToSegment(P3 p, P3 a, P3 b)
        {
            float bx = b.X - a.X, bz = b.Z - a.Z, l = bx * bx + bz * bz;
            float k = l < 0.0001f ? 0f : Math.Clamp(((p.X - a.X) * bx + (p.Z - a.Z) * bz) / l, 0f, 1f);
            float dx = a.X + bx * k - p.X, dz = a.Z + bz * k - p.Z;
            return dx * dx + dz * dz;
        }

        /// <summary>The background half: only numbers, no call into the game.</summary>
        private sealed class Builder
        {
            private readonly P3 _centre;
            private readonly float _radius;
            private readonly List<Lane> _near;
            private readonly List<Zebra> _zebras;
            private readonly Ground _g = new Ground();
            private readonly Dictionary<long, int> _degree = new Dictionary<long, int>();
            private readonly List<P3> _points = new List<P3>();
            private readonly HashSet<long> _pointKeys = new HashSet<long>();
            private readonly HashSet<long> _stops = new HashSet<long>();
            private readonly List<(List<P2> hull, float y)> _patches = new List<(List<P2>, float)>();
            private readonly List<P2> _cuts = new List<P2>();
            private float[] _d, _y;
            private int _n;
            private float _x0, _z0;

            internal Builder(P3 centre, float radius, List<Lane> near, List<Zebra> zebras) { _centre = centre; _radius = radius; _near = near; _zebras = zebras; }

            internal Ground Build()
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                FindJunctions();
                PatchJunctions();
                Field();
                Paint();
                _g.Lanes = _near.Count;
                _g.Junctions = _patches.Count;
                _g.Crossings = _zebras.Count;
                _g.Ms = sw.Elapsed.TotalMilliseconds;
                return _g;
            }

            // ---- surfaces ------------------------------------------------------------------------------------------

            private void Field()
            {
                _n = (int)(_radius * 2f / Cell) + 1;
                _x0 = _centre.X - _radius; _z0 = _centre.Z - _radius;
                _d = new float[_n * _n];
                _y = new float[_n * _n];
                Array.Fill(_d, Far);
                Array.Fill(_y, _centre.Y);
                foreach (Lane l in _near) Stamp(l.A, l.B, _d, _y, LaneWidth * 0.5f);
                foreach (var (hull, y) in _patches) StampPatch(hull, y);

                // The outline of everything widened by Corner; the distance back from it is the closed shape.
                var edge = new List<(P3, P3)>();
                Contour(_d, Corner, (a, b) => edge.Add((a, b)));
                var back = new float[_n * _n];
                Array.Fill(back, Far);
                foreach (var (a, b) in edge) Stamp(a, b, back, null, 0f);
                for (int i = 0; i < _d.Length; i++) back[i] = _d[i] < Corner ? Corner - back[i] : Corner + back[i];

                Fill(back, WalkWidth, _g.Walk);
                Fill(back, 0f, _g.Road);
                Contour(back, 0f, (a, b) =>
                {
                    P3 d = b - a; d.Y = 0f;
                    float len = d.Length();
                    if (len < 0.001f) return;
                    d /= len;
                    // A touch longer than the piece, so the joints of a bend show no gaps.
                    _g.Kerb.Quad(a - d * 0.03f, b + d * 0.03f, new P3(d.Z, 0f, -d.X), 0f, KerbWidth);
                });
                _g.Field = back; _g.Height = _y; _g.N = _n; _g.X0 = _x0; _g.Z0 = _z0;
            }

            /// <summary>Lowers the field to the distance from a segment, less <paramref name="half"/>, and notes the height there.</summary>
            private void Stamp(P3 a, P3 b, float[] field, float[] height, float half)
            {
                const float reach = Far;
                int i0 = Math.Max(0, (int)((Math.Min(a.X, b.X) - reach - _x0) / Cell)), i1 = Math.Min(_n - 1, (int)((Math.Max(a.X, b.X) + reach - _x0) / Cell) + 1);
                int j0 = Math.Max(0, (int)((Math.Min(a.Z, b.Z) - reach - _z0) / Cell)), j1 = Math.Min(_n - 1, (int)((Math.Max(a.Z, b.Z) + reach - _z0) / Cell) + 1);
                float bx = b.X - a.X, bz = b.Z - a.Z, l = bx * bx + bz * bz;
                for (int j = j0; j <= j1; j++)
                {
                    float pz = _z0 + j * Cell - a.Z;
                    for (int i = i0; i <= i1; i++)
                    {
                        float px = _x0 + i * Cell - a.X;
                        float k = l < 1e-6f ? 0f : Math.Clamp((px * bx + pz * bz) / l, 0f, 1f);
                        float dx = px - bx * k, dz = pz - bz * k;
                        float d = MathF.Sqrt(dx * dx + dz * dz) - half;
                        int at = j * _n + i;
                        if (d >= field[at]) continue;
                        field[at] = d;
                        if (height != null) height[at] = a.Y + (b.Y - a.Y) * k;
                    }
                }
            }

            private void StampPatch(List<P2> hull, float y)
            {
                float x0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, z1 = float.MinValue;
                foreach (P2 h in hull) { x0 = Math.Min(x0, h.X); x1 = Math.Max(x1, h.X); z0 = Math.Min(z0, h.Y); z1 = Math.Max(z1, h.Y); }
                int i0 = Math.Max(0, (int)((x0 - _x0) / Cell)), i1 = Math.Min(_n - 1, (int)((x1 - _x0) / Cell) + 1);
                int j0 = Math.Max(0, (int)((z0 - _z0) / Cell)), j1 = Math.Min(_n - 1, (int)((z1 - _z0) / Cell) + 1);
                for (int j = j0; j <= j1; j++)
                    for (int i = i0; i <= i1; i++)
                    {
                        var p = new P2(_x0 + i * Cell, _z0 + j * Cell);
                        float inside = float.MaxValue;
                        for (int k = 0; k < hull.Count; k++)
                        {
                            P2 a = hull[k], b = hull[(k + 1) % hull.Count];
                            float len = (b - a).Length();
                            if (len > 0.001f) inside = Math.Min(inside, Cross(a, b, p) / len);
                        }
                        int at = j * _n + i;
                        if (inside <= 0f || -inside >= _d[at]) continue;
                        if (_d[at] > 0f) _y[at] = y;
                        _d[at] = -inside;
                    }
            }

            private P3 Corner3(int i, int j) => new P3(_x0 + i * Cell, _y[j * _n + i], _z0 + j * Cell);

            /// <summary>Hands over the line where the field crosses <paramref name="level"/>, piece by piece.</summary>
            private void Contour(float[] f, float level, Action<P3, P3> piece)
            {
                var hit = new P3[4];
                for (int j = 0; j + 1 < _n; j++)
                    for (int i = 0; i + 1 < _n; i++)
                    {
                        int at = j * _n + i;
                        float a = f[at] - level, b = f[at + 1] - level, c = f[at + _n + 1] - level, d = f[at + _n] - level;
                        bool ia = a <= 0f, ib = b <= 0f, ic = c <= 0f, id = d <= 0f;
                        if (ia == ib && ib == ic && ic == id) continue;
                        P3 pa = Corner3(i, j), pb = Corner3(i + 1, j), pc = Corner3(i + 1, j + 1), pd = Corner3(i, j + 1);
                        int n = 0;
                        if (ia != ib) hit[n++] = P3.Lerp(pa, pb, a / (a - b));
                        if (ib != ic) hit[n++] = P3.Lerp(pb, pc, b / (b - c));
                        if (ic != id) hit[n++] = P3.Lerp(pc, pd, c / (c - d));
                        if (id != ia) hit[n++] = P3.Lerp(pd, pa, d / (d - a));
                        piece(hit[0], hit[1]);
                        if (n == 4) piece(hit[2], hit[3]);
                    }
            }

            /// <summary>The surface where the field is at most <paramref name="level"/>.</summary>
            private void Fill(float[] f, float level, Sheet into)
            {
                var poly = new List<P3>(8);
                for (int j = 0; j + 1 < _n; j++)
                {
                    int run = -1;
                    for (int i = 0; i + 1 < _n; i++)
                    {
                        int at = j * _n + i;
                        float a = f[at] - level, b = f[at + 1] - level, c = f[at + _n + 1] - level, d = f[at + _n] - level;
                        bool full = a <= 0f && b <= 0f && c <= 0f && d <= 0f;
                        // Full cells beside each other become one quad, up to 8 m long so it follows a slope.
                        if (full && run < 0) run = i;
                        if (run >= 0 && (!full || i - run >= 8 || i + 2 == _n))
                        {
                            int end = full && i + 2 == _n ? i + 1 : i;
                            into.Four(Corner3(run, j), Corner3(end, j), Corner3(run, j + 1), Corner3(end, j + 1));
                            run = full && end == i ? i : -1;
                        }
                        if (full || (a > 0f && b > 0f && c > 0f && d > 0f)) continue;
                        poly.Clear();
                        P3 pa = Corner3(i, j), pb = Corner3(i + 1, j), pc = Corner3(i + 1, j + 1), pd = Corner3(i, j + 1);
                        Edge(poly, pa, a, pb, b); Edge(poly, pb, b, pc, c); Edge(poly, pc, c, pd, d); Edge(poly, pd, d, pa, a);
                        int s = into.V.Count;
                        into.V.AddRange(poly);
                        for (int k = 2; k < poly.Count; k++) { into.T.Add(s); into.T.Add(s + k); into.T.Add(s + k - 1); }
                    }
                }
            }

            private static void Edge(List<P3> poly, P3 p, float fp, P3 q, float fq)
            {
                if (fp <= 0f) poly.Add(p);
                if ((fp <= 0f) != (fq <= 0f)) poly.Add(P3.Lerp(p, q, fp / (fp - fq)));
            }

            // ---- paint ---------------------------------------------------------------------------------------------

            private void Paint()
            {
                for (int i = 0; i < _near.Count; i++)
                {
                    Lane l = _near[i];
                    if (l.Length < MinLinedLength) continue;
                    P3 a = l.A, b = l.B, d = l.Dir, right = new P3(d.Z, 0f, -d.X);
                    if (_stops.Contains(Key(b)))
                        _g.Lines.Quad(b - d * (StopBack + StopWidth * 0.5f), b - d * (StopBack - StopWidth * 0.5f), right, 0f, LaneWidth * 0.86f);
                    if (HasOpposite(i, out float side))
                    {
                        // The lane the other way draws the second of the two lines.
                        Clipped(_g.Centre, a, b, right, -(side * 0.5f - CentreGap), CentreWidth);
                        _g.TwoWay++;
                        continue;
                    }
                    if (!HasNeighbour(i)) continue;
                    for (float s = 0.5f; s < l.Length; s += Dash + Gap)
                        Clipped(_g.Lines, a + d * s, a + d * MathF.Min(s + Dash, l.Length), right, -LaneWidth * 0.44f, LineWidth);
                }
                foreach (Zebra z in _zebras)
                {
                    int bars = Math.Max(1, (int)((z.HalfAcross * 2f + ZebraGap) / (ZebraBar + ZebraGap)));
                    float first = -(bars * (ZebraBar + ZebraGap) - ZebraGap) * 0.5f + ZebraBar * 0.5f;
                    var side = new P3(z.Along.Z, 0f, -z.Along.X);
                    for (int i = 0; i < bars; i++)
                    {
                        P3 c = z.Centre + z.Across * (first + i * (ZebraBar + ZebraGap));
                        _g.Bars.Quad(c - z.Along * z.HalfAlong, c + z.Along * z.HalfAlong, side, 0f, ZebraBar);
                    }
                }
            }

            private static long Key(P3 p) => ((long)MathF.Round(p.X * 4f) << 32) ^ (uint)(int)MathF.Round(p.Z * 4f);

            /// <summary>The ends of the short turn links, and every node with three or more links.</summary>
            private void FindJunctions()
            {
                foreach (Lane l in _near)
                {
                    long ka = Key(l.A), kb = Key(l.B);
                    _degree[ka] = _degree.TryGetValue(ka, out int da) ? da + 1 : 1;
                    _degree[kb] = _degree.TryGetValue(kb, out int db) ? db + 1 : 1;
                }
                foreach (Lane l in _near)
                {
                    bool turn = l.Length < MinLinedLength;
                    if ((turn || _degree[Key(l.A)] >= 3) && _pointKeys.Add(Key(l.A))) _points.Add(l.A);
                    if ((turn || _degree[Key(l.B)] >= 3) && _pointKeys.Add(Key(l.B))) _points.Add(l.B);
                }
            }

            /// <summary>Groups the junction points and covers each group with its widened convex hull.</summary>
            private void PatchJunctions()
            {
                int n = _points.Count;
                var group = new int[n];
                for (int i = 0; i < n; i++) group[i] = i;
                for (int i = 0; i < n; i++)
                    for (int j = i + 1; j < n; j++)
                    {
                        float dx = _points[i].X - _points[j].X, dz = _points[i].Z - _points[j].Z;
                        if (dx * dx + dz * dz <= JunctionLink * JunctionLink) Join(group, i, j);
                    }
                var index = new Dictionary<long, int>();
                for (int i = 0; i < n; i++) index[Key(_points[i])] = i;
                foreach (Lane l in _near)
                    if (l.Length < JunctionSpan && index.TryGetValue(Key(l.A), out int ia) && index.TryGetValue(Key(l.B), out int ib))
                        Join(group, ia, ib);

                var members = new Dictionary<int, List<P3>>();
                for (int i = 0; i < n; i++)
                {
                    int g = Root(group, i);
                    if (!members.TryGetValue(g, out List<P3> list)) members[g] = list = new List<P3>();
                    list.Add(_points[i]);
                }
                foreach (List<P3> pts in members.Values)
                {
                    if (pts.Count < 3) continue;   // a lone bend or merge is no junction
                    var ring = new List<P2>();
                    float y = 0f;
                    foreach (P3 p in pts)
                    {
                        _stops.Add(Key(p));
                        y += p.Y;
                        for (int k = 0; k < PadSides; k++)
                        {
                            float a = k * MathF.PI * 2f / PadSides;
                            ring.Add(new P2(p.X + MathF.Cos(a) * JunctionPad, p.Z + MathF.Sin(a) * JunctionPad));
                        }
                    }
                    List<P2> hull = Hull(ring);
                    if (hull.Count >= 3) _patches.Add((hull, y / pts.Count));
                }
            }

            /// <summary>A strip without the parts that lie inside a junction patch.</summary>
            private void Clipped(Sheet into, P3 a, P3 b, P3 right, float offset, float width)
            {
                P3 shift = right * offset;
                P2 p0 = new P2(a.X + shift.X, a.Z + shift.Z), p1 = new P2(b.X + shift.X, b.Z + shift.Z);
                _cuts.Clear();
                foreach (var (hull, _) in _patches)
                    if (Inside(hull, p0, p1, out float enter, out float leave)) _cuts.Add(new P2(enter, leave));
                _cuts.Sort((x, y) => x.X.CompareTo(y.X));
                float from = 0f;
                foreach (P2 cut in _cuts)
                {
                    if (cut.X > from + 0.01f) into.Quad(P3.Lerp(a, b, from), P3.Lerp(a, b, cut.X), right, offset, width);
                    from = MathF.Max(from, cut.Y);
                }
                if (from < 0.99f) into.Quad(P3.Lerp(a, b, from), b, right, offset, width);
            }

            /// <summary>The part of the segment inside a counter-clockwise convex hull (Cyrus-Beck), as fractions of it.</summary>
            private static bool Inside(List<P2> hull, P2 p0, P2 p1, out float enter, out float leave)
            {
                enter = 0f;
                leave = 1f;
                for (int k = 0; k < hull.Count; k++)
                {
                    P2 h0 = hull[k], h1 = hull[(k + 1) % hull.Count];
                    float f0 = Cross(h0, h1, p0), df = Cross(h0, h1, p1) - f0;
                    if (MathF.Abs(df) < 1e-6f)
                    {
                        if (f0 < 0f) return false;
                        continue;
                    }
                    if (df > 0f) enter = MathF.Max(enter, -f0 / df);
                    else leave = MathF.Min(leave, -f0 / df);
                    if (enter >= leave) return false;
                }
                return true;
            }

            private static void Join(int[] group, int i, int j)
            {
                int gi = Root(group, i), gj = Root(group, j);
                if (gi != gj) group[gj] = gi;
            }

            private static int Root(int[] group, int i)
            {
                while (group[i] != i) { group[i] = group[group[i]]; i = group[i]; }
                return i;
            }

            /// <summary>Convex hull, counter-clockwise (monotone chain).</summary>
            private static List<P2> Hull(List<P2> pts)
            {
                pts.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
                var h = new List<P2>(pts.Count * 2);
                for (int pass = 0; pass < 2; pass++)
                {
                    int floor = h.Count;
                    for (int i = 0; i < pts.Count; i++)
                    {
                        P2 p = pass == 0 ? pts[i] : pts[pts.Count - 1 - i];
                        while (h.Count >= floor + 2 && Cross(h[h.Count - 2], h[h.Count - 1], p) <= 0f) h.RemoveAt(h.Count - 1);
                        h.Add(p);
                    }
                    h.RemoveAt(h.Count - 1);
                }
                return h;
            }

            private static float Cross(P2 o, P2 a, P2 b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

            /// <summary>True when a lane runs the other way beside lane <paramref name="i"/>, on its inner (left) side.</summary>
            private bool HasOpposite(int i, out float side) => Beside(i, -1f, out side);

            /// <summary>True when a lane runs the same way on the left of lane <paramref name="i"/>: a dashed line parts the two.</summary>
            private bool HasNeighbour(int i) => Beside(i, 1f, out _);

            private bool Beside(int i, float sense, out float side)
            {
                Lane l = _near[i];
                P3 mid = (l.A + l.B) * 0.5f;
                side = 0f;
                for (int j = 0; j < _near.Count; j++)
                {
                    if (j == i) continue;
                    Lane o = _near[j];
                    if ((o.Dir.X * l.Dir.X + o.Dir.Z * l.Dir.Z) * sense < 0.8f) continue;
                    float tx = (o.A.X + o.B.X) * 0.5f - mid.X, tz = (o.A.Z + o.B.Z) * 0.5f - mid.Z;
                    side = tx * -l.Dir.Z + tz * l.Dir.X;
                    if (side < OppositeMin || side > OppositeMax) continue;
                    if (MathF.Abs(tx * l.Dir.X + tz * l.Dir.Z) > (l.Length + o.Length) * 0.5f) continue;
                    return true;
                }
                return false;
            }
        }
    }
}
