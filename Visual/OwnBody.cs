using System.Collections.Generic;
using Il2CppScheduleOne.Vehicles;

namespace Yesla.Visual
{
    /// <summary>
    /// Chassis shows the local player's own body without its head in first person. Looking ahead that is a pair of arms on
    /// the wheel; looking back over the shoulder it is the open neck. The body is not drawn while the view points that way.
    /// </summary>
    internal static class OwnBody
    {
        private const float HideFrom = 80f, ShowFrom = 70f;   // degrees between the view and the car's nose

        private static readonly List<Renderer> Hidden = new List<Renderer>();

        internal static void Show(LandVehicle car, bool firstPerson)
        {
            Camera eye = firstPerson && car != null ? Camera.main : null;
            float away = 0f;
            if (eye != null)
            {
                Vector3 look = car.transform.InverseTransformDirection(eye.transform.forward);
                away = Mathf.Abs(Mathf.Atan2(look.x, look.z)) * Mathf.Rad2Deg;
            }
            if (away < ShowFrom) { Reset(); return; }
            if (away < HideFrom || Hidden.Count > 0) return;
            var avatar = Player.Local != null ? Player.Local.Avatar : null;
            if (avatar == null) return;
            foreach (Renderer r in avatar.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || r.forceRenderingOff) continue;
                r.forceRenderingOff = true;
                Hidden.Add(r);
            }
        }

        internal static void Reset()
        {
            foreach (Renderer r in Hidden) if (r != null) r.forceRenderingOff = false;
            Hidden.Clear();
        }
    }
}
