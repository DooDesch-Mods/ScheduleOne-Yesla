using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using DooDesch.Compat;
using Il2CppScheduleOne.Vehicles;
using Il2CppScheduleOne.Vehicles.AI;

namespace Yesla.Driving
{
    /// <summary>
    /// What the road AI's sensors see, on game 0.4.7 and 0.4.8 alike.
    ///
    /// 0.4.7: each <c>Sensor</c> sphere-casts ahead of itself three times a second and keeps the nearest
    /// <c>obstruction</c> and its distance; those fields are read by name. 0.4.8 emptied <c>Sensor</c> (the five sensor
    /// transforms stay on the agent) and moved obstacle detection into the agent's wheel sweeps. There the same cast
    /// runs from the sensor transforms on demand, with the wheel sweep's numbers: 0.2 m spheres, the layers
    /// Default/Player/NPC/Vehicle/VehicleObstacle, and a reach from 1.5 m at a standstill to 15 m at top speed
    /// (<c>VehicleAgent.GetObstacleDetectionRange</c>). A one-sided stop line seen from behind and a trigger that is no
    /// stop line are skipped, as the wheel sweep does.
    ///
    /// <c>VehicleAgent.GetWheelSweepCollision</c> gained a maxDistance parameter in 0.4.8 and is called by reflection
    /// with whichever shape the running game has.
    /// </summary>
    internal static class AgentSense
    {
        private const float CastRadius = 0.2f;
        private const float MinRange = 1.5f;
        private const float MaxRange = 15f;
        /// <summary>The rear sensors only answer "is something right behind": a reverse runs at a few km/h.</summary>
        private const float RearRange = 3f;
        private static readonly string[] SweepLayers = { "Default", "Player", "NPC", "Vehicle", "VehicleObstacle" };

        private static int _mask;
        private static MethodInfo _sweep;
        private static bool _sweepResolved;
        private static int _sweepFailures;
        private static readonly HashSet<IntPtr> _warnedNoSensors = new HashSet<IntPtr>();

        /// <summary>The nearest thing a front sensor sees, and its distance from that sensor. False when none.</summary>
        internal static bool Front(VehicleAgent agent, out Collider hit, out float distance)
        {
            hit = null; distance = float.MaxValue;
            if (agent == null) return false;
            Sensor[] front = { agent.sensor_FL, agent.sensor_FM, agent.sensor_FR };
            return GameCompat.Is048 ? CastNearest(agent, front, FrontRange(agent), out hit, out distance)
                                    : ReadNearest(front, out hit, out distance);
        }

        /// <summary>Distance to the nearest thing a rear sensor sees, float.MaxValue when none.</summary>
        internal static float RearDistance(VehicleAgent agent)
        {
            if (agent == null) return float.MaxValue;
            Sensor[] rear = { agent.sensor_RL, agent.sensor_RR };
            bool seen = GameCompat.Is048 ? CastNearest(agent, rear, RearRange, out _, out float d) : ReadNearest(rear, out _, out d);
            return seen ? d : float.MaxValue;
        }

        /// <summary>The layers the road AI treats as obstacles: the front sensor's mask on 0.4.7, the wheel sweep's on
        /// 0.4.8.</summary>
        internal static int ObstacleMask(VehicleAgent agent)
        {
            if (GameCompat.Is048) return Mask048;
            Sensor fm = agent != null ? agent.sensor_FM : null;
            if (fm != null && GameCompat.TryGet(fm, out LayerMask m, "checkMask")) return m.value;
            return Physics.DefaultRaycastLayers;
        }

        /// <summary>0.4.7 sensors check only while enabled, and a client's agent starts with them off. 0.4.8 has no
        /// switch; its sweeps run whenever the agent drives.</summary>
        internal static void EnableSensors(VehicleAgent agent)
        {
            if (GameCompat.Is048 || agent == null) return;
            var sensors = agent.sensors;
            if (sensors == null) { Core.Log.Warning("[AgentSense] the agent has no sensor list - its sensors stay as they are."); return; }
            int on = 0;
            for (int i = 0; i < sensors.Length; i++)
                if (sensors[i] != null && GameCompat.Set(sensors[i], true, "Enabled")) on++;
            if (on < sensors.Length) Core.Log.Warning("[AgentSense] enabled " + on + " of " + sensors.Length + " sensors.");
        }

        /// <summary>Every sensor that sees something, for the debug read-out.</summary>
        internal static string Describe(VehicleAgent agent)
        {
            if (agent == null) return string.Empty;
            var sb = new StringBuilder();
            Sensor[] all = { agent.sensor_FL, agent.sensor_FM, agent.sensor_FR, agent.sensor_RR, agent.sensor_RL };
            float frontRange = FrontRange(agent);
            for (int i = 0; i < all.Length; i++)
            {
                Sensor s = all[i];
                if (s == null) continue;
                Sensor[] one = { s };
                bool seen = GameCompat.Is048 ? CastNearest(agent, one, i < 3 ? frontRange : RearRange, out Collider c, out float d)
                                             : ReadNearest(one, out c, out d);
                if (!seen || c == null) continue;
                sb.Append(" | sensor ").Append(s.name).Append(" -> ").Append(c.name)
                  .Append(" (layer ").Append(LayerMask.LayerToName(c.gameObject.layer)).Append(") at ")
                  .Append(d.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)).Append(" m");
            }
            return sb.ToString();
        }

