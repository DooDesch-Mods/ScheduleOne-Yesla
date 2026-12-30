using System;
using System.Collections.Generic;
using System.Diagnostics;
using Il2CppScheduleOne.Vehicles;
using Il2CppScheduleOne.Vehicles.AI;

namespace Yesla.Driving
{
    /// <summary>
    /// The road part of a drive: the route's points turned into the way the car really takes.
    ///
    /// Every metre the room to the left and right is measured on <see cref="GroundMap"/>, up to the kerb, a post or a wall.
    /// Inside that room the way is pulled as straight as it goes, so the car swings out before a bend and cuts it no
    /// further than the kerb allows. The front corners are checked as well, since they run wider than the rear axle.
    /// Measuring takes many rays, so the way is built in pieces ahead of the car.
    /// </summary>
    internal sealed class DriveLine : Track
    {
        /// <summary>A place where the car may have to stop: a traffic light's line.</summary>
        internal sealed class StopLine
        {
            internal float S;
            internal GameObject Light;
            internal Vector3 Centre;
        }

        internal struct Walk { internal float From, To; internal Crosswalks.Walk Where; }

        private const float Step = 1f;
        /// <summary>Radius a corner of the route is rounded with before the way is pulled straight.</summary>
        private const float CornerRadius = 6f, CornerShare = 0.45f, CornerFrom = 6f;
        /// <summary>How far to each side the road is measured.</summary>
        private const float Reach = 4f;
        /// <summary>The way stays on its own side: at most this far left of the lane's middle.</summary>
        private const float LeftOfLane = 0.35f;
        private const float MaxOffset = 2f;
        private const int Piece = 40;
        /// <summary>Points at the end of a finished piece that the next piece may still move.</summary>
        private const int Overlap = 15;
        private const float TightKmh = 14f;
        private const float DipSpan = 2f, DipAccel = 1.5f, SlowestDip = 2.5f;     // m, m/s² up or down, m/s
        private const float FootBend = 0.045f, FootAccel = 0.5f, FootBefore = 2.5f;   // slope per metre from which a hollow is a ramp's foot; m/s²; m of calm before it

        private readonly CarShape _car;
        private readonly List<Vector3> _base = new List<Vector3>();
        private readonly Vector3[] _right;
        private readonly float[] _roomL, _roomR, _postL, _postR, _lo, _hi, _aim, _off, _zone;
        private readonly bool[] _tight;
        private int _measured;
        private DriveProfile _profile;
        private readonly List<(Bounds box, float kmh)> _zones = new List<(Bounds, float)>();
        private readonly bool _toKerb;
        private bool _cut;

        internal readonly List<StopLine> Lights = new List<StopLine>();
        internal readonly List<Walk> Walks = new List<Walk>();
        /// <summary>Changes when the way the car takes moved, for everything that draws it.</summary>
        internal int Revision { get; private set; }
        /// <summary>The whole way as points on the road, finished or not.</summary>
        internal readonly List<Vector3> Points = new List<Vector3>();
        internal bool Done => Count >= _base.Count;
        internal float FullLength => (_base.Count - 1) * Step;

        /// <param name="toKerb">The way ends at the kerb instead of in the middle of the lane.</param>
        internal DriveLine(List<Vector3> route, CarShape car, DriveProfile profile, bool toKerb)
        {
            _car = car;
            _profile = profile;
            _toKerb = toKerb;
            Resample(Round(route), _base);
            int n = _base.Count;
            _right = new Vector3[n];
            _roomL = new float[n]; _roomR = new float[n]; _postL = new float[n]; _postR = new float[n]; _lo = new float[n]; _hi = new float[n];
            _aim = new float[n]; _off = new float[n]; _zone = new float[n]; _tight = new bool[n];
            P = new Pose[n]; S = new float[n]; K = new float[n]; Y = new float[n]; Limit = new float[n]; V = new float[n];
            for (int i = 0; i < n; i++)
            {
                Vector3 d = _base[Math.Min(n - 1, i + 1)] - _base[Math.Max(0, i - 1)];
                d.y = 0f;
                d = d.sqrMagnitude < 1e-6f ? (i > 0 ? new Vector3(-_right[i - 1].z, 0f, _right[i - 1].x) : Vector3.forward) : d.normalized;
                _right[i] = new Vector3(d.z, 0f, -d.x);
            }
            Points.AddRange(_base);
            var zones = SpeedZone.speedZones;
            for (int i = 0; zones != null && i < zones.Count; i++)
                if (zones[i] != null && zones[i].col != null) _zones.Add((zones[i].col.bounds, zones[i].speed));
            FindLights();
            FindWalks();
            End = FullLength;
        }

