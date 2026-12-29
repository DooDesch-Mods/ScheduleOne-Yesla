using System;
using System.Collections.Generic;
using Il2CppScheduleOne.Police;
using Il2CppScheduleOne.Vehicles;

namespace Yesla.Driving
{
    internal enum HazardKind { None, Traffic, Parked, Crossing, Person, Barrier, Thing }

    /// <summary>What the car has to slow down or stop for, and where.</summary>
    internal struct Hazard
    {
        internal HazardKind Kind;
        /// <summary>Metres the car may still drive until its bumper touches it.</summary>
        internal float Gap;
        /// <summary>Its speed along the car's way, m/s.</summary>
        internal float Speed;
        internal string What;
        internal IntPtr Id;
        /// <summary>Where on the track it begins and ends, in metres, for a way past it.</summary>
        internal float From, To;
        internal Vector3 Centre;
        internal float HalfLong, HalfWide;
        internal Vector3 Forward;
    }

    /// <summary>
    /// Looks along the way the car is going to take, not along where its nose points: every car, person, police barrier
    /// and loose object is compared with the car's outline at the points ahead. What stands beside the way does not
    /// count, however close the bumper swings by. Moving cars and people are carried forward a few seconds, so cross
    /// traffic is seen before it is in the lane.
    /// </summary>
    internal sealed class LaneWatch
    {
        private const float Range = 70f, Seconds = 4f;
        private const float CarMargin = 0.25f, PersonMargin = 0.45f;
        private const float PersonHalf = 0.3f;
        private const float ThingRange = 16f, ThingHeight = 0.35f;

        private sealed class Moving
        {
            internal Vector3 Pos, Forward, Vel;
            internal float Heading, Turn, At, Still;
        }

        private struct Seen
        {
            internal HazardKind Kind;
            internal IntPtr Id;
            internal string Name;
            internal Moving M;
            internal float HalfLong, HalfWide;
        }

        private readonly LandVehicle _car;
        private readonly CarShape _shape;
        private readonly Dictionary<IntPtr, Moving> _tracks = new Dictionary<IntPtr, Moving>();
        private readonly List<Seen> _near = new List<Seen>();
        private readonly Dictionary<IntPtr, bool> _loose = new Dictionary<IntPtr, bool>();

        internal LaneWatch(LandVehicle car, CarShape shape) { _car = car; _shape = shape; }

        /// <summary>
        /// The nearest hazard on <paramref name="track"/> from <paramref name="s"/> on, looking <paramref name="far"/>
        /// metres ahead; <paramref name="v"/> is the car's speed. On a <paramref name="planned"/> way the plan already chose
        /// its distance to whatever stands there: only what has moved into it since counts.
        /// People are carried forward <paramref name="foresee"/> seconds. False when the way is free.
        /// </summary>
        internal bool Look(Track track, float s, float v, float far, bool planned, float foresee, out Hazard found)
        {
            Refresh();
            found = new Hazard { Gap = float.MaxValue };
            far = MathF.Min(far, track.End + 0.5f - s);
            float y = track.Value(track.Y, s);
            float a0 = -_shape.Rear, a1 = _shape.Front;
            foreach (Seen o in _near)
            {
                float margin = o.Kind == HazardKind.Person ? PersonMargin : planned && o.M.Vel.sqrMagnitude < 1f ? 0f : CarMargin;
                float reach = (o.HalfLong + a1 + 1f) * (o.HalfLong + a1 + 1f);
                bool moves = o.M.Vel.sqrMagnitude > 1f;
                var now = new Block(o.M.Pos, o.M.Forward, o.HalfLong, o.HalfWide);
                float from = -1f, to = -1f;
                for (float d = 0f; d <= far; d += d < 12f ? 0.5f : 1f)
                {
                    Pose p = track.PoseAt(s + d);
                    float dx = o.M.Pos.x - p.X, dz = o.M.Pos.z - p.Z;
                    if (dx * dx + dz * dz > reach + 30f) { if (from >= 0f) break; continue; }
                    // Behind the bumper that leads, something touching already is left behind, not run into.
                    if (now.Touches(p, d < 0.5f ? (track.Dir > 0 ? a1 - 0.8f : a0) : a0, d < 0.5f ? (track.Dir > 0 ? a1 + 0.1f : a0 + 0.8f) : a1, _shape.HalfWidth + margin))
                    {
                        if (from < 0f) from = d;
                        to = d;
                    }
                    else if (from >= 0f) break;
                }
                float along = 0f;
                HazardKind kind = o.Kind;
                if (from >= 0f)
                {
                    Pose p = track.PoseAt(s + from);
                    along = (o.M.Vel.x * p.Fx + o.M.Vel.z * p.Fz) * track.Dir;
                    // Driving towards the car it is met earlier than where it stands now.
                    if (along < -1f) { from = MathF.Max(0f, from * v / MathF.Max(0.5f, v - along)); along = 0f; }
                    else if (moves && along < 1f) along = 0f;
                }
                else if (moves && Meets(track, s, v, far, o, margin, foresee, out from)) { kind = o.Kind == HazardKind.Person ? HazardKind.Person : HazardKind.Crossing; to = from; }
                if (from < 0f || from >= found.Gap) continue;
                found = new Hazard
                {
                    Kind = kind, Gap = from, Speed = MathF.Max(0f, along), What = o.Name, Id = o.Id, From = s + from, To = s + to,
                    Centre = o.M.Pos, Forward = o.M.Forward, HalfLong = o.HalfLong, HalfWide = o.HalfWide,
                };
            }
            Things(track, s, MathF.Min(far, ThingRange), y, ref found);
            return found.Kind != HazardKind.None;
        }

