#if DEBUG
using System;
using System.Globalization;
using System.IO;
using System.Text;
using HarmonyLib;
using Il2CppScheduleOne.Vehicles;
using UnityEngine;
using Yesla.Driving;

namespace Yesla.Debugging
{
    /// <summary>
    /// 'yesla trace start [label]' and 'yesla trace stop': writes one CSV row per frame of the car the player sits in
    /// to UserData/YeslaTrace/[label].csv, plus one "hit" row per collision. tests/drive_check.py turns the file into
    /// numbers: distance from the line, steering reversals, braking, jerk, stops, collisions, wheels on the pavement.
    /// </summary>
    internal static class DriveTrace
    {
        private const string Header =
            "t,dt,x,y,z,yaw,kmh,target,plan,throttle,steer,wheels,cte,offset,state,manoeuvre,why,walk,nearest,reduction,hit,hitms";

        private static readonly StringBuilder Rows = new StringBuilder();
        private static LandVehicle _car;
        private static string _label = string.Empty;
        private static float _start;
        private static int _count, _hits;

        internal static string Start(LandVehicle car, string label)
        {
            if (car == null) return "trace: not in a car";
            if (_car != null) Stop();
            _car = car;
            _label = label;
            _start = Time.time;
            _count = 0;
            _hits = 0;
            Rows.Clear();
            Rows.AppendLine(Header);
            return "trace: recording '" + label + "'";
        }

        internal static string Stop()
        {
            if (_car == null && _count == 0) return "trace: nothing recorded";
            string dir = Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "YeslaTrace");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, _label + ".csv");
            File.WriteAllText(file, Rows.ToString());
            string said = "trace: wrote " + _count + " rows and " + _hits + " hits to " + file;
            _car = null;
            _count = 0;
            return said;
        }

        /// <summary>Runs last in LateUpdate, when throttle and steering of this frame are final.</summary>
        internal static void LateTick()
        {
            if (_car == null) return;
            if (_car.gameObject == null) { Core.Log.Warning("[Trace] the car is gone - " + Stop()); return; }
            Row(string.Empty, 0f);
        }

        private static void Row(string hit, float hitSpeed)
        {
            LandVehicle car = _car;
            Vector3 p = car.transform.position;
            PathFollower.TraceState s = PathFollower.TraceOf(car);
            bool parking = Autopilot.State == DriveState.Parking;
            var agent = car.Agent;
            float reduction = agent != null && agent.AutoDriving && agent.speedReductionTracker != null ? agent.speedReductionTracker.GetLowestValue() : 1f;
            Cell(Time.time - _start); Cell(Time.deltaTime); Cell(p.x); Cell(p.y); Cell(p.z);
            Cell(car.transform.eulerAngles.y); Cell(car.Speed_Kmh);
            Cell(agent != null && agent.AutoDriving ? agent.targetSpeed : 0f); Cell(s.PlanKmh);
            Cell(car.throttleOverride); Cell(car.steerOverride); Cell(car.CurrentSteerAngle);
            Cell(s.Cte); Cell(s.Offset);
            Text(Autopilot.State.ToString()); Text(parking ? Parking.PhaseName : s.Manoeuvre); Text(s.Why);
            Cell(WheelsOnWalk(car)); Cell(NearestCar(car, p)); Cell(reduction);
            Text(hit);
            Rows.Append(hitSpeed.ToString("F2", CultureInfo.InvariantCulture)).Append('\n');
            _count++;
        }

        private static void Cell(float v) => Rows.Append(v.ToString("F3", CultureInfo.InvariantCulture)).Append(',');

        private static void Text(string s) => Rows.Append((s ?? string.Empty).Replace(',', ';').Replace('\n', ' ')).Append(',');

        /// <summary>How many of the four wheels stand on something called a sidewalk.</summary>
        private static int WheelsOnWalk(LandVehicle car)
        {
            int on = 0;
            foreach (Wheel w in car.wheels)
            {
                if (w == null || w.wheelCollider == null) continue;
                // WheelCollider.GetGroundHit takes the game down on IL2CPP, so the ground is looked up with a ray.
                foreach (RaycastHit hit in Physics.RaycastAll(w.wheelCollider.transform.position, Vector3.down, 1.2f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                {
                    if (hit.collider == null || hit.collider.name.IndexOf("sidewalk", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    on++;
                    break;
                }
            }
            return on;
        }

        private static float NearestCar(LandVehicle car, Vector3 p)
        {
            var all = NetworkSingleton<VehicleManager>.InstanceExists ? NetworkSingleton<VehicleManager>.Instance.AllVehicles : null;
            float best = 999f;
            for (int i = 0; all != null && i < all.Count; i++)
            {
                LandVehicle v = all[i];
                if (v == null || v.Pointer == car.Pointer) continue;
                best = Mathf.Min(best, Vector3.Distance(v.transform.position, p));
            }
            return best;
        }

        [HarmonyPatch(typeof(LandVehicle), nameof(LandVehicle.OnCollisionEnter))]
        private static class Hits
        {
            private static void Postfix(LandVehicle __instance, Collision collision)
            {
                if (_car == null || __instance == null || collision == null || __instance.Pointer != _car.Pointer) return;
                try
                {
                    Collider c = collision.collider;
                    Transform up = c != null ? c.transform.parent : null;
                    string what = (up != null ? up.name + "/" : "") + (c != null ? c.name : "?");
                    _hits++;
                    Row(what, collision.relativeVelocity.magnitude);
                }
                catch (Exception e) { Core.Log.Error("[Trace] collision row failed: " + e.Message); }
            }
        }
    }
}
#endif