        // ---- from the route to a line of points --------------------------------------------------------------------

        private static List<Vector3> Round(List<Vector3> route)
        {
            var raw = new List<Vector3>();
            foreach (Vector3 p in route) if (raw.Count == 0 || Flat(p - raw[raw.Count - 1]).magnitude >= 0.5f) raw.Add(p);
            if (raw.Count < 3) return raw;
            var line = new List<Vector3> { raw[0] };
            for (int i = 1; i < raw.Count - 1; i++)
            {
                Vector3 c = raw[i], a = Flat(c - raw[i - 1]), b = Flat(raw[i + 1] - c);
                float la = a.magnitude, lb = b.magnitude, turn = Vector3.Angle(a, b);
                if (turn < CornerFrom || turn > 170f) { line.Add(c); continue; }
                float half = Mathf.Tan(turn * 0.5f * Mathf.Deg2Rad);
                float cut = Mathf.Min(CornerRadius * half, CornerShare * la, CornerShare * lb);
                Vector3 t1 = Vector3.Lerp(c, raw[i - 1], cut / la), t2 = Vector3.Lerp(c, raw[i + 1], cut / lb);
                int n = Mathf.Max(3, Mathf.CeilToInt(cut * 2f));
                for (int k = 0; k <= n; k++)
                {
                    float t = k / (float)n, u = 1f - t;
                    line.Add(u * u * t1 + 2f * u * t * c + t * t * t2);
                }
            }
            line.Add(raw[raw.Count - 1]);
            return line;
        }

        private static void Resample(List<Vector3> line, List<Vector3> into)
        {
            into.Clear();
            if (line.Count == 0) return;
            into.Add(line[0]);
            float carry = 0f;
            for (int i = 1; i < line.Count; i++)
            {
                Vector3 a = line[i - 1], b = line[i];
                float len = Flat(b - a).magnitude;
                if (len < 1e-4f) continue;
                float at = Step - carry;
                for (; at <= len; at += Step) into.Add(Vector3.Lerp(a, b, at / len));
                carry = len - (at - Step);
            }
            if (carry > 0.3f || into.Count < 2) into.Add(line[line.Count - 1]);
        }

        // ---- lights and crossings on the way -----------------------------------------------------------------------

        private static VehicleObstacle[] _allLights;

        internal static void ResetWorld() => _allLights = null;

        private void FindLights()
        {
            if (_allLights == null)
            {
                var found = new List<VehicleObstacle>();
                foreach (VehicleObstacle o in Resources.FindObjectsOfTypeAll<VehicleObstacle>())
                    if (o != null && o.type == VehicleObstacle.EObstacleType.TrafficLight && o.gameObject.scene.IsValid()) found.Add(o);
                _allLights = found.ToArray();
                Core.Log.Msg("[DriveLine] " + _allLights.Length + " traffic light lines in the world.");
            }
            foreach (VehicleObstacle o in _allLights)
            {
                if (o == null) continue;
                // A green light switches its line off, and a switched-off collider has no bounds, so the box is worked
                // out from its own numbers.
                BoxCollider box = o.col != null ? o.col.TryCast<BoxCollider>() : null;
                Transform t = box != null ? box.transform : o.transform;
                Vector3 centre = box != null ? t.TransformPoint(box.center) : t.position;
                Vector3 half = box != null ? Vector3.Scale(box.size, t.lossyScale) * 0.5f : new Vector3(2f, 1f, 0.5f);
                half = new Vector3(Mathf.Abs(half.x), Mathf.Abs(half.y), Mathf.Abs(half.z));
                for (int i = 0; i < _base.Count; i++)
                {
                    Vector3 d = _base[i] - centre;
                    if (Mathf.Abs(d.y) > 4f || d.x * d.x + d.z * d.z > 100f) continue;
                    Vector3 local = Quaternion.Inverse(t.rotation) * d;
                    if (Mathf.Abs(local.x) > half.x + 0.5f || Mathf.Abs(local.z) > half.z + 0.5f) continue;
                    Vector3 ahead = new Vector3(-_right[i].z, 0f, _right[i].x);
                    if (!o.twoSided && Vector3.Angle(-o.transform.forward, ahead) > 90f) break;
                    Lights.Add(new StopLine { S = i * Step, Light = o.gameObject, Centre = centre });
                    break;
                }
            }
            Lights.Sort((a, b) => a.S.CompareTo(b.S));
        }

