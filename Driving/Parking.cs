using System;
using System.Collections.Generic;
using Il2CppScheduleOne.Map;
using Il2CppScheduleOne.Vehicles;

namespace Yesla.Driving
{
    /// <summary>Where a car is to park: a spot in one of the game's parking lots.</summary>
    internal sealed class ParkTarget
    {
        internal ParkingLot Lot;
        internal int Index = -1;
        internal ParkingSpot Spot;
        /// <summary>The car's root position once parked, and the direction it faces then.</summary>
        internal Vector3 Centre, Heading;
        /// <summary>Where the road AI brings the car at the lot.</summary>
        internal Vector3 Entry;
        internal string Label = string.Empty;
        /// <summary>Backed into the spot, so the car faces out of it; <see cref="Heading"/> points to the aisle then.</summary>
        internal bool Reverse;

        /// <summary>The direction the car moves in to get into the spot.</summary>
        internal Vector3 Into => Reverse ? -Heading : Heading;

        internal string LotGuid => Lot != null ? Lot.GUID.ToString() : string.Empty;
    }

    /// <summary>
    /// The parking spots of the game's lots: which are free, how a car stands in them, and who holds one. The way in is
    /// worked out by <see cref="ManeuverPlan"/> and driven by <see cref="Driver"/>.
    /// </summary>
    internal static class Parking
    {
        private const float SearchRadius = 60f;
        private const int MaxCandidates = 40;
        /// <summary>Spots offered to one plan; more only cost time, the nearest ones win anyway.</summary>
        private const int MaxChoices = 6;
        /// <summary>The host frees a spot once its car is this far from it.</summary>
        private const float LeaveDistance = 5f;

        private static readonly List<ParkingLot> Lots = new List<ParkingLot>();
        private static bool _lotsFound;

        private static bool BacksIn => Config.Preferences.ParkDirection != "forward";

        // ---- finding a spot ----------------------------------------------------------------------------------------

        private static List<ParkingLot> AllLots()
        {
            if (_lotsFound) return Lots;
            Lots.Clear();
            try
            {
                foreach (ParkingLot lot in UnityEngine.Object.FindObjectsOfType<ParkingLot>())
                    if (lot != null) Lots.Add(lot);
                _lotsFound = true;
                Core.Log.Msg("[Park] " + Lots.Count + " parking lot(s) in the world.");
            }
            catch (Exception e) { Core.Log.Error("[Park] could not list the parking lots: " + e.Message); }
            return Lots;
        }

        private static List<(float d, ParkingLot lot, int index, ParkingSpot spot)> Around(LandVehicle car, Vector3 near, float radius)
        {
            var found = new List<(float d, ParkingLot lot, int index, ParkingSpot spot)>();
            foreach (ParkingLot lot in AllLots())
            {
                if (lot == null || lot.ParkingSpots == null) continue;
                for (int i = 0; i < lot.ParkingSpots.Count; i++)
                {
                    ParkingSpot spot = lot.ParkingSpots[i];
                    if (spot == null || spot.AlignmentPoint == null) continue;
                    float d = Flat(spot.AlignmentPoint.position - near).magnitude;
                    if (d <= radius) found.Add((d, lot, i, spot));
                }
            }
            found.Sort((a, b) => a.d.CompareTo(b.d));
            return found;
        }

        private static bool Taken(LandVehicle car, ParkingSpot spot) =>
            !spot.IsUsable || (spot.OccupantVehicle != null && spot.OccupantVehicle.Pointer != car.Pointer);