        /// <summary>
        /// Whether a moving car or person reaches the way at about the time this car does. Somebody driving the same way
        /// ahead is no crossing.
        /// </summary>
        private bool Meets(Track track, float s, float v, float far, Seen o, float margin, float foresee, out float at)
        {
            at = -1f;
            float pace = MathF.Max(v, 3.5f), seconds = o.Kind == HazardKind.Person ? Math.Clamp(foresee, 1.6f, Seconds) : Seconds;
            float speed = MathF.Sqrt(o.M.Vel.x * o.M.Vel.x + o.M.Vel.z * o.M.Vel.z);
            Vector3 pos = o.M.Pos;
            float heading = MathF.Atan2(o.M.Vel.x, o.M.Vel.z);
            for (float t = 0.4f; t <= seconds; t += 0.4f)
            {
                heading += o.M.Turn * 0.4f;
                pos += new Vector3(MathF.Sin(heading), 0f, MathF.Cos(heading)) * speed * 0.4f;
                var then = new Block(pos, new Vector3(MathF.Sin(heading), 0f, MathF.Cos(heading)), o.HalfLong, o.HalfWide);
                // The stretch the car can be on around that moment.
                float lo = MathF.Max(0f, pace * (t - 1.2f)), hi = MathF.Min(far, pace * (t + 1.2f));
                for (float d = lo; d <= hi; d += 1f)
                {
                    Pose p = track.PoseAt(s + d);
                    float dx = pos.x - p.X, dz = pos.z - p.Z;
                    if (dx * dx + dz * dz > 100f) continue;
                    if (!then.Touches(p, -_shape.Rear, _shape.Front, _shape.HalfWidth + margin)) continue;
                    float same = (MathF.Sin(heading) * p.Fx + MathF.Cos(heading) * p.Fz) * track.Dir;
                    if (same > 0.8f && speed >= v - 1f) return false;
                    if (at < 0f || d < at) at = d;
                    break;
                }
                if (at >= 0f) return true;
            }
            return false;
        }

        /// <summary>Loose things in the way that are neither a car nor a person, taller than a kerb.</summary>
        private void Things(Track track, float s, float far, float y, ref Hazard found)
        {
            Transform self = _car.transform;
            for (float d = 1.5f; d < far && d < found.Gap; d += 1.5f)
            {
                Pose p = track.PoseAt(s + d);
                float ground = track.Value(track.Y, s + d);
                float lead = track.Dir > 0 ? _shape.Front - 0.75f : -_shape.Rear + 0.75f;
                Vector3 middle = p.Point(lead, 0f, ground + 0.8f);
                var hits = Physics.OverlapBox(middle, new Vector3(_shape.HalfWidth, 0.45f, 0.75f), Quaternion.LookRotation(p.Forward), Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < hits.Length; i++)
                {
                    Collider c = hits[i];
                    if (c == null || c.attachedRigidbody == null) continue;
                    if (!_loose.TryGetValue(c.Pointer, out bool loose))
                    {
                        Transform t = c.transform;
                        loose = !t.IsChildOf(self) && c.GetComponentInParent<LandVehicle>() == null
                            && c.GetComponentInParent<Il2CppScheduleOne.NPCs.NPC>() == null && c.GetComponentInParent<Player>() == null
                            && c.GetComponentInParent<Il2CppScheduleOne.Trash.TrashItem>() == null;
                        _loose[c.Pointer] = loose;
                    }
                    if (!loose || c.bounds.max.y < ground + ThingHeight) continue;
                    Bounds b = c.bounds;
                    found = new Hazard { Kind = HazardKind.Thing, Gap = MathF.Max(0f, d - 0.75f), What = c.name, Id = c.Pointer, From = s + d, To = s + d + b.size.z, Centre = b.center, Forward = Vector3.forward, HalfLong = b.extents.z, HalfWide = b.extents.x };
                    return;
                }
            }
        }