        private void FindWalks()
        {
            foreach (Crosswalks.Walk w in Crosswalks.All)
            {
                float from = -1f, to = -1f;
                for (int i = 0; i + 1 < _base.Count; i++)
                {
                    if (Flat(_base[i] - w.Centre).magnitude > w.HalfAcross + w.HalfAlong + 2f) continue;
                    if (!Crosswalks.Clip(w, _base[i], _base[i + 1], out float a, out float b)) continue;
                    if (from < 0f) from = (i + a) * Step;
                    to = (i + b) * Step;
                }
                if (from >= 0f) Walks.Add(new Walk { From = from, To = to, Where = w });
            }
            Walks.Sort((a, b) => a.From.CompareTo(b.From));
        }

        // ---- building ahead of the car -----------------------------------------------------------------------------

        /// <summary>Builds on for up to <paramref name="ms"/> milliseconds, up to <paramref name="until"/> metres. True when there.</summary>
        internal bool Build(double ms, float until)
        {
            var watch = Stopwatch.StartNew();
            int goal = Math.Min(_base.Count, (int)MathF.Ceiling(until / Step) + 1);
            while (Count < goal)
            {
                int to = Math.Min(_base.Count, Count + Piece + Overlap);
                while (_measured < to)
                {
                    Measure(_measured++);
                    if (watch.Elapsed.TotalMilliseconds > ms) return false;
                }
                int from = Math.Max(0, Count - Overlap);
                Shape(from, to);
                Count = to == _base.Count ? to : to - Overlap;
                Finish(from);
            }
            return true;
        }

        private void Measure(int i)
        {
            Vector3 p = _base[i];
            float y = i > 0 ? Mathf.Lerp(Y[i - 1], p.y, 0.5f) : p.y;
            GroundMap.Spot g = GroundMap.At(p.x, p.z, y);
            if (g.Hole || Mathf.Abs(g.Height - y) > 1.5f) g = GroundMap.At(p.x, p.z, p.y);
            Y[i] = g.Hole ? p.y : g.Height;
            _roomR[i] = Room(p, _right[i], Y[i], out _postR[i]);
            _roomL[i] = Room(p, -_right[i], Y[i], out _postL[i]);
            _zone[i] = VehicleAgent.UnmarkedSpeed;
            foreach (var (box, kmh) in _zones) if (box.Contains(p + Vector3.up * 0.3f)) { _zone[i] = kmh; break; }
            Bound(i);
        }

        /// <summary>
        /// Metres of road to one side, up to the kerb or something solid. <paramref name="post"/> is how far the next solid
        /// thing is, on the pavement too: the car's nose may hang over a kerb, not into a lamp post.
        /// </summary>
        private static float Room(Vector3 p, Vector3 dir, float y, out float post)
        {
            float was = y, room = Reach;
            post = Reach;
            // A dropped kerb has no step; there the pavement itself is the edge. A way that runs on pavement keeps its room.
            bool walk = GroundMap.At(p.x, p.z, y).Walk;
            for (float r = GroundMap.Cell; r <= Reach; r += GroundMap.Cell)
            {
                GroundMap.Spot c = GroundMap.At(p.x + dir.x * r, p.z + dir.z * r, was);
                bool solid = c.Solid;
                // A lamp post or a bollard fits between two measured metres.
                for (float along = -Step * 0.5f; along <= Step * 0.5f && !solid; along += GroundMap.Cell)
                    solid = GroundMap.At(p.x + dir.x * r + dir.z * along, p.z + dir.z * r - dir.x * along, was).Solid;
                if (room == Reach && (solid || c.Hole || (c.Walk && !walk) || MathF.Abs(c.Height - was) > GroundMap.KerbStep)) room = r - GroundMap.Cell * 0.5f;
                if (solid) { post = r - GroundMap.Cell; return MathF.Min(room, post); }
                if (c.Hole) return room;
                was = c.Height;
            }
            return room;
        }

