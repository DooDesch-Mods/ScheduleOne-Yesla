using DooDesch.Localization;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using Il2CppPathfinding;
using Il2CppScheduleOne.Vehicles;
using Yesla.Net;
using Yesla.Vehicle;

namespace Yesla.Driving
{
    internal enum SummonState { Off, Coming, Arrived, Failed, Parking, Going }

    /// <summary>
    /// Actual Super Summon: the empty car drives itself over the roads to its owner and stops at the kerb nearest
    /// to them.
    ///
    /// Only the host can drive an empty car. <c>VehicleAgent.Navigate</c> returns unless the caller is the host, and
    /// a car nobody sits in is simulated by the host alone (<c>LandVehicle.ShouldBePhysicallySimulated</c>), its
    /// position reaching the clients through the car's NetworkTransform. So every summon runs here on the host, and
    /// a client asks for one with a request and hears back the result.
    ///
    /// Far from every player the game freezes an empty car; <see cref="Tick"/> keeps it awake, and <see cref="Driver"/>
    /// drives it like any other.
    /// </summary>
    internal static class Summon
    {
        /// <summary>Within this distance of its owner the car does not need to come.</summary>
        private const float AlreadyHere = 12f;
        /// <summary>A summon that has not arrived after this long is given up.</summary>
        private const float MaxSeconds = 300f;
        /// <summary>A car off the road may be put onto it only while no player is this close.</summary>
        private const float UnseenRadius = 40f;
        /// <summary>Road points near the player tried after the route to the player itself failed.</summary>
        private const int MaxRetries = 3;
        /// <summary>A summon stopped by its owner parks in a lot spot this close to where it was, else at the roadside.</summary>
        private const float StopParkRadius = 40f;

        private sealed class Job
        {
            internal LandVehicle Car;
            internal int CarId;
            internal string Owner;
            internal Vector3 Target;
            internal float Started;
            /// <summary>How many road points near the player were tried after the route to the player failed.</summary>
            internal int Retries;
            /// <summary>The road points already tried; two road links often share their closest point.</summary>
            internal readonly List<Vector3> Tried = new List<Vector3>();
            internal DriveProfile Profile;
            /// <summary>On its way into a parking spot or to the kerb rather than to the player.</summary>
            internal bool Parking;
            /// <summary>Go to target: the car drives to <see cref="Target"/> and parks there instead of meeting the player.</summary>
            internal bool GoTo;
            internal string Label = string.Empty;
            /// <summary>Logged once: the car was kinematic and is kept physical for the errand.</summary>
            internal bool WokeUp;
            /// <summary>The headlights were switched on for the way and go off at its end.</summary>
            internal bool Lit;
            /// <summary>When the summoning player's position is next compared with <see cref="Target"/>.</summary>
            internal float NextFollow;
        }

        /// <summary>A summoned car heads for the player's new position once they have walked this far from the old one.</summary>
        private const float FollowMove = 8f;
        private const float FollowEvery = 1.5f;

        // Host: the running summons, by car network id.
        private static readonly Dictionary<int, Job> Jobs = new Dictionary<int, Job>();

        // Everyone: what the host last said about each car's summon.
        private static readonly Dictionary<int, (SummonState state, string reason)> Status = new Dictionary<int, (SummonState, string)>();

        internal static int Revision { get; private set; }

        /// <summary>Fires on every peer when a summon of one of the local player's cars changes state.</summary>
        internal static event Action<LandVehicle, SummonState, string> MineChanged;

        internal static (SummonState state, string reason) StatusOf(LandVehicle car)
        {
            int id = car != null ? Fleet.NetId(car) : -1;
            return id >= 0 && Status.TryGetValue(id, out var s) ? s : (SummonState.Off, string.Empty);
        }

        // ---- the asking player -------------------------------------------------------------------------------------

