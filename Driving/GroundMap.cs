using System;
using System.Collections.Generic;
using Il2CppScheduleOne.Vehicles;

namespace Yesla.Driving
{
    /// <summary>
    /// The fixed world as a grid of 25 cm cells: how high the ground is and whether something fixed stands there. A cell
    /// is measured the first time it is asked for and kept, so planning a second route through the same street costs
    /// almost nothing. Everything that can move (cars, people, loose things) is left out; <see cref="LaneWatch"/> looks
    /// at those while driving, and a plan gets them as <see cref="Blocks"/>.
    /// </summary>
    internal static class GroundMap
    {
        internal const float Cell = 0.25f;
        /// <summary>A step of more than this between two cells is a kerb.</summary>
        internal const float KerbStep = 0.07f;
        /// <summary>A step of more than this is a wall to a wheel.</summary>
        internal const float WallStep = 0.24f;
        /// <summary>Cells are measured from this far above the height they are asked at: a car's roof height.</summary>
        private const float From = 1.7f;
        private const float Depth = 5f;
        /// <summary>A surface this far above the asked height is the top of something standing there.</summary>
        private const float TopOfThing = 0.45f;
        /// <summary>The slab checked for poles, walls and hedges, above the cell's ground.</summary>
        private const float SlabFrom = 0.3f, SlabTo = 1.4f;

        internal struct Spot
        {
            internal float Height;
            /// <summary>Something fixed stands here, between bumper and roof height.</summary>
            internal bool Solid;
            /// <summary>No ground was found.</summary>
            internal bool Hole;
            /// <summary>The ground is pavement.</summary>
            internal bool Walk;
        }

        private static readonly Dictionary<long, Spot> Cells = new Dictionary<long, Spot>(1 << 16);
        private static readonly Vector3 SlabHalf = new Vector3(Cell * 0.5f, (SlabTo - SlabFrom) * 0.5f, Cell * 0.5f);

        /// <summary>Cells measured so far; what a planning step spends its time on.</summary>
        internal static int Measured { get; private set; }

        internal static Spot At(float x, float z, float y)
        {
            int cx = (int)MathF.Floor(x / Cell), cz = (int)MathF.Floor(z / Cell);
            long key = Key(x, z, y);
            if (!Cells.TryGetValue(key, out Spot spot))
            {
                spot = Measure((cx + 0.5f) * Cell, (cz + 0.5f) * Cell, y);
                Cells[key] = spot;
            }
            // Not kept with the cell: the same piece of a slope is out of reach from its foot and plain road from close by.
            if (!spot.Hole && spot.Height - y > TopOfThing) { spot.Solid = true; spot.Height = y; }   // its top is no ground to a wheel
            return spot;
        }

        private static long Key(float x, float z, float y)
        {
            int cx = (int)MathF.Floor(x / Cell), cz = (int)MathF.Floor(z / Cell), cy = (int)MathF.Floor(y + 100.5f);
            return ((long)(cx + 65536) << 28) | ((long)(cz + 65536) << 8) | (uint)(cy & 255);
        }