        /// <summary>The nearest free lot spot within <paramref name="radius"/> of <paramref name="near"/>, or null.</summary>
        internal static ParkTarget Find(LandVehicle car, Vector3 near, out string why, float radius = SearchRadius)
        {
            var candidates = Around(car, near, radius);
            if (candidates.Count == 0) { why = "no parking lot within " + radius.ToString("F0") + " m"; return null; }
            int taken = 0, blocked = 0;
            for (int c = 0; c < candidates.Count && c < MaxCandidates; c++)
            {
                var (d, lot, index, spot) = candidates[c];
                if (Taken(car, spot)) { taken++; continue; }
                ParkTarget t = ForSpot(car, lot, index, spot, BacksIn);
                if (!Free(car, t, out string what)) { blocked++; if (blocked <= 3) Core.Log.Msg("[Park] " + t.Label + " is blocked by " + what + "."); continue; }
                why = string.Empty;
                Core.Log.Msg("[Park] chose " + t.Label + ", " + d.ToString("F0") + " m from the destination (" + taken + " taken, " + blocked + " blocked before it).");
                return t;
            }
            why = "all " + Mathf.Min(candidates.Count, MaxCandidates) + " spot(s) nearby are taken";
            return null;
        }

        /// <summary>
        /// The free spots a car at <paramref name="from"/> could take for a destination <paramref name="near"/>, nearest to
        /// the destination first, each in every direction the player allows.
        /// </summary>
        internal static List<ParkTarget> Choices(LandVehicle car, Vector3 near, float radius, Vector3 from, float reach)
        {
            var into = new List<ParkTarget>();
            string mode = Config.Preferences.ParkDirection;
            int spots = 0;
            foreach (var (_, lot, index, spot) in Around(car, near, radius))
            {
                if (spots >= MaxChoices) break;
                if (Taken(car, spot) || Flat(spot.AlignmentPoint.position - from).magnitude > reach) continue;
                ParkTarget back = ForSpot(car, lot, index, spot, true);
                if (!Free(car, back, out _)) continue;
                spots++;
                if (mode != "forward") into.Add(back);
                if (mode == "forward" || mode == "auto") into.Add(ForSpot(car, lot, index, spot, false));
            }
            return into;
        }

        /// <summary>Free lot spots within <paramref name="radius"/> of <paramref name="near"/>, laid out for this car.</summary>
        internal static void Nearby(LandVehicle car, Vector3 near, float radius, List<ParkTarget> into)
        {
            into.Clear();
            foreach (ParkingLot lot in AllLots())
            {
                if (lot == null || lot.ParkingSpots == null) continue;
                for (int i = 0; i < lot.ParkingSpots.Count; i++)
                {
                    ParkingSpot spot = lot.ParkingSpots[i];
                    if (spot == null || spot.AlignmentPoint == null || !spot.IsUsable) continue;
                    if (Flat(spot.AlignmentPoint.position - near).magnitude > radius) continue;
                    if (spot.OccupantVehicle != null && spot.OccupantVehicle.Pointer != car.Pointer) continue;
                    ParkTarget t = ForSpot(car, lot, i, spot, BacksIn);
                    if (Free(car, t, out _)) into.Add(t);
                }
            }
        }

        private static ParkTarget ForSpot(LandVehicle car, ParkingLot lot, int index, ParkingSpot spot, bool reverse)
        {
            // Vanilla puts the car's centre at the same place for both; only the rotation turns round.
            var aligned = car.GetAlignmentTransform(spot.AlignmentPoint, reverse ? EParkingAlignment.RearToKerb : EParkingAlignment.FrontToKerb);
            var t = new ParkTarget
            {
                Lot = lot, Index = index, Spot = spot, Centre = aligned.Item1,
                Heading = Flat(aligned.Item2 * Vector3.forward).normalized, Reverse = reverse,
                Label = lot.gameObject.name + " #" + index,
            };
            t.Entry = lot.EntryPoint != null ? lot.EntryPoint.position : t.Centre - t.Into * 8f;
            return t;
        }

