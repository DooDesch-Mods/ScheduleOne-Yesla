using Il2CppScheduleOne.Police;
using Il2CppScheduleOne.Vehicles;

namespace Yesla.Driving
{
    /// <summary>
    /// Whether an officer wants to search somebody in the car. Chassis turns such a search into a traffic stop: the driver
    /// has ten seconds to stand still, and rolling on for more than a few metres afterwards counts as fleeing.
    /// </summary>
    internal static class PoliceStop
    {
        internal static bool Wants(LandVehicle car, out string who)
        {
            who = string.Empty;
            if (!car.IsOccupied) return false;
            var officers = PoliceOfficer.Officers;
            for (int i = 0; officers != null && i < officers.Count; i++)
            {
                PoliceOfficer o = officers[i];
                if (o == null || o.BodySearchBehaviour == null || !o.BodySearchBehaviour.Active) continue;
                Player target = o.BodySearchBehaviour.TargetPlayer;
                if (target == null || target.CurrentVehicle == null || target.CurrentVehicle.gameObject != car.gameObject) continue;
                who = o.FirstName;
                return true;
            }
            return false;
        }
    }
}