        private void Bound(int i)
        {
            float need = _car.HalfWidth + _profile.KerbGap;
            float hi = _roomR[i] - need, lo = -(_roomL[i] - need);
            _tight[i] = hi - lo < 0.3f;
            if (hi < lo) hi = lo = (hi + lo) * 0.5f;
            else lo = Mathf.Max(lo, Mathf.Min(-LeftOfLane, hi));
            _hi[i] = Mathf.Clamp(hi, -MaxOffset, MaxOffset);
            _lo[i] = Mathf.Clamp(lo, -MaxOffset, MaxOffset);
            _aim[i] = 0f;
            float left = (_base.Count - 1 - i) * Step;
            if (_toKerb && left < 16f) _aim[i] = _hi[i] * Mathf.Clamp01((16f - left) / 8f);
        }

        private float X(int i) => _base[i].x + _right[i].x * _off[i];
        private float Z(int i) => _base[i].z + _right[i].z * _off[i];

        private void Shape(int from, int to)
        {
            for (int round = 0; round < 3; round++)
            {
                Straighten(from, to);
                if (!Corners(from, to)) break;
            }
        }

        /// <summary>
        /// Moves the points sideways within their room until the way bends as little as possible. Coarse steps first carry
        /// a change over many metres, fine ones round it.
        /// </summary>
        private void Straighten(int from, int to)
        {
            int n = _base.Count;
            for (int step = 8; step >= 1; step /= 2)
            {
                float hold = MathF.Pow(step / 7f, 4f);
                int first = from == 0 ? 0 : from + step;
                for (int round = 0; round < 40; round++)
                {
                    for (int i = first; i < to; i += step)
                    {
                        float g = 0f, h = hold;
                        for (int c = -1; c <= 1; c++)
                        {
                            int m = i + c * step;
                            if (m - step < 0 || m + step >= n) continue;
                            float w = c == 0 ? -2f : 1f;
                            float dx = X(m - step) - 2f * X(m) + X(m + step), dz = Z(m - step) - 2f * Z(m) + Z(m + step);
                            g += w * (dx * _right[i].x + dz * _right[i].z);
                            h += w * w;
                        }
                        _off[i] = Math.Clamp(_off[i] - (g + hold * (_off[i] - _aim[i])) / h, _lo[i], _hi[i]);
                    }
                }
                if (step == 1) break;
                for (int i = Math.Max(0, first - step); i < to; i += step)
                {
                    int b = Math.Min(to - 1, i + step);
                    for (int m = i + 1; m < b; m++)
                    {
                        if (m < from) continue;
                        _off[m] = Math.Clamp(_off[i] + (_off[b] - _off[i]) * (m - i) / (b - i), _lo[m], _hi[m]);
                    }
                }
            }
        }

        /// <summary>
        /// The outer front wheel runs wider than the rear axle in a bend, and the corner of the nose wider still. Where the
        /// wheel would leave the road or the nose would touch something, the rear axle's room shrinks by as much. True when
        /// anything had to shrink.
        /// </summary>
        private bool Corners(int from, int to)
        {
            Poses(from, to);
            bool changed = false;
            int ahead = Mathf.RoundToInt(_car.Wheelbase / Step), nose = Mathf.RoundToInt(_car.Front / Step);
            for (int i = from; i < to; i++)
            {
                if (MathF.Abs(K[i]) < 0.005f) continue;
                int side = K[i] > 0f ? -1 : 1, j = Math.Min(_measured - 1, i + ahead);
                float over = Across(P[i], _car.Wheelbase, side, j) - ((side > 0 ? _roomR[j] : _roomL[j]) - 0.1f);
                j = Math.Min(_measured - 1, i + nose);
                over = MathF.Max(over, Across(P[i], _car.Front, side, j) - ((side > 0 ? _postR[j] : _postL[j]) - _profile.KerbGap));
                if (over < 0.05f) continue;
                changed = true;
                for (int m = Math.Max(from, i - 1); m <= Math.Min(to - 1, i + 1); m++)
                {
                    if (side > 0) _hi[m] = MathF.Max(_lo[m], MathF.Min(_hi[m], _off[m] - over));
                    else _lo[m] = MathF.Min(_hi[m], MathF.Max(_lo[m], _off[m] + over));
                }
            }
            return changed;
        }