        /// <summary>
        /// The road AI's own sweep along the arc a wheel drives on <paramref name="steer"/> degrees of steering.
        /// False when it hits nothing or the method cannot be called (logged once).
        /// </summary>
        internal static bool WheelSweep(VehicleAgent agent, VehicleAgent.ESweepType sweep, float steer, out float distance, out RaycastHit hit)
        {
            distance = float.MaxValue; hit = default;
            if (agent == null) return false;
            if (!_sweepResolved)
            {
                _sweepResolved = true;
                _sweep = GameCompat.FindMethod(typeof(VehicleAgent), new[] { "GetWheelSweepCollision" }, -1, BindingFlags.Instance | BindingFlags.Public);
                if (_sweep == null) Core.Log.Error("[AgentSense] VehicleAgent.GetWheelSweepCollision not found - wheel sweep checks see nothing.");
            }
            if (_sweep == null) return false;
            // 0.4.7: (sweep, steerAngle, reverse, out hitDistance, out hit); 0.4.8 adds maxDistance (default unlimited).
            int n = _sweep.GetParameters().Length;
            object[] args = n >= 6 ? new object[] { sweep, steer, false, 0f, default(RaycastHit), float.MaxValue }
                                   : new object[] { sweep, steer, false, 0f, default(RaycastHit) };
            try
            {
                bool result = (bool)_sweep.Invoke(agent, args);
                distance = (float)args[3];
                hit = (RaycastHit)args[4];
                return result;
            }
            catch (Exception e)
            {
                // Called every tick while the car stands; the first failure is logged in full, the rest counted.
                if (_sweepFailures++ == 0) Core.Log.Error("[AgentSense] wheel sweep " + sweep + " failed: " + (e.InnerException ?? e));
                else if (_sweepFailures % 500 == 0) Core.Log.Error("[AgentSense] wheel sweep failed " + _sweepFailures + " times.");
                return false;
            }
        }

        private static float FrontRange(VehicleAgent agent)
        {
            LandVehicle car = agent.vehicle;
            if (car == null || car.TopSpeed <= 0f) return MaxRange;
            return Mathf.Lerp(MinRange, MaxRange, Mathf.Clamp01(car.Speed_Kmh / car.TopSpeed));
        }

        private static int Mask048
        {
            get
            {
                if (_mask == 0) _mask = LayerMask.GetMask(SweepLayers);
                return _mask;
            }
        }

        /// <summary>0.4.7: the nearest of the vanilla sensors' own results.</summary>
        private static bool ReadNearest(Sensor[] sensors, out Collider hit, out float distance)
        {
            hit = null; distance = float.MaxValue;
            foreach (Sensor s in sensors)
            {
                if (s == null) continue;
                Collider c = GameCompat.Get<Collider>(s, "obstruction");
                if (c == null) continue;
                float d = GameCompat.Get<float>(s, "obstructionDistance");
                if (hit == null || d < distance) { hit = c; distance = d; }
            }
            return hit != null;
        }

        /// <summary>0.4.8: a sphere cast forward from each sensor transform, the nearest hit by distance from the
        /// sensor to the hit point.</summary>
        private static bool CastNearest(VehicleAgent agent, Sensor[] sensors, float range, out Collider hit, out float distance)
        {
            hit = null; distance = float.MaxValue;
            LandVehicle car = agent.vehicle;
            Transform self = car != null ? car.transform : agent.transform;
            int mask = Mask048;
            bool any = false;
            foreach (Sensor s in sensors)
            {
                if (s == null) continue;
                any = true;
                Transform t = s.transform;
                Vector3 pos = t.position, fwd = t.forward;
                // Starts one radius back so a body right at the sensor is still met by the sphere, not inside it.
                var hits = Physics.SphereCastAll(pos - fwd * CastRadius, CastRadius, fwd, range + CastRadius, mask, QueryTriggerInteraction.Collide);
                for (int h = 0; h < hits.Length; h++)
                {
                    Collider c = hits[h].collider;
                    if (c == null) continue;
                    Transform ct = c.transform;
                    if (ct.IsChildOf(self) || (car != null && Footprint.Aboard(c, car))) continue;
                    VehicleObstacle obstacle = ct.GetComponentInParent<VehicleObstacle>();
                    if (obstacle != null)
                    {
                        if (!obstacle.twoSided && Vector3.Angle(-obstacle.transform.forward, fwd) > 90f) continue;
                    }
                    else if (c.isTrigger) continue;
                    bool inside = hits[h].distance <= 0f && hits[h].point == Vector3.zero;
                    float d = inside ? 0f : Vector3.Distance(pos, hits[h].point);
                    if (d < distance) { distance = d; hit = c; }
                }
            }
            if (!any && car != null && _warnedNoSensors.Add(car.Pointer))
                Core.Log.Warning("[AgentSense] " + car.name + " has no sensor transforms - nothing ahead or behind is seen by them.");
            return hit != null;
        }
    }
}