        /// <summary>Ask for the car to come to the local player. Returns why not, or null.</summary>
        internal static string Request(LandVehicle car)
        {
            if (car == null) return "No Yesla.";
            if (!Fleet.IsMine(car)) return "This Yesla is not yours.";
            Player local = Player.Local;
            if (local == null) return "No player.";
            Vector3 at = local.transform.position;
            DriveProfile profile = DriveProfile.Current;
            YeslaNet.ToHost("req.summon", Fleet.NetId(car).ToString(CultureInfo.InvariantCulture), Fleet.MyCode(), Vec(at), profile.Id);
            Core.Log.Msg("[Summon] asked " + car.VehicleName + " #" + Fleet.NetId(car) + " to come to " + at.ToString("F0") + " (" + profile.Label + ").");
            return null;
        }

        /// <summary>Ask for the car to drive itself to <paramref name="target"/> and park there. Returns why not, or null.</summary>
        internal static string SendTo(LandVehicle car, Vector3 target, string label)
        {
            if (car == null) return "No Yesla.";
            if (!Fleet.IsMine(car)) return "This Yesla is not yours.";
            DriveProfile profile = DriveProfile.Current;
            YeslaNet.ToHost("req.goto", Fleet.NetId(car).ToString(CultureInfo.InvariantCulture), Fleet.MyCode(), Vec(target), profile.Id, label ?? string.Empty);
            Core.Log.Msg("[Summon] asked " + car.VehicleName + " #" + Fleet.NetId(car) + " to go to " + label + " at " + target.ToString("F0") + " (" + profile.Label + ").");
            return null;
        }

        internal static string Cancel(LandVehicle car)
        {
            if (car == null) return "No Yesla.";
            YeslaNet.ToHost("req.unsummon", Fleet.NetId(car).ToString(CultureInfo.InvariantCulture), Fleet.MyCode());
            Core.Log.Msg("[Summon] asked " + car.VehicleName + " #" + Fleet.NetId(car) + " to stop coming.");
            return null;
        }

        // ---- host --------------------------------------------------------------------------------------------------

        /// <param name="profileId">The requester's drive profile; an older client sends none and gets Standard.</param>
        /// <param name="goTo">Go to target: <paramref name="playerAt"/> is the destination, and the car parks there.</param>
        internal static void HostStart(int carId, string requester, Vector3 playerAt, string profileId, bool goTo = false, string label = null)
        {
            LandVehicle car = Fleet.FindById(carId);
            if (car == null) { Report(carId, SummonState.Failed, "The car is gone."); Core.Log.Warning("[Summon] no car #" + carId + "."); return; }

            Fleet.Rec rec = Fleet.HostRec(car);
            if (rec == null || rec.Owner != requester)
            {
                Core.Log.Warning("[Summon] " + requester + " may not summon " + car.VehicleName + " #" + carId + " (owner " + (rec?.Owner ?? "unknown") + ").");
                Report(carId, SummonState.Failed, "This Yesla is not yours.");
                return;
            }
            if (car.IsOccupied) { Report(carId, SummonState.Failed, "Someone is in the car."); Core.Log.Msg("[Summon] refused: #" + carId + " is occupied."); return; }
            if (car.Agent == null) { Report(carId, SummonState.Failed, "This car cannot drive itself."); Core.Log.Error("[Summon] #" + carId + " has no VehicleAgent."); return; }

            float distance = Vector3.Distance(car.transform.position, playerAt);
            if (distance < AlreadyHere && !goTo) { Report(carId, SummonState.Arrived, "Your car is already here."); Core.Log.Msg("[Summon] #" + carId + " is " + distance.ToString("F0") + " m away - already here."); return; }

            // Parked in a lot or a driveway the car is off the road graph, where the road AI does not start. Vanilla
            // then puts the car onto the nearest road; that jump is only acceptable while no player can see it.
            float fromRoad = car.Agent.GetDistanceFromVehicleGraph();
            bool snapToRoad = false;
            if (fromRoad > Autopilot.MaxDistanceFromRoad)
            {
                string watcher = PlayerNear(car.transform.position, UnseenRadius);
                if (watcher != null)
                {
                    Core.Log.Msg("[Summon] refused: #" + carId + " stands " + fromRoad.ToString("F0") + " m from the road and " + watcher + " is next to it.");
                    Report(carId, SummonState.Failed, "Your car is too far from the road.");
                    return;
                }
                snapToRoad = true;
                Core.Log.Msg("[Summon] #" + carId + " stands " + fromRoad.ToString("F0") + " m from the road with nobody near - putting it onto the road.");
            }

            if (Jobs.TryGetValue(carId, out Job old)) Stop(old, null, "summoned again");

            var job = new Job { Car = car, CarId = carId, Owner = requester, Target = playerAt, Started = Time.time, GoTo = goTo, Label = label ?? string.Empty };
            Jobs[carId] = job;
            DriveProfile profile = DriveProfile.Find(profileId);
            if (profile == null)
            {
                Core.Log.Msg("[Summon] request without a known drive profile ('" + profileId + "') - using Standard.");
                profile = DriveProfile.Standard;
            }
            job.Profile = profile;
            if (goTo && distance < AlreadyHere)
            {
                Core.Log.Msg("[Summon] #" + carId + " is " + distance.ToString("F0") + " m from " + job.Label + " - parking right there.");
                snapToRoad = false;
            }
            Report(carId, goTo ? SummonState.Going : SummonState.Coming, goTo ? job.Label : string.Empty);
            Lamps(job, true);
            Core.Log.Msg("[Summon] " + car.VehicleName + " #" + carId + " drives to " + (goTo ? job.Label : requester) + " at " + playerAt.ToString("F0") + ", " + distance.ToString("F0") + " m away.");

            if (!snapToRoad) { Go(job, playerAt); return; }
            MelonLoader.MelonCoroutines.Start(SnapThenGo(job));
        }