        /// <summary>How far out to that side of the route's point <paramref name="j"/> a point on the car's flank is.</summary>
        private float Across(Pose car, float forward, int side, int j)
        {
            Vector3 at = car.Point(forward, side * _car.HalfWidth, 0f);
            return ((at.x - _base[j].x) * _right[j].x + (at.z - _base[j].z) * _right[j].z) * side;
        }

        private void Poses(int from, int to)
        {
            int n = _base.Count, last = Math.Min(n, to);
            for (int i = from; i < last; i++)
            {
                int a = Math.Max(0, i - 1), b = Math.Min(last - 1, i + 1);
                if (a == b) continue;
                P[i] = new Pose(X(i), Z(i), MathF.Atan2(X(b) - X(a), Z(b) - Z(a)));
            }
            for (int i = from; i < last; i++)
            {
                int a = Math.Max(from, i - 1), b = Math.Min(last - 1, i + 1);
                if (a == b) continue;
                float ds = 0f;
                for (int m = a; m < b; m++) ds += P[m].DistanceTo(P[m + 1]);
                K[i] = Pose.Wrap(P[b].H - P[a].H) / MathF.Max(0.1f, ds);
            }
        }

        private void Finish(int from)
        {
            Poses(from, Math.Min(_base.Count, Count + 2 <= _measured ? Count + 2 : Count));
            for (int i = from; i < Count; i++)
            {
                S[i] = i == 0 ? 0f : S[i - 1] + P[i].DistanceTo(P[i - 1]);
                Points[i] = new Vector3(P[i].X, Y[i], P[i].Z);
            }
            // The route's own metres and the driven ones differ by the bends that were cut; the end follows.
            if (Done && !_cut) End = Length;
            Limits();
            Revision++;
        }

        /// <summary>The speed for every finished point: the zone, the bend, and the room beside the car.</summary>
        private void Limits()
        {
            for (int i = 0; i < Count; i++)
            {
                float v = _profile.NoLimit ? _profile.MaxKmh / 3.6f : MathF.Min(_zone[i] * _profile.LimitFactor, _profile.MaxKmh) / 3.6f;
                float k = 0f;
                for (int m = Math.Max(0, i - 1); m <= Math.Min(Count - 1, i + 1); m++) k = MathF.Max(k, MathF.Abs(K[m]));
                if (k > 1e-3f) v = MathF.Min(v, MathF.Sqrt(_profile.LateralAccel / k));
                float dip = Dip(i);
                if (dip > 0.02f) v = MathF.Min(v, MathF.Max(SlowestDip, MathF.Sqrt(DipAccel / dip)));
                if (_tight[i]) v = MathF.Min(v, TightKmh / 3.6f);
                Limit[i] = v;
            }
            // The foot of a ramp: a car that still brakes there presses its nose down and scrapes, so it is slow before the
            // front gets there and until the rear wheels are through.
            for (int i = 0; i < Count; i++)
            {
                float bend = Hollow(i);
                if (bend < FootBend) continue;
                float slow = MathF.Max(SlowestDip, MathF.Sqrt(FootAccel / bend));
                int from = Math.Max(0, i - (int)((_car.Front + FootBefore) / Step)), to = Math.Min(Count - 1, i + (int)(1f / Step));
                for (int m = from; m <= to; m++) Limit[m] = MathF.Min(Limit[m], slow);
            }
            Replan();
        }

        /// <summary>
        /// How sharply the road bends upwards or downwards around a point, in slope per metre. At the foot of a steep
        /// ramp a fast car dips and its nose meets the ground.
        /// </summary>
        private float Dip(int i) => MathF.Abs(Hollow(i));

        /// <summary>The same with a sign: positive where a downhill way levels out or a level one begins to climb.</summary>
        private float Hollow(int i)
        {
            int span = Math.Max(1, (int)MathF.Round(DipSpan / Step)), a = i - span, b = i + span;
            if (a < 0 || b >= Count) return 0f;
            float before = (Y[i] - Y[a]) / MathF.Max(0.1f, S[i] - S[a]), after = (Y[b] - Y[i]) / MathF.Max(0.1f, S[b] - S[i]);
            return (after - before) / DipSpan;
        }