        /// <summary>Whether anything stands in the space the car will take, at bumper to roof height.</summary>
        internal static bool Free(LandVehicle car, ParkTarget t, out string what)
        {
            what = string.Empty;
            Vector3 dims = car.BoundingBoxDimensions;
            // The floor, not the roof of a car standing in the spot: from that roof the box floated above the car
            // and every taken spot counted as free.
            float ground = Ground(car, t.Centre + Vector3.up);
            Vector3 middle = new Vector3(t.Centre.x, ground + 0.95f, t.Centre.z);
            Vector3 half = new Vector3(dims.x * 0.5f, 0.5f, dims.z * 0.5f - 0.3f);
            var hits = Physics.OverlapBox(middle, half, Quaternion.LookRotation(t.Heading), Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < hits.Length; i++)
            {
                Collider c = hits[i];
                if (c == null || c.transform.IsChildOf(car.transform) || CarShape.Aboard(c, car)) continue;
                Transform up = c.transform.parent;
                what = (up != null ? up.name + "/" : "") + c.name;
                return false;
            }
            return true;
        }

#if DEBUG
        /// <summary>The highest static ground straight down from <paramref name="top"/>, skipping the car.</summary>
        private static bool GroundAt(LandVehicle car, Vector3 top, out float h)
        {
            h = float.MinValue;
            var hits = Physics.RaycastAll(top, Vector3.down, 4f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < hits.Length; i++)
            {
                Collider c = hits[i].collider;
                if (c == null || c.attachedRigidbody != null || c.transform.IsChildOf(car.transform)) continue;
                if (hits[i].point.y > h) h = hits[i].point.y;
            }
            return h > float.MinValue;
        }

#endif

        /// <summary>
        /// The ground height under the car, skipping the car's own colliders, people, and anything above
        /// <paramref name="pos"/>: a car's pivot stands above its floor, and the player sitting in the car has a collider
        /// of its own that is no child of the car.
        /// </summary>
        internal static float Ground(LandVehicle car, Vector3 pos)
        {
            float best = pos.y - 0.5f, bestD = float.MaxValue;
            var hits = Physics.RaycastAll(pos + Vector3.up, Vector3.down, 4f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < hits.Length; i++)
            {
                Collider c = hits[i].collider;
                if (c == null || c.transform.IsChildOf(car.transform) || c.attachedRigidbody != null) continue;
                if (hits[i].point.y > pos.y + 0.1f) continue;
                if (c.GetComponentInParent<Il2CppScheduleOne.PlayerScripts.Player>() != null
                    || c.GetComponentInParent<Il2CppScheduleOne.NPCs.NPC>() != null) continue;
                if (hits[i].distance < bestD) { bestD = hits[i].distance; best = hits[i].point.y; }
            }
            return best;
        }

        private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

        // ---- host: which spot each Yesla holds ---------------------------------------------------------------------

        private static readonly Dictionary<IntPtr, (LandVehicle car, ParkingSpot spot, string label, float comesBy)> Held =
            new Dictionary<IntPtr, (LandVehicle, ParkingSpot, string, float)>();
        /// <summary>A car on its way into its spot may take this long until the spot counts as left again.</summary>
        private const float ComesWithin = 45f;
        private static float _heldCheck;