        /// <summary>
        /// Vanilla's own snap (ensureProximityToGraph) moves the car and searches the route in the same frame, and
        /// that search fails. Moving the car here and searching a moment later finds the route.
        /// </summary>
        private static IEnumerator SnapThenGo(Job job)
        {
            try
            {
                Vector3 from = job.Car.transform.position;
                job.Car.Agent.Teleporter.MoveToGraph(false);
                Core.Log.Msg("[Summon] #" + job.CarId + " put onto the road: " + from.ToString("F0") + " -> " + job.Car.transform.position.ToString("F0") + ".");
            }
            catch (Exception e) { Core.Log.Error("[Summon] could not put #" + job.CarId + " onto the road: " + e.Message); Finish(job, SummonState.Failed, "Your car is too far from the road.", "snap failed"); yield break; }
            yield return new WaitForSeconds(0.5f);
            if (!Jobs.TryGetValue(job.CarId, out Job current) || current != job || job.Car == null) { Core.Log.Msg("[Summon] #" + job.CarId + " summon ended while the car was put onto the road."); yield break; }
            try { Go(job, job.Target); }
            catch (Exception e) { Core.Log.Error("[Summon] #" + job.CarId + " could not start after the snap: " + e.Message); Finish(job, SummonState.Failed, "No route to you.", "start failed"); }
        }

        private static void Go(Job job, Vector3 target)
        {
            Driver.Start(new DriveOrder
            {
                Car = job.Car, Who = "Summon", Profile = job.Profile, Target = target, ParkRadius = job.GoTo ? StopParkRadius : 0f, Driverless = true,
                Parking = _ => { if (job.Parking) return; job.Parking = true; Report(job.CarId, SummonState.Parking, string.Empty); },
                Done = (end, why) => OnDone(job, end, why),
            });
        }