        /// <summary>Everything near <paramref name="start"/> that a plan has to go around, as boxes. People keep <paramref name="personRoom"/> metres.</summary>
        internal List<Block> Blocks(Pose start, float radius, float personRoom)
        {
            Refresh();
            var blocks = new List<Block>();
            foreach (Seen o in _near)
            {
                float dx = o.M.Pos.x - start.X, dz = o.M.Pos.z - start.Z;
                if (dx * dx + dz * dz > radius * radius) continue;
                // A car driving through is gone by the time the plan is; the watch stops for it.
                if (o.Kind != HazardKind.Person && o.M.Vel.sqrMagnitude > 4f) continue;
                float room = o.Kind == HazardKind.Person ? personRoom : 0.1f;
                blocks.Add(new Block(o.M.Pos, o.M.Forward, o.HalfLong + room, o.HalfWide + room));
            }
            return blocks;
        }

        /// <summary>Whether another car is on the road ahead that comes towards the car, within <paramref name="metres"/>.</summary>
        internal bool Oncoming(Track track, float from, float metres, out string who)
        {
            who = string.Empty;
            foreach (Seen o in _near)
            {
                if (o.Kind == HazardKind.Person || o.Kind == HazardKind.Barrier || o.M.Vel.sqrMagnitude < 1f) continue;
                for (float d = 0f; d < metres; d += 3f)
                {
                    Pose p = track.PoseAt(from + d);
                    float dx = o.M.Pos.x - p.X, dz = o.M.Pos.z - p.Z;
                    if (dx * dx + dz * dz > 36f) continue;
                    if (o.M.Vel.x * p.Fx + o.M.Vel.z * p.Fz > -1f) break;
                    who = o.Name;
                    return true;
                }
            }
            return false;
        }

        /// <summary>Whether anybody is on a pedestrian crossing or about to step onto it.</summary>
        internal bool OnWalk(Crosswalks.Walk w)
        {
            foreach (Seen o in _near)
            {
                if (o.Kind != HazardKind.Person) continue;
                for (float t = 0f; t <= 1.2f; t += 0.6f)
                {
                    Vector3 d = o.M.Pos + o.M.Vel * t - w.Centre;
                    if (MathF.Abs(d.x * w.Across.x + d.z * w.Across.z) < w.HalfAcross - 0.2f && MathF.Abs(d.x * w.Along.x + d.z * w.Along.z) < w.HalfAlong + 0.3f) return true;
                }
            }
            return false;
        }

        /// <summary>Whether a moving car is within <paramref name="radius"/> metres of a point, other than right behind.</summary>
        internal bool Busy(Vector3 at, float radius)
        {
            Vector3 f = _car.transform.forward, here = _car.transform.position;
            foreach (Seen o in _near)
            {
                if (o.Kind == HazardKind.Barrier || (o.M.Pos - at).sqrMagnitude > radius * radius) continue;
                if (Vector3.Dot(o.M.Pos - here, f) < 0f) continue;
                if (o.Kind == HazardKind.Person || o.M.Vel.sqrMagnitude > 2f) return true;
            }
            return false;
        }

        private float _refreshed = -1f;