        internal void Replan() => Plan(_profile.BrakeDecel * 0.8f);

        internal void ChangeProfile(DriveProfile p) { _profile = p; Limits(); }

        /// <summary>A place given in metres of the route, in metres of the way really driven.</summary>
        internal float Driven(float routeMetres)
        {
            int i = Math.Clamp((int)(routeMetres / Step), 0, _base.Count - 1);
            if (i >= Count) return Length + (routeMetres - Count * Step);
            return S[i] + (routeMetres - i * Step);
        }

        // ---- moving aside ------------------------------------------------------------------------------------------

        /// <summary>
        /// Moves the way sideways by <paramref name="offset"/> metres (right positive) between two places, both in driven
        /// metres, with <paramref name="blend"/> metres to get there and back. False, and nothing changes, when the road is
        /// not wide enough or that stretch is not built yet.
        /// </summary>
        internal bool Shift(float from, float to, float offset, float blend, float carAt, out string why)
        {
            int a = Index(from, out _), b = Math.Min(Count - 1, Index(to, out _) + 1);
            int start = Math.Max(Index(carAt, out _) + 1, a - (int)(blend / Step)), stop = b + (int)(blend / Step) + 1;
            if (stop >= Count) { why = "the way past is not known that far"; return false; }
            float need = _car.HalfWidth + 0.15f;
            for (int i = a; i <= b; i++)
                if ((offset < 0f ? _roomL[i] : _roomR[i]) < MathF.Abs(offset) + need) { why = "the road is too narrow"; return false; }
            for (int i = start; i < stop; i++)
            {
                bool beside = i >= a && i <= b;
                if (offset < 0f) _lo[i] = MathF.Min(_lo[i], MathF.Max(offset, need - _roomL[i]));
                else _hi[i] = MathF.Max(_hi[i], MathF.Min(offset, _roomR[i] - need));
                if (!beside) continue;
                if (offset < 0f) _hi[i] = MathF.Max(_lo[i], offset); else _lo[i] = MathF.Min(_hi[i], offset);
                _off[i] = offset;
            }
            for (int i = start; i < a; i++) _off[i] = Mathf.SmoothStep(_off[Math.Max(0, start - 1)], offset, (i - start + 1f) / (a - start + 1f));
            for (int i = b + 1; i < stop; i++) _off[i] = Mathf.SmoothStep(offset, _off[stop], (i - b) / (float)(stop - b));
            Straighten(start, stop);
            Finish(Math.Max(1, start - 2));
            why = string.Empty;
            return true;
        }

        /// <summary>Lets the way end at the kerb <paramref name="at"/> driven metres on. False when the road there is not built yet.</summary>
        internal bool EndAtKerb(float carAt, float at)
        {
            int start = Index(carAt, out _) + 2, end = Index(at, out _);
            if (end >= Count - 1 && !Done) return false;
            for (int i = start; i <= end; i++) _aim[i] = _hi[i] * Mathf.Clamp01((i - start) / Mathf.Max(1f, (end - start) * 0.5f));
            for (int i = end + 1; i < Math.Min(Count, end + 8); i++) _aim[i] = _hi[i];
            if (end - start > 3) { Straighten(start, Math.Min(Count, end + 8)); Finish(Math.Max(1, start - 2)); }
            Cut(at, 0f);
            return true;
        }

        /// <summary>Ends the way at <paramref name="at"/> driven metres, passing that point at <paramref name="speed"/> m/s.</summary>
        internal void Cut(float at, float speed)
        {
            _cut = true;
            End = at;
            EndSpeed = speed;
            Replan();
        }

        /// <summary>Room between the lane's middle and the road's edge at a driven distance, left and right.</summary>
        internal void RoomAt(float s, out float left, out float right)
        {
            int i = Index(s, out _);
            left = _roomL[i] + _off[i];
            right = _roomR[i] - _off[i];
        }

        /// <summary>How far a point is to the right of the lane's middle at the given station.</summary>
        internal float Across(Vector3 p, float s)
        {
            int i = Index(s, out _);
            return (p.x - _base[i].x) * _right[i].x + (p.z - _base[i].z) * _right[i].z;
        }

        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }
    }
}