        /// <summary>Host: marks the spot as taken by <paramref name="car"/>, so vanilla parks no NPC car into it.</summary>
        internal static void HostTake(LandVehicle car, string lotGuid, string indexText)
        {
            if (!int.TryParse(indexText, out int index)) { Core.Log.Warning("[Park] unreadable spot index '" + indexText + "'."); return; }
            ParkingLot lot = null;
            foreach (ParkingLot l in AllLots()) if (l != null && l.GUID.ToString() == lotGuid) { lot = l; break; }
            if (lot == null) { Core.Log.Warning("[Park] no parking lot " + lotGuid + " on the host."); return; }
            if (index < 0 || index >= lot.ParkingSpots.Count) { Core.Log.Warning("[Park] " + lot.gameObject.name + " has no spot #" + index + "."); return; }
            ParkingSpot spot = lot.ParkingSpots[index];
            string label = lot.gameObject.name + " #" + index;
            if (spot.OccupantVehicle != null && spot.OccupantVehicle.Pointer != car.Pointer)
            {
                Core.Log.Warning("[Park] " + label + " is already held by " + spot.OccupantVehicle.VehicleName + " - not marking it.");
                return;
            }
            if (Held.TryGetValue(car.Pointer, out var had))
            {
                if (had.spot != null && had.spot.Pointer == spot.Pointer) { Held[car.Pointer] = (car, spot, label, Time.time + ComesWithin); return; }
                if (had.spot != null && had.spot.OccupantVehicle != null && had.spot.OccupantVehicle.Pointer == car.Pointer) had.spot.SetOccupant(null);
                Core.Log.Msg("[Park] host: " + had.label + " free again (the car takes another).");
            }
            spot.SetOccupant(car);
            Held[car.Pointer] = (car, spot, label, Time.time + ComesWithin);
            Core.Log.Msg("[Park] host: " + label + " held by " + car.VehicleName + ".");
        }