        /// <summary>
        /// The route search fails when no car can reach the player's spot: a walled yard, a building, a field. The
        /// car then heads for a road point near them instead, one of the nearest road links in turn - a point on a
        /// road link always has a route.
        /// </summary>
        private static void RetryNearestRoad(Job job)
        {
            Vector3? road = null;
            try
            {
                var links = NodeLink.GetClosestLinks(job.Target, MaxRetries * 2);
                for (int i = 0; links != null && i < links.Count && road == null; i++)
                {
                    Vector3 point = links[i].GetClosestPoint(job.Target);
                    if (!job.Tried.Exists(t => Vector3.Distance(t, point) < 1f)) road = point;
                }
            }
            catch (Exception e) { Core.Log.Error("[Summon] could not find the road nearest to " + job.Target.ToString("F0") + ": " + e.Message); Finish(job, SummonState.Failed, "No route to you.", "no road near the player"); return; }
            if (road == null) { Finish(job, SummonState.Failed, "No route to you.", "no untried road point left near the player"); return; }
            job.Tried.Add(road.Value);
            Core.Log.Msg("[Summon] #" + job.CarId + ": no route to " + job.Target.ToString("F0") + " - trying road point " + job.Retries + " at " + road.Value.ToString("F0") + ", " + Vector3.Distance(road.Value, job.Target).ToString("F0") + " m from the player.");
            try { Go(job, road.Value); }
            catch (Exception e) { Core.Log.Error("[Summon] retry for #" + job.CarId + " failed: " + e.Message); Finish(job, SummonState.Failed, "No route to you.", "retry failed"); }
        }

        internal static void HostCancel(int carId, string requester)
        {
            if (!Jobs.TryGetValue(carId, out Job job)) { Core.Log.Msg("[Summon] cancel for #" + carId + ": nothing running."); Report(carId, SummonState.Off, string.Empty); return; }
            if (job.Owner != requester) { Core.Log.Warning("[Summon] " + requester + " may not cancel the summon of #" + carId + "."); return; }
            if (job.Parking) { Finish(job, SummonState.Off, string.Empty, "parking cancelled by the owner"); return; }
            Drive drive = Driver.Of(job.Car);
            if (drive == null) { Finish(job, SummonState.Off, string.Empty, "cancelled before the car set off"); return; }
            job.Parking = true;
            Report(carId, SummonState.Parking, string.Empty);
            drive.PullOver(StopParkRadius, "stopped by its owner");
        }

        private static void OnDone(Job job, DriveEnd end, string why)
        {
            if (!Jobs.TryGetValue(job.CarId, out Job current) || current != job) { Core.Log.Msg("[Summon] #" + job.CarId + ": the drive ended (" + end + ") after its errand did."); return; }
            switch (end)
            {
                case DriveEnd.NoRoute:
#if DEBUG
                    if (job.Retries == 0) Debugging.NavCheck.Run(job.Car, job.Target);
#endif
                    if (job.Retries < MaxRetries && job.Car != null) { job.Retries++; RetryNearestRoad(job); break; }
                    Finish(job, SummonState.Failed, job.GoTo ? "No route there." : "No route to you.", "no route, " + MaxRetries + " road points near the target tried");
                    break;
                case DriveEnd.Stuck: Finish(job, SummonState.Failed, "Your car got stuck.", why); break;
                case DriveEnd.Checkpoint: Finish(job, SummonState.Failed, "A police checkpoint blocks the way.", why); break;
                default:
                    if (job.GoTo || job.Parking) Finish(job, SummonState.Off, string.Empty, why);
                    else
                    {
                        Chassis.Api.ChassisApi.Honk(job.Car, flash: true);
                        Finish(job, SummonState.Arrived, "Your car is here.", why);
                    }
                    break;
            }
        }

