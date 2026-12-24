using System;
using System.Collections.Generic;
using Il2CppScheduleOne.Vehicles;

namespace Yesla.Driving
{
    internal enum DriveEnd { Parked, AtKerb, Arrived, NoRoute, Stuck, Checkpoint }

    /// <summary>What a car is asked to do, and who hears about it.</summary>
    internal sealed class DriveOrder
    {
        internal LandVehicle Car;
        /// <summary>"Assisted Driving" or "Summon", for the log.</summary>
        internal string Who = string.Empty;
        internal DriveProfile Profile;
        internal Vector3 Target;
        /// <summary>Park within this many metres of <see cref="Target"/>; 0 ends the drive on the road at the target.</summary>
        internal float ParkRadius;
        /// <summary>Nobody sits in the car who could talk it through a police checkpoint.</summary>
        internal bool Driverless;
        /// <summary>Called when the car starts into a parking spot.</summary>
        internal Action<ParkTarget> Parking;
        /// <summary>Called once at the end, whichever way the drive ended; not when the caller stopped it.</summary>
        internal Action<DriveEnd, string> Done;
    }

    /// <summary>
    /// Drives a car from where it stands to its destination and into a spot. The game's road AI only finds the route; from
    /// then on this is the one hand on wheel and pedals.
    ///
    /// Order of work, every frame: know where the car is on its way, collect every reason to be slower (the way itself,
    /// lights, people, traffic, police), take the strictest, and hand that to <see cref="CarControl"/>. Whatever the way
    /// ahead cannot solve - a tight start, something parked in the lane, the spot itself - becomes a
    /// <see cref="ManeuverPlan"/> worked out before the car moves.
    /// </summary>
    internal static class Driver
    {
        private static readonly Dictionary<IntPtr, Drive> Drives = new Dictionary<IntPtr, Drive>();
        private static readonly List<Drive> Ticking = new List<Drive>();

        /// <summary>The numbers <c>yesla trace</c> writes for each frame.</summary>
        internal struct TraceState { internal float Cte, Offset, PlanKmh, Ask, Learned; internal string State, Manoeuvre, Why; }

        internal static void Start(DriveOrder order)
        {
            if (order.Car == null) { Core.Log.Warning("[Driver] " + order.Who + " wants to drive without a car - nothing to do."); return; }
            order.Profile ??= DriveProfile.Standard;
            Stop(order.Car, "a new drive");
            var d = new Drive(order);
            Drives[order.Car.Pointer] = d;
            d.Begin();
        }

        /// <summary>Lets go of the car without calling back. Safe for a car that is not driven.</summary>
        internal static bool Stop(LandVehicle car, string why)
        {
            if (car == null || !Drives.TryGetValue(car.Pointer, out Drive d)) return false;
            Drives.Remove(car.Pointer);
            Core.Log.Msg("[Driver] " + d.Order.Who + " lets go of " + car.VehicleName + ": " + why + ".");
            d.Release();
            return true;
        }

        internal static Drive Of(LandVehicle car) => car != null && Drives.TryGetValue(car.Pointer, out Drive d) ? d : null;

        internal static void Remove(Drive d)
        {
            if (Drives.TryGetValue(d.Key, out Drive now) && now == d) Drives.Remove(d.Key);
        }

        internal static bool Current(Drive d) => Drives.TryGetValue(d.Key, out Drive now) && now == d;

        internal static void ChangeProfile(LandVehicle car, DriveProfile p)
        {
            Drive d = Of(car);
            if (d == null) { Core.Log.Warning("[Driver] profile change for a car that is not driven - nothing to change."); return; }
            d.ChangeProfile(p);
        }

        /// <summary>The whole way of a driven car as points on the road, or null. <paramref name="revision"/> changes with it.</summary>
        internal static List<Vector3> Route(LandVehicle car, out int revision)
        {
            Drive d = Of(car);
            revision = d?.Line != null ? d.Id * 10000 + d.Line.Revision : 0;
            return d?.Line?.Points;
        }

        /// <summary>The profile of the driven car whose road seeker is <paramref name="seeker"/>, or null.</summary>
        internal static DriveProfile ProfileForRoadSeeker(IntPtr seeker)
        {
            foreach (Drive d in Drives.Values)
            {
                var agent = d.Order.Car != null ? d.Order.Car.Agent : null;
                if (agent != null && agent.roadSeeker != null && agent.roadSeeker.Pointer == seeker) return d.Order.Profile;
            }
            return null;
        }

        /// <summary>
        /// Who a route from <paramref name="start"/> to <paramref name="end"/> is being searched for: a car that waits for
        /// its route, stands at the start and is headed for the end. Null for every other car.
        /// </summary>
        internal static string WhoseRoute(Vector3 start, Vector3 end)
        {
            foreach (Drive d in Drives.Values)
            {
                var agent = d.Order.Car != null ? d.Order.Car.Agent : null;
                if (agent == null || !d.WaitsForRoute) continue;
                if ((agent.frontOfVehiclePosition - start).sqrMagnitude > 10f * 10f) continue;
                if ((agent.TargetLocation - end).sqrMagnitude > 25f * 25f) continue;
                return d.Order.Who;
            }
            return null;
        }

        internal static string Describe(LandVehicle car) => Of(car)?.Describe() ?? string.Empty;

        internal static TraceState TraceOf(LandVehicle car) => Of(car)?.Trace() ?? new TraceState { State = "Off" };

        /// <summary>From OnFixedUpdate: pedals and speed, once for every physics step.</summary>
        internal static void FixedTick()
        {
            if (Drives.Count == 0) return;
            foreach (Drive d in Drives.Values)
            {
                try { d.Step(Time.fixedDeltaTime); }
                catch (Exception e)
                {
                    if (Time.unscaledTime < _stepLog) continue;
                    _stepLog = Time.unscaledTime + 5f;
                    Core.Log.Error("[Driver] " + d.Order.Who + " failed in a physics step: " + e);
                }
            }
        }

        private static float _stepLog;

        /// <summary>From OnLateUpdate, after the game's own controls have been written.</summary>
        internal static void LateTick()
        {
            if (Drives.Count == 0) return;
#if SNITCH
            using var __perf = Snitch.Api.Profiler.Sample("Yesla.Driver.Tick");
#endif
            Ticking.Clear();
            Ticking.AddRange(Drives.Values);
            foreach (Drive d in Ticking)
            {
                if (!Current(d)) continue;
                try { d.Tick(Time.deltaTime); }
                catch (Exception e)
                {
                    Core.Log.Error("[Driver] " + d.Order.Who + " failed: " + e);
                    d.Finish(DriveEnd.Stuck, "an error in the driver");
                }
            }
        }

        internal static void Reset()
        {
            Drives.Clear();
            GroundMap.Clear();
            DriveLine.ResetWorld();
            LaneWatch.ResetWorld();
        }
    }
}
