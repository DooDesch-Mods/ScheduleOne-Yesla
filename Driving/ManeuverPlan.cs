using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Yesla.Driving
{
    /// <summary>
    /// Finds a way for the car from where it stands to one of several goal poses, forwards and backwards, without touching
    /// anything: out of a tight parking spot, round something in the lane, turned round in the street, into a bay.
    ///
    /// The search grows short arcs from the start (a hybrid A*: positions stay exact, only the comparison of two ways to
    /// the same place uses a grid) and keeps trying to finish with one smooth curve of two bends and a straight (Dubins),
    /// driven forwards or backwards. The price of a way is the time it takes, so a change of direction or a kerb has to be
    /// worth it. The work is spread over frames: <see cref="Step"/> runs for the milliseconds it is given.
    /// </summary>
    internal sealed class ManeuverPlan
    {
        internal struct Goal
        {
            internal Pose Pose;
            /// <summary>Height of the ground there; on a hill it is not the car's.</summary>
            internal float Y;
            /// <summary>Seconds this goal costs on top of the drive to it.</summary>
            internal float Extra;
            /// <summary>The last metre runs straight in this direction (+1, -1), 0 for any arrival.</summary>
            internal int StraightIn;
            internal object Tag;
        }

        internal enum State { Running, Found, Failed }

        private struct Node
        {
            internal Pose P;
            internal float Y, Cost;
            internal int Parent, Dir;
            internal float Bend;
        }

        /// <summary>One bend or straight of the finished way.</summary>
        private struct Leg { internal int Dir; internal float Bend, Length; }

        private const float Arc = 0.9f, CellSize = 0.45f;
        private const int Headings = 40;
        private const float ChangeSeconds = 2.2f, KerbSeconds = 1.6f, BendSeconds = 0.06f;
        private const float StraightInMetres = 1.2f;
        private static readonly float[] Bends = { 0f, 1f, -1f, 0.5f, -0.5f };

        private readonly CarShape _car;
        private readonly List<Goal> _goals;
        private readonly List<Block> _blocks;
        /// <summary>What a metre on pavement counts, in seconds.</summary>
        private readonly float _walkSeconds;
        private readonly float _margin, _maxBend, _forward, _backward, _maxSeconds;
        private readonly int _maxNodes;
        private readonly List<Node> _nodes = new List<Node>(4096);
        private readonly Dictionary<long, float> _seen = new Dictionary<long, float>(4096);
        private readonly PriorityQueue<int, float> _open = new PriorityQueue<int, float>();
        private readonly float[] _w0 = new float[4], _w1 = new float[4];
        private readonly bool _startBlocked;
        private readonly HashSet<long> _touched;
        private int _popped;
        private float _best = float.MaxValue;
        private int _bestNode = -1, _bestGoal;
        private List<Leg> _bestTail;
        private bool _bestTailBack;

        internal State Status { get; private set; } = State.Running;
        internal readonly List<Track> Tracks = new List<Track>();
        internal float Seconds { get; private set; }
        internal int Changes { get; private set; }
        internal Goal Reached { get; private set; }
        internal double SpentMs { get; private set; }
        internal int Nodes => _nodes.Count;

        internal ManeuverPlan(CarShape car, Pose start, float y, List<Goal> goals, List<Block> blocks, DriveProfile profile,
                              float maxSeconds = 60f, int maxNodes = 14000, float margin = 0.18f, float walkSeconds = 2f)
        {
            _car = car;
            _goals = goals;
            _blocks = blocks;
            _margin = margin;
            _walkSeconds = walkSeconds;
            _maxBend = 1f / car.MinRadius;
            _forward = profile.ManoeuvreKmh / 3.6f;
            _backward = profile.ReverseKmh / 3.6f;
            _maxSeconds = maxSeconds;
            _maxNodes = maxNodes;
            // A car parked closer to a wall than the margin has to be allowed to leave: near the start the outline counts
            // without its margin, and not at all where it already touches.
            _startBlocked = !GroundMap.Clear(car, start, y, margin, blocks);
            if (_startBlocked) _touched = GroundMap.Touched(car, start, y, margin);
            _nodes.Add(new Node { P = start, Y = y, Parent = -1 });
            _open.Enqueue(0, Guess(start));
            _start = start;
            for (int i = goals.Count - 1; i >= 0; i--)
                if (!GroundMap.Clear(car, goals[i].Pose, goals[i].Y, MathF.Min(margin, 0.08f), blocks)) goals.RemoveAt(i);
            if (goals.Count == 0) Status = State.Failed;
        }

        private readonly Pose _start;

        internal State Step(double ms)
        {
            if (Status != State.Running) return Status;
            var watch = Stopwatch.StartNew();
            while (Status == State.Running && watch.Elapsed.TotalMilliseconds < ms)
            {
                if (!_open.TryDequeue(out int at, out float f) || f >= _best || _nodes.Count > _maxNodes || f > _maxSeconds) { Finish(); break; }
                Node n = _nodes[at];
                if (n.Cost > Seen(n) + 1e-3f) continue;
                _popped++;
                float far = Nearest(n.P);
                if (_popped < 12 || _popped % (1 + (int)(far * 0.6f)) == 0) Connect(at, n);
                Expand(at, n);
            }
            SpentMs += watch.Elapsed.TotalMilliseconds;
            return Status;
        }

        private float Nearest(Pose p)
        {
            float best = float.MaxValue;
            foreach (Goal g in _goals) best = MathF.Min(best, p.DistanceTo(g.Pose));
            return best;
        }

        private float Guess(Pose p)
        {
            float best = float.MaxValue;
            foreach (Goal g in _goals)
            {
                float metres = MathF.Max(p.DistanceTo(g.Pose), MathF.Abs(Pose.Wrap(p.H - g.Pose.H)) * _car.MinRadius);
                best = MathF.Min(best, metres / _forward * 1.15f + g.Extra);
            }
            return best;
        }

        private static long Key(Pose p, int dir)
        {
            long x = (long)MathF.Floor(p.X / CellSize) + 100000, z = (long)MathF.Floor(p.Z / CellSize) + 100000;
            long h = (int)MathF.Floor((p.H + MathF.PI) / (2f * MathF.PI) * Headings) % Headings;
            return (x << 28) | (z << 8) | (h << 1) | (dir > 0 ? 1L : 0L);
        }

        private float Seen(Node n) => _seen.TryGetValue(Key(n.P, n.Dir), out float c) ? c : float.MaxValue;

        private void Expand(int at, Node n)
        {
            GroundMap.Wheels(_car, n.P, n.Y, null, _w0, out _, out _);
            for (int dir = 1; dir >= -1; dir -= 2)
                foreach (float b in Bends)
                {
                    float bend = b * _maxBend;
                    float cost = n.Cost + Arc / (dir > 0 ? _forward : _backward);
                    if (n.Dir != 0 && n.Dir != dir) cost += ChangeSeconds;
                    if (bend != n.Bend) cost += BendSeconds * MathF.Abs(bend - n.Bend) / _maxBend;
                    if (cost + Guess(n.P) - Arc / _forward * 1.2f >= _best) continue;
                    Pose p = n.P.Move(dir * Arc, bend);
                    float y = GroundMap.Wheels(_car, p, n.Y, _w0, _w1, out float step, out bool walk);
                    if (step > GroundMap.WallStep) continue;
                    if (walk) cost += _walkSeconds * Arc;
                    if (step > GroundMap.KerbStep) cost += KerbSeconds;
                    if (!Free(n.P.Move(dir * Arc * 0.5f, bend), n.Y) || !Free(p, y)) continue;
                    long key = Key(p, dir);
                    if (_seen.TryGetValue(key, out float was) && was <= cost) continue;
                    _seen[key] = cost;
                    _nodes.Add(new Node { P = p, Y = y, Cost = cost, Parent = at, Dir = dir, Bend = bend });
                    _open.Enqueue(_nodes.Count - 1, cost + Guess(p));
                }
        }

        private bool Free(Pose p, float y)
        {
            if (GroundMap.Clear(_car, p, y, _margin, _blocks)) return true;
            return _startBlocked && p.DistanceTo(_start) < 3f && GroundMap.Clear(_car, p, y, -0.08f, _blocks, _touched);
        }

        // ---- finishing with one smooth curve -----------------------------------------------------------------------

        private readonly List<Leg> _tail = new List<Leg>();

        private void Connect(int at, Node n)
        {
            for (int g = 0; g < _goals.Count; g++)
            {
                Goal goal = _goals[g];
                for (int dir = 1; dir >= -1; dir -= 2)
                {
                    if (goal.StraightIn != 0 && goal.StraightIn != dir) continue;
                    Pose end = goal.StraightIn != 0 ? goal.Pose.Move(-goal.StraightIn * StraightInMetres, 0f) : goal.Pose;
                    float speed = dir > 0 ? _forward : _backward;
                    foreach (float radius in new[] { _car.MinRadius * 1.6f, _car.MinRadius })
                    {
                        // Backwards from here to there is forwards from there to here, driven the other way round.
                        if (!Dubins(dir > 0 ? n.P : end, dir > 0 ? end : n.P, radius, _tail, out float metres)) continue;
                        float cost = n.Cost + (metres + (goal.StraightIn != 0 ? StraightInMetres : 0f)) / speed + goal.Extra
                                   + (n.Dir != 0 && n.Dir != dir ? ChangeSeconds : 0f) + BendSeconds * 2f;
                        if (cost >= _best || cost > _maxSeconds) continue;
                        if (!Drivable(n, dir, goal, ref cost) || cost >= _best) continue;
                        _best = cost;
                        _bestNode = at;
                        _bestGoal = g;
                        _bestTail = new List<Leg>(_tail);
                        _bestTailBack = dir < 0;
                        break;
                    }
                }
            }
        }

        private bool Drivable(Node n, int dir, Goal goal, ref float cost)
        {
            GroundMap.Wheels(_car, n.P, n.Y, null, _w0, out _, out _);
            Pose p = n.P;
            float y = n.Y;
            int legs = _tail.Count + (goal.StraightIn != 0 ? 1 : 0);
            for (int i = 0; i < legs; i++)
            {
                bool last = i >= _tail.Count;
                Leg leg = last ? new Leg { Length = StraightInMetres } : _tail[dir > 0 ? i : _tail.Count - 1 - i];
                int steps = Math.Max(1, (int)MathF.Ceiling(leg.Length / 0.45f));
                for (int k = 1; k <= steps; k++)
                {
                    Pose q = p.Move(dir * leg.Length * k / steps, leg.Bend);
                    y = GroundMap.Wheels(_car, q, y, _w0, _w1, out float step, out bool walk);
                    if (step > GroundMap.WallStep) return false;
                    if (walk) cost += _walkSeconds * leg.Length / steps;
                    if (step > GroundMap.KerbStep) cost += KerbSeconds;
                    Array.Copy(_w1, _w0, 4);
                    if (!Free(q, y) && !(q.DistanceTo(goal.Pose) < 2.5f && GroundMap.Clear(_car, q, y, 0.05f, _blocks))) return false;
                }
                p = p.Move(dir * leg.Length, leg.Bend);
            }
            return true;
        }

        /// <summary>
        /// The shortest forward way between two poses made of bends of one radius and a straight. Headings grow to the
        /// right, so with z as the first and x as the second axis a "left" turn of the textbook is a right turn here.
        /// </summary>
        private static bool Dubins(Pose a, Pose b, float r, List<Leg> legs, out float metres)
        {
            float dz = b.Z - a.Z, dx = b.X - a.X;
            float d = MathF.Sqrt(dx * dx + dz * dz) / r, th = MathF.Atan2(dx, dz);
            float al = Mod(a.H - th), be = Mod(b.H - th);
            float sa = MathF.Sin(al), ca = MathF.Cos(al), sb = MathF.Sin(be), cb = MathF.Cos(be), cab = MathF.Cos(al - be);
            float best = float.MaxValue, t1 = 0f, t2 = 0f, t3 = 0f;
            int word = -1;
            void Try(int w, float t, float p, float q)
            {
                float sum = t + p + q;
                if (float.IsNaN(sum) || sum >= best) return;
                best = sum; word = w; t1 = t; t2 = p; t3 = q;
            }
            float p2 = 2f + d * d - 2f * cab + 2f * d * (sa - sb);
            if (p2 >= 0f) { float m = MathF.Atan2(cb - ca, d + sa - sb); Try(0, Mod(m - al), MathF.Sqrt(p2), Mod(be - m)); }
            p2 = 2f + d * d - 2f * cab + 2f * d * (sb - sa);
            if (p2 >= 0f) { float m = MathF.Atan2(ca - cb, d - sa + sb); Try(1, Mod(al - m), MathF.Sqrt(p2), Mod(m - be)); }
            p2 = -2f + d * d + 2f * cab + 2f * d * (sa + sb);
            if (p2 >= 0f) { float p = MathF.Sqrt(p2), m = MathF.Atan2(-ca - cb, d + sa + sb) - MathF.Atan2(-2f, p); Try(2, Mod(m - al), p, Mod(m - be)); }
            p2 = -2f + d * d + 2f * cab - 2f * d * (sa + sb);
            if (p2 >= 0f) { float p = MathF.Sqrt(p2), m = MathF.Atan2(ca + cb, d - sa - sb) - MathF.Atan2(2f, p); Try(3, Mod(al - m), p, Mod(be - m)); }
            float c = (6f - d * d + 2f * cab + 2f * d * (sa - sb)) / 8f;
            if (MathF.Abs(c) <= 1f) { float p = Mod(2f * MathF.PI - MathF.Acos(c)), t = Mod(al - MathF.Atan2(ca - cb, d - sa + sb) + p * 0.5f); Try(4, t, p, Mod(al - be - t + p)); }
            c = (6f - d * d + 2f * cab + 2f * d * (sb - sa)) / 8f;
            if (MathF.Abs(c) <= 1f) { float p = Mod(2f * MathF.PI - MathF.Acos(c)), t = Mod(-al + MathF.Atan2(-ca + cb, d + sa - sb) + p * 0.5f); Try(5, t, p, Mod(be - al - t + p)); }
            metres = best * r;
            legs.Clear();
            if (word < 0) return false;
            float k = 1f / r;
            // LSL, RSR, LSR, RSL, RLR, LRL
            float k1 = word == 0 || word == 2 || word == 5 ? k : -k;
            float k2 = word < 4 ? 0f : -k1;
            float k3 = word == 0 || word == 3 || word == 5 ? k : -k;
            legs.Add(new Leg { Bend = k1, Length = t1 * r });
            legs.Add(new Leg { Bend = k2, Length = t2 * r });
            legs.Add(new Leg { Bend = k3, Length = t3 * r });
            // Rounding can leave a full circle where there should be nothing; the end pose tells.
            Pose e = a;
            foreach (Leg l in legs) e = e.Move(l.Length, l.Bend);
            return e.DistanceTo(b) < 0.05f && MathF.Abs(Pose.Wrap(e.H - b.H)) < 0.03f;
        }

        private static float Mod(float a)
        {
            const float full = 2f * MathF.PI;
            a %= full;
            if (a < 0f) a += full;
            return a > full - 1e-4f ? 0f : a;
        }

        // ---- the finished way --------------------------------------------------------------------------------------

        private void Finish()
        {
            if (_bestNode < 0) { Status = State.Failed; return; }
            Goal goal = _goals[_bestGoal];
            var legs = new List<Leg>();
            for (int i = _bestNode; _nodes[i].Parent >= 0; i = _nodes[i].Parent) legs.Add(new Leg { Dir = _nodes[i].Dir, Bend = _nodes[i].Bend, Length = Arc });
            legs.Reverse();
            int tail = _bestTailBack ? -1 : 1;
            for (int i = 0; i < _bestTail.Count; i++)
            {
                Leg l = _bestTail[_bestTailBack ? _bestTail.Count - 1 - i : i];
                if (l.Length > 0.01f) legs.Add(new Leg { Dir = tail, Bend = l.Bend, Length = l.Length });
            }
            if (goal.StraightIn != 0) legs.Add(new Leg { Dir = goal.StraightIn, Length = StraightInMetres });

            Pose p = _nodes[0].P;
            float y = _nodes[0].Y;
            var poses = new List<Pose>();
            var bends = new List<float>();
            int dir = 0;
            void Close()
            {
                if (poses.Count > 1) Tracks.Add(Track.From(poses, bends, y, dir, dir > 0 ? _forward : _backward, _car.Wheelbase));
                if (Tracks.Count > 0) y = Tracks[Tracks.Count - 1].Y[^1];
                poses.Clear(); bends.Clear();
            }
            foreach (Leg l in legs)
            {
                if (l.Dir != dir)
                {
                    Close();
                    dir = l.Dir;
                    poses.Add(p); bends.Add(l.Bend);
                }
                int steps = Math.Max(1, (int)MathF.Ceiling(l.Length / 0.3f));
                for (int k = 1; k <= steps; k++) { poses.Add(p.Move(l.Dir * l.Length * k / steps, l.Bend)); bends.Add(l.Bend); }
                p = p.Move(l.Dir * l.Length, l.Bend);
            }
            Close();
            Seconds = _best - goal.Extra;
            Changes = Math.Max(0, Tracks.Count - 1);
            Reached = goal;
            Status = Tracks.Count > 0 ? State.Found : State.Failed;
        }
    }
}