        private void Refresh()
        {
            float now = Time.time;
            if (now - _refreshed < 0.08f) return;
            _refreshed = now;
            _near.Clear();
            Vector3 here = _car.transform.position;
            var cars = NetworkSingleton<VehicleManager>.InstanceExists ? NetworkSingleton<VehicleManager>.Instance.AllVehicles : null;
            for (int i = 0; cars != null && i < cars.Count; i++)
            {
                LandVehicle o = cars[i];
                if (o == null || o.Pointer == _car.Pointer) continue;
                Vector3 pos = o.transform.position;
                if ((pos - here).sqrMagnitude > Range * Range || Mathf.Abs(pos.y - here.y) > 4f) continue;
                Vector3 middle = o.boundingBox != null ? o.boundingBox.transform.TransformPoint(o.boundingBox.center) : pos;
                Moving m = Follow(o.Pointer, middle, o.transform.forward, now);
                Vector3 dims = o.BoundingBoxDimensions;
                bool driven = o.IsOccupied || (o.Agent != null && o.Agent.AutoDriving);
                _near.Add(new Seen { Kind = driven || m.Vel.sqrMagnitude > 1f ? HazardKind.Traffic : HazardKind.Parked, Id = o.Pointer, Name = o.VehicleName, M = m, HalfLong = dims.z * 0.5f, HalfWide = dims.x * 0.5f });
            }
            var people = Il2CppScheduleOne.NPCs.NPCManager.NPCRegistry;
            for (int i = 0; people != null && i < people.Count; i++)
            {
                var n = people[i];
                if (n == null || !n.gameObject.activeInHierarchy) continue;
                Vector3 pos = n.transform.position;
                if ((pos - here).sqrMagnitude > Range * Range * 0.5f || Mathf.Abs(pos.y - here.y) > 2.5f || n.IsInVehicle || !n.isVisible) continue;
                _near.Add(new Seen { Kind = HazardKind.Person, Id = n.Pointer, Name = n.FirstName, M = Follow(n.Pointer, pos, n.transform.forward, now), HalfLong = PersonHalf, HalfWide = PersonHalf });
            }
            var players = Player.PlayerList;
            for (int i = 0; players != null && i < players.Count; i++)
            {
                Player p = players[i];
                if (p == null || p.IsInVehicle) continue;
                Vector3 pos = p.transform.position;
                if ((pos - here).sqrMagnitude > Range * Range * 0.5f || Mathf.Abs(pos.y - here.y) > 2.5f) continue;
                _near.Add(new Seen { Kind = HazardKind.Person, Id = p.Pointer, Name = p.PlayerName, M = Follow(p.Pointer, pos, p.transform.forward, now), HalfLong = PersonHalf, HalfWide = PersonHalf });
            }
            foreach (RoadCheckpoint cp in Checkpoints())
            {
                if (cp == null || cp.ActivationState != RoadCheckpoint.ECheckpointState.Enabled) continue;
                Barrier(cp.VehicleObstacle1, here, now);
                Barrier(cp.VehicleObstacle2, here, now);
            }
        }

        private static RoadCheckpoint[] _checkpoints;

        internal static RoadCheckpoint[] Checkpoints()
        {
            if (_checkpoints == null) _checkpoints = UnityEngine.Object.FindObjectsOfType<RoadCheckpoint>(true);
            return _checkpoints;
        }

        internal static void ResetWorld() => _checkpoints = null;

        private void Barrier(VehicleObstacle o, Vector3 here, float now)
        {
            if (o == null || o.col == null || !o.gameObject.activeInHierarchy) return;
            Bounds b = o.col.bounds;
            if ((b.center - here).sqrMagnitude > Range * Range) return;
            BoxCollider box = o.col.TryCast<BoxCollider>();
            Vector3 half = box != null ? Vector3.Scale(box.size, box.transform.lossyScale) * 0.5f : b.extents;
            _near.Add(new Seen
            {
                Kind = HazardKind.Barrier, Id = o.Pointer, Name = "police checkpoint", M = Follow(o.Pointer, b.center, box != null ? box.transform.forward : Vector3.forward, now),
                HalfLong = Mathf.Abs(half.z), HalfWide = Mathf.Abs(half.x),
            });
        }

        /// <summary>Speed and turn come from where a thing was before: cars far from the player are moved without physics and have no velocity.</summary>
        private Moving Follow(IntPtr id, Vector3 pos, Vector3 forward, float now)
        {
            forward.y = 0f;
            float heading = MathF.Atan2(forward.x, forward.z);
            if (!_tracks.TryGetValue(id, out Moving m) || now - m.At > 1.5f)
            {
                m = new Moving { Pos = pos, Forward = forward, Heading = heading, At = now };
                _tracks[id] = m;
                return m;
            }
            float dt = MathF.Max(0.01f, now - m.At);
            Vector3 vel = (pos - m.Pos) / dt; vel.y = 0f;
            if (vel.sqrMagnitude > 60f * 60f) vel = Vector3.zero;
            float blend = MathF.Min(1f, dt * 5f);
            m.Vel = Vector3.Lerp(m.Vel, vel, blend);
            m.Turn = Mathf.Lerp(m.Turn, Mathf.Clamp(Pose.Wrap(heading - m.Heading) / dt, -1.2f, 1.2f), blend);
            m.Still = m.Vel.sqrMagnitude < 0.1f ? m.Still + dt : 0f;
            m.Pos = pos; m.Forward = forward; m.Heading = heading; m.At = now;
            return m;
        }

        /// <summary>How long something has stood still, in seconds.</summary>
        internal float StillFor(IntPtr id) => _tracks.TryGetValue(id, out Moving m) ? m.Still : 0f;
    }
}