        /// <summary>Host, from OnUpdate: someone got in, the car vanished, or the summon took too long.</summary>
        internal static void Tick()
        {
#if SNITCH
            using var __perf = Snitch.Api.Profiler.Sample("Yesla.Summon.Tick");
#endif
            if (!YeslaNet.IsHost) return;
            ClearSettled();
            if (Jobs.Count == 0) return;
            var jobs = new List<Job>(Jobs.Values);
            foreach (Job job in jobs)
            {
                if (job.Car == null) { Finish(job, SummonState.Failed, "The car is gone.", "car destroyed"); continue; }
                if (job.Car.IsOccupied) { Finish(job, SummonState.Off, string.Empty, "someone got in"); continue; }
                if (Time.time - job.Started > MaxSeconds) { Finish(job, SummonState.Failed, "Summon took too long.", "timed out after " + MaxSeconds + " s"); continue; }
                // An empty car further than 30 m * lodBias from every player turns kinematic and ignores the throttle
                // (LandVehicle.ShouldBePhysicallySimulated), and a Go to target usually ends far from everyone. A car
                // that was just occupied stays simulated, so the errand keeps it that way.
                if (job.Car.Rb != null && job.Car.Rb.isKinematic && !job.WokeUp) { Core.Log.Msg("[Summon] #" + job.CarId + " is kinematic away from every player - keeping it physical for the errand."); job.WokeUp = true; }
                job.Car.timeOnLastOccupied = Time.timeSinceLevelLoad;
                // The afterglow of a car left at night ends after a minute, the way to its owner may take longer.
                if (job.Lit && job.Car.GetComponent<VehicleLights>() is { HeadlightsOn: false } dark) dark.HeadlightsOn = true;
                if (!job.GoTo && !job.Parking && Time.time >= job.NextFollow) Follow(job);
            }
        }

        /// <summary>
        /// Summon: the player walked away from where they called the car, so it drives to where they are now.
        /// </summary>
        private static void Follow(Job job)
        {
            job.NextFollow = Time.time + FollowEvery;
            Player owner = OwnerOf(job);
            if (owner == null) { Core.Log.Warning("[Summon] #" + job.CarId + ": its owner " + job.Owner + " is not in the game - keeping the old target."); job.NextFollow = Time.time + 10f; return; }
            Vector3 now = owner.transform.position;
            float moved = Vector3.Distance(now, job.Target);
            if (moved < FollowMove) return;
            Drive drive = Driver.Of(job.Car);
            if (drive == null) { Core.Log.Msg("[Summon] #" + job.CarId + ": " + job.Owner + " moved " + moved.ToString("F0") + " m before the car set off - the target is updated for the start."); job.Target = now; return; }
            // In the middle of a manoeuvre the car finishes that first; the next look tries again.
            if (!drive.Redirect(now, false)) return;
            Core.Log.Msg("[Summon] #" + job.CarId + ": " + job.Owner + " moved " + moved.ToString("F0") + " m from " + job.Target.ToString("F0") + " - driving to " + now.ToString("F0") + " instead.");
            job.Target = now;
            job.Retries = 0;
            job.Tried.Clear();
        }

        private static Player OwnerOf(Job job)
        {
            var players = Player.PlayerList;
            for (int i = 0; i < players.Count; i++)
            {
                Player p = players[i];
                if (p != null && p.PlayerCode == job.Owner) return p;
            }
            return null;
        }

        private static float _nextSettledCheck;

        /// <summary>Host: "Your car is here." ends when someone gets in; the phone stops showing it.</summary>
        private static void ClearSettled()
        {
            if (Status.Count == 0 || Time.time < _nextSettledCheck) return;
            _nextSettledCheck = Time.time + 1f;
            List<int> settled = null;
            foreach (var kv in Status)
            {
                if (kv.Value.state == SummonState.Off || Jobs.ContainsKey(kv.Key)) continue;
                LandVehicle car = Fleet.FindById(kv.Key);
                if (car != null && !car.IsOccupied) continue;
                (settled ??= new List<int>()).Add(kv.Key);
            }
            if (settled == null) return;
            foreach (int id in settled)
            {
                Core.Log.Msg("[Summon] #" + id + " was " + Status[id].state + "; someone got in or the car is gone - status cleared.");
                Report(id, SummonState.Off, string.Empty);
            }
        }

        /// <summary>Headlights for the way; a car whose lights were on before keeps them.</summary>
        private static void Lamps(Job job, bool on)
        {
            VehicleLights lights = job.Car.GetComponent<VehicleLights>();
            if (lights == null) { Core.Log.Warning("[Summon] #" + job.CarId + " has no headlights to switch."); return; }
            if (!on && !job.Lit) return;
            // Whoever got in keeps the light; the switch is theirs from here on.
            if (!on && job.Car.IsOccupied) { Core.Log.Msg("[Summon] #" + job.CarId + " headlights stay on for its driver."); return; }
            job.Lit = on;
            lights.HeadlightsOn = on;
            Core.Log.Msg("[Summon] #" + job.CarId + " headlights " + (on ? "on" : "off") + ".");
        }

