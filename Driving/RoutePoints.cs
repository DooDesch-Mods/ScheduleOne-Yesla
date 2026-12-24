using System;
using HarmonyLib;
using Il2CppScheduleOne.Math;

namespace Yesla.Driving
{
    /// <summary>
    /// Hands the route's own points to a car the driver steers. The game lays a smooth curve over them that cuts corners
    /// by several metres, across the pavement on a right turn and the oncoming lane on a left one; the points themselves
    /// sit on the lane, and <see cref="DriveLine"/> makes the way from them. Every other car keeps the game's curve.
    /// </summary>
    [HarmonyPatch(typeof(PathSmoothingUtility), nameof(PathSmoothingUtility.CalculateSmoothedPath))]
    internal static class RoutePoints
    {
        private static bool Prefix(Il2CppSystem.Collections.Generic.List<Vector3> controlPoints, ref PathSmoothingUtility.SmoothedPath __result)
        {
            try
            {
                if (controlPoints == null || controlPoints.Count < 2) return true;
                string who = Driver.WhoseRoute(controlPoints[0], controlPoints[controlPoints.Count - 1]);
                if (who == null) return true;
                var path = new PathSmoothingUtility.SmoothedPath();
                for (int i = 0; i < controlPoints.Count; i++) path.vectorPath.Add(controlPoints[i]);
                __result = path;
                Core.Log.Msg("[Route] " + who + ": " + controlPoints.Count + " route points.");
                return false;
            }
            catch (Exception e)
            {
                Core.Log.Error("[Route] could not take the route's points, the game's curve is used: " + e);
                return true;
            }
        }
    }
}