        private static Spot Measure(float x, float z, float y)
        {
            Measured++;
            var spot = new Spot { Height = y };
            var from = new Vector3(x, y + From, z);
            if (!Physics.Raycast(from, Vector3.down, out RaycastHit hit, Depth, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) { spot.Hole = true; return spot; }
            Collider ground = hit.collider;
            if (Fixed(ground)) spot.Height = hit.point.y;
            else
            {
                float best = float.MinValue;
                var all = Physics.RaycastAll(from, Vector3.down, Depth, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < all.Length; i++)
                    if (all[i].point.y > best && Fixed(all[i].collider)) { best = all[i].point.y; ground = all[i].collider; }
                if (best == float.MinValue) { spot.Hole = true; return spot; }
                spot.Height = best;
            }
            spot.Walk = ground.name.IndexOf("sidewalk", StringComparison.OrdinalIgnoreCase) >= 0;
            var middle = new Vector3(x, spot.Height + (SlabFrom + SlabTo) * 0.5f, z);
            var inside = Physics.OverlapBox(middle, SlabHalf, Quaternion.identity, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < inside.Length && !spot.Solid; i++) spot.Solid = Fixed(inside[i]);
            return spot;
        }

        /// <summary>Whether a collider belongs to the fixed world: no rigidbody, no person, no car.</summary>
        internal static bool Fixed(Collider c)
        {
            if (c == null || c.attachedRigidbody != null) return false;
            return c.GetComponentInParent<Player>() == null && c.GetComponentInParent<Il2CppScheduleOne.NPCs.NPC>() == null
                && c.GetComponentInParent<LandVehicle>() == null;
        }

        /// <summary>
        /// Whether the car's outline at <paramref name="p"/>, grown by <paramref name="margin"/>, stands on nothing fixed
        /// and on no <paramref name="blocks"/>. <paramref name="y"/> is the height of the ground there.
        /// </summary>
        internal static bool Clear(CarShape car, Pose p, float y, float margin, List<Block> blocks, HashSet<long> except = null)
        {
            float slope = Slope(car, p, ref y);
            float a0 = -car.Rear - margin, a1 = car.Front + margin, w = car.HalfWidth + margin;
            if (blocks != null)
                for (int i = 0; i < blocks.Count; i++)
                    if (blocks[i].Touches(p, a0, a1, w)) return false;
            int na = (int)MathF.Ceiling((a1 - a0) / (Cell * 0.9f)), nw = (int)MathF.Ceiling(2f * w / (Cell * 0.9f));
            float fx = p.Fx, fz = p.Fz;
            for (int i = 0; i <= na; i++)
            {
                float a = a0 + (a1 - a0) * i / na, ya = y + slope * a;
                // The rim touches a thing first; the inside of the box only matters for something thinner than the car,
                // which every third row still meets.
                bool rim = i == 0 || i == na || i % 3 == 0;
                for (int k = 0; k <= nw; k += rim ? 1 : nw)
                {
                    float r = -w + 2f * w * k / nw;
                    float x = p.X + fx * a + fz * r, z = p.Z + fz * a - fx * r;
                    if (At(x, z, ya).Solid && (except == null || !except.Contains(Key(x, z, 0f)))) return false;
                }
            }
            return true;
        }

        /// <summary>
        /// How steeply the car stands at <paramref name="p"/>, in metres of height per metre forward;
        /// <paramref name="y"/> becomes the height under the rear axle.
        /// </summary>
        private static float Slope(CarShape car, Pose p, ref float y)
        {
            float half = car.Wheelbase * 0.5f;
            Spot rear = At(p.X, p.Z, y), middle = At(p.X + p.Fx * half, p.Z + p.Fz * half, y);
            Spot front = At(p.X + p.Fx * car.Wheelbase, p.Z + p.Fz * car.Wheelbase, middle.Height);
            if (rear.Hole || rear.Solid || middle.Hole || front.Hole || front.Solid) return 0f;
            y = rear.Height;
            return (front.Height - rear.Height) / car.Wheelbase;
        }

        /// <summary>The solid cells under the car's outline: what it already touches where it stands.</summary>
        internal static HashSet<long> Touched(CarShape car, Pose p, float y, float margin)
        {
            var cells = new HashSet<long>();
            float w = car.HalfWidth + margin, slope = Slope(car, p, ref y);
            for (float a = -car.Rear - margin; a <= car.Front + margin; a += Cell * 0.4f)
                for (float r = -w; r <= w; r += Cell * 0.4f)
                {
                    float x = p.X + p.Fx * a + p.Fz * r, z = p.Z + p.Fz * a - p.Fx * r;
                    if (At(x, z, y + slope * a).Solid) cells.Add(Key(x, z, 0f));
                }
            return cells;
        }

#if DEBUG
        /// <summary>The map around the car as text, forward up: # solid, o solid under the car, + car, ~ pavement, ? no ground.</summary>
        internal static string Draw(CarShape car, Pose p, float y, float radius)
        {
            var sb = new System.Text.StringBuilder();
            var names = new HashSet<string>();
            float slope = Slope(car, p, ref y);
            for (float a = radius + car.Front; a >= -radius - car.Rear; a -= Cell)
            {
                sb.Append((char)10);
                for (float r = -radius - car.HalfWidth; r <= radius + car.HalfWidth; r += Cell)
                {
                    float x = p.X + p.Fx * a + p.Fz * r, z = p.Z + p.Fz * a - p.Fx * r;
                    Spot at = At(x, z, y + slope * a);
                    bool under = a <= car.Front && a >= -car.Rear && MathF.Abs(r) <= car.HalfWidth;
                    sb.Append(at.Solid ? (under ? 'o' : '#') : under ? '+' : at.Hole ? '?' : at.Walk ? '~' : '.');
                    if (!at.Solid || !under) continue;
                    foreach (Collider c in Physics.OverlapBox(new Vector3(x, y + 0.85f, z), SlabHalf, Quaternion.identity, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                        if (Fixed(c)) names.Add(c.name);
                }
            }
            return "map (forward is up), under the car: " + (names.Count == 0 ? "nothing" : string.Join(", ", names)) + sb;
        }
#endif

        /// <summary>The ground under the four wheels: the mean height, and the largest step against <paramref name="was"/>.
        /// <paramref name="walk"/> is true with a wheel on pavement.</summary>
        internal static float Wheels(CarShape car, Pose p, float y, float[] was, float[] now, out float step, out bool walk)
        {
            step = 0f;
            walk = false;
            float sum = 0f;
            for (int i = 0; i < 4; i++)
            {
                float a = i < 2 ? 0f : car.Wheelbase, r = (i & 1) == 0 ? -car.HalfTrack : car.HalfTrack;
                Spot at = At(p.X + p.Fx * a + p.Fz * r, p.Z + p.Fz * a - p.Fx * r, y);
                float h = at.Height;
                walk |= at.Walk;
                now[i] = h;
                sum += h;
                if (was != null) step = MathF.Max(step, MathF.Abs(h - was[i]));
            }
            return sum * 0.25f;
        }

        internal static void Clear()
        {
            Cells.Clear();
            Measured = 0;
        }

        /// <summary>Forgets the cells around a point, after the car got stuck on something the map does not know.</summary>
        internal static void Forget(Vector3 at, float radius)
        {
            var gone = new List<long>();
            foreach (long key in Cells.Keys)
            {
                float x = ((key >> 28) - 65536 + 0.5f) * Cell, z = (((key >> 8) & 0xFFFFF) - 65536 + 0.5f) * Cell;
                if (MathF.Abs(x - at.x) < radius && MathF.Abs(z - at.z) < radius) gone.Add(key);
            }
            foreach (long key in gone) Cells.Remove(key);
        }
    }

    /// <summary>Something that can move, as a box on the ground plane, for a plan made around it.</summary>
    internal readonly struct Block
    {
        private readonly float _x, _z, _fx, _fz, _halfLong, _halfWide;

        internal Block(Vector3 centre, Vector3 forward, float halfLong, float halfWide)
        {
            forward.y = 0f;
            forward = forward.sqrMagnitude < 1e-4f ? Vector3.forward : forward.normalized;
            _x = centre.x; _z = centre.z; _fx = forward.x; _fz = forward.z;
            _halfLong = halfLong; _halfWide = halfWide;
        }

        /// <summary>Whether this box meets the car's rectangle (separating axes, two boxes on a plane).</summary>
        internal bool Touches(Pose p, float a0, float a1, float w)
        {
            float half = (a1 - a0) * 0.5f, mid = (a0 + a1) * 0.5f;
            float px = p.Fx, pz = p.Fz;
            float dx = _x - (p.X + px * mid), dz = _z - (p.Z + pz * mid);
            float cos = MathF.Abs(px * _fx + pz * _fz), sin = MathF.Abs(px * _fz - pz * _fx);
            if (MathF.Abs(dx * px + dz * pz) > half + _halfLong * cos + _halfWide * sin) return false;
            if (MathF.Abs(dx * pz - dz * px) > w + _halfLong * sin + _halfWide * cos) return false;
            if (MathF.Abs(dx * _fx + dz * _fz) > _halfLong + half * cos + w * sin) return false;
            return MathF.Abs(dx * _fz - dz * _fx) <= _halfWide + half * sin + w * cos;
        }
    }
}