        private static void Finish(Job job, SummonState state, string message, string why)
        {
            Stop(job, message, why);
            Report(job.CarId, state, message);
        }

        private static void Stop(Job job, string message, string why)
        {
            if (Jobs.TryGetValue(job.CarId, out Job current) && current == job) Jobs.Remove(job.CarId);
            LandVehicle car = job.Car;
            Core.Log.Msg("[Summon] #" + job.CarId + " stops: " + why + ".");
            if (car == null) return;
            Driver.Stop(car, why);
            Lamps(job, false);
        }

        /// <param name="message">English; each peer translates it into its own language in <see cref="ApplyState"/>.</param>
        private static void Report(int carId, SummonState state, string message) =>
            YeslaNet.ToAll("summon", carId.ToString(CultureInfo.InvariantCulture), state.ToString(), message ?? string.Empty);

        // ---- everyone ----------------------------------------------------------------------------------------------

        internal static void ApplyState(string carIdText, string stateText, string message)
        {
            if (!int.TryParse(carIdText, out int carId) || !Enum.TryParse(stateText, out SummonState state))
            {
                Core.Log.Warning("[Summon] unreadable status '" + carIdText + "' '" + stateText + "'.");
                return;
            }
            // The message of a car on its way to a target is that place's name, not a text of this mod.
            if (state != SummonState.Going) message = L10n.T(message);
            Status[carId] = (state, message);
            Revision++;
            LandVehicle car = Fleet.FindById(carId);
            if (car != null && Fleet.IsMine(car))
            {
                Core.Log.Msg("[Summon] my " + car.VehicleName + " #" + carId + ": " + state + (message.Length > 0 ? " (" + message + ")" : "") + ".");
                try { MineChanged?.Invoke(car, state, message); }
                catch (Exception e) { Core.Log.Error("[Summon] a listener failed: " + e); }
            }
        }

        /// <summary>The name of a player within <paramref name="radius"/> of <paramref name="at"/>, or null.</summary>
        private static string PlayerNear(Vector3 at, float radius)
        {
            var players = Player.PlayerList;
            for (int i = 0; i < players.Count; i++)
            {
                Player p = players[i];
                if (p != null && Vector3.Distance(p.transform.position, at) < radius) return p.PlayerName;
            }
            return null;
        }

        internal static string Vec(Vector3 v) =>
            v.x.ToString("F2", CultureInfo.InvariantCulture) + "," + v.y.ToString("F2", CultureInfo.InvariantCulture) + "," + v.z.ToString("F2", CultureInfo.InvariantCulture);

        internal static bool TryVec(string s, out Vector3 v)
        {
            v = Vector3.zero;
            string[] p = (s ?? string.Empty).Split(',');
            if (p.Length != 3) return false;
            if (!float.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                || !float.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y)
                || !float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float z)) return false;
            v = new Vector3(x, y, z);
            return true;
        }

        internal static string Describe()
        {
            var sb = new System.Text.StringBuilder("summon jobs=" + Jobs.Count);
            foreach (var j in Jobs.Values)
                sb.Append(" [#").Append(j.CarId).Append(" to ").Append(j.Owner).Append(" dist=")
                  .Append(j.Car != null ? Vector3.Distance(j.Car.transform.position, j.Target).ToString("F0") : "-")
                  .Append(" speed=").Append(j.Car != null ? j.Car.Speed_Kmh.ToString("F0") : "-")
                  .Append(" kinematic=").Append(j.Car?.Agent != null && j.Car.Agent.KinematicMode)
                  .Append(" driver=").Append(Driver.Describe(j.Car)).Append(']');
            foreach (var kv in Status) sb.Append(" status#").Append(kv.Key).Append('=').Append(kv.Value.state);
            return sb.ToString();
        }

        internal static void Reset()
        {
            Jobs.Clear();
            Status.Clear();
        }
    }
}