        /// <summary>Host, every second: frees the spots whose car has driven off or is gone.</summary>
        internal static void HostTick()
        {
            if (Held.Count == 0) return;
            _heldCheck -= Time.deltaTime;
            if (_heldCheck > 0f) return;
            _heldCheck = 1f;
            List<IntPtr> gone = null;
            foreach (var kv in Held)
            {
                var (car, spot, label, comesBy) = kv.Value;
                bool carGone = car == null || car.gameObject == null;
                if (!carGone && spot != null && spot.AlignmentPoint != null
                    && (Time.time < comesBy || Flat(car.transform.position - spot.AlignmentPoint.position).magnitude <= LeaveDistance + car.BoundingBoxDimensions.z * 0.5f))
                    continue;
                if (spot != null && (spot.OccupantVehicle == null || carGone || spot.OccupantVehicle.Pointer == car.Pointer)) spot.SetOccupant(null);
                Core.Log.Msg("[Park] host: " + label + " free again (" + (carGone ? "the car is gone" : "the car drove off") + ").");
                (gone ??= new List<IntPtr>()).Add(kv.Key);
            }
            if (gone != null) foreach (IntPtr k in gone) Held.Remove(k);
        }

#if DEBUG
        /// <summary>
        /// The lot nearest <paramref name="near"/> as numbers: its entry, each spot as the car would take it, and the
        /// static colliders around it with their bounds, to read a lot's layout without a picture.
        /// </summary>
        internal static string MapLot(LandVehicle car, Vector3 near, float radius)
        {
            ParkingLot best = null;
            float bestD = float.MaxValue;
            foreach (ParkingLot lot in AllLots())
            {
                if (lot == null || lot.ParkingSpots == null) continue;
                for (int i = 0; i < lot.ParkingSpots.Count; i++)
                {
                    ParkingSpot s = lot.ParkingSpots[i];
                    if (s == null || s.AlignmentPoint == null) continue;
                    float d = Flat(s.AlignmentPoint.position - near).magnitude;
                    if (d < bestD) { bestD = d; best = lot; }
                }
            }
            if (best == null) return "lotmap: no lot";
            var sb = new System.Text.StringBuilder();
            sb.Append("lotmap ").Append(best.gameObject.name).Append(" at ").Append(best.transform.position.ToString("F1"));
            if (best.EntryPoint != null) sb.Append(" entry ").Append(best.EntryPoint.position.ToString("F1")).Append(" facing ").Append(Flat(best.EntryPoint.forward).ToString("F2"));
            Vector3 mid = Vector3.zero;
            int n = 0;
            for (int i = 0; i < best.ParkingSpots.Count; i++)
            {
                ParkingSpot s = best.ParkingSpots[i];
                if (s == null || s.AlignmentPoint == null) continue;
                ParkTarget t = ForSpot(car, best, i, s, BacksIn);
                bool free = Free(car, t, out string what);
                sb.Append("\n  #").Append(i).Append(" centre ").Append(t.Centre.ToString("F1")).Append(" heading ").Append(t.Heading.ToString("F2"))
                  .Append(free ? " free" : " blocked by " + what);
                mid += t.Centre;
                n++;
            }
            if (n > 0) mid /= n;
            float floor = Ground(car, mid + Vector3.up);
            var seen = new HashSet<IntPtr>();
            var hits = Physics.OverlapSphere(mid, radius, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            int listed = 0;
            for (int i = 0; i < hits.Length && listed < 200; i++)
            {
                Collider c = hits[i];
                if (c == null || c.attachedRigidbody != null || !seen.Add(c.Pointer)) continue;
                Bounds b = c.bounds;
                // What a car can touch: from the kerb to the roof, not the floors above.
                if (b.size.x > 30f || b.size.z > 30f || b.max.y < floor + 0.1f || b.min.y > floor + 1.6f) continue;
                Transform up = c.transform.parent;
                sb.Append("\n  obj ").Append(up != null ? up.name + "/" : "").Append(c.name)
                  .Append(" c ").Append(b.center.ToString("F1")).Append(" s ").Append(b.size.ToString("F1"));
                listed++;
            }
            // Ground height around the lot in decimetres above its floor, one cell per metre, rows from north to south;
            // a jump of two or more between neighbours is a kerb.
            int half = Mathf.CeilToInt(radius);
            sb.Append("\n  ground dm above ").Append(floor.ToString("F2")).Append(", x from ").Append((Mathf.Round(mid.x) - half).ToString("F0"))
              .Append(" to ").Append((Mathf.Round(mid.x) + half).ToString("F0")).Append(", z from ").Append((Mathf.Round(mid.z) + half).ToString("F0")).Append(" down");
            for (int dz = half; dz >= -half; dz--)
            {
                sb.Append("\n  z ").Append((Mathf.Round(mid.z) + dz).ToString("F0")).Append(":");
                for (int dx = -half; dx <= half; dx++)
                {
                    var p = new Vector3(Mathf.Round(mid.x) + dx, floor + 3f, Mathf.Round(mid.z) + dz);
                    if (!GroundAt(car, p, out float h)) { sb.Append("  ."); continue; }
                    int dm = Mathf.RoundToInt((h - floor) * 10f);
                    sb.Append(dm > 99 ? " ##" : dm.ToString().PadLeft(3));
                }
            }
            return sb.ToString();
        }
#endif

        internal static string DescribeLots(Vector3 near, float radius)
        {
            var parts = new List<string>();
            foreach (ParkingLot lot in AllLots())
            {
                if (lot == null || lot.ParkingSpots == null || lot.ParkingSpots.Count == 0) continue;
                Vector3 at = lot.ParkingSpots[0] != null && lot.ParkingSpots[0].AlignmentPoint != null ? lot.ParkingSpots[0].AlignmentPoint.position : lot.transform.position;
                float d = Flat(at - near).magnitude;
                if (d > radius) continue;
                int free = 0;
                for (int i = 0; i < lot.ParkingSpots.Count; i++)
                    if (lot.ParkingSpots[i] != null && lot.ParkingSpots[i].IsUsable && lot.ParkingSpots[i].OccupantVehicle == null) free++;
                parts.Add(lot.gameObject.name + " " + d.ToString("F0") + " m: " + free + "/" + lot.ParkingSpots.Count + " free, entry " + (lot.EntryPoint != null ? lot.EntryPoint.position.ToString("F0") : "none"));
            }
            return parts.Count == 0 ? "no parking lot within " + radius.ToString("F0") + " m" : string.Join("; ", parts);
        }

        internal static void Reset()
        {
            Lots.Clear();
            _lotsFound = false;
            Held.Clear();
        }
    }
}
