using System;
using HarmonyLib;
using Il2CppScheduleOne.Dialogue;
using Il2CppScheduleOne.NPCs.CharacterClasses;

namespace Yesla.Vehicle
{
    /// <summary>
    /// Puts the Yesla Model 3 on Jeremy's list at the dealership.
    ///
    /// The game builds the vehicle choices itself, one per entry in Jeremy's listings, on the VEHICLE_CHOICE page,
    /// resolves name and price from the prefab and buys through <c>Dealership.SpawnVehicle(code)</c>. A listing is all the
    /// Yesla needs. Patched on the salesman's own method: since 0.4.9 the base one is not called any more.
    /// </summary>
    [HarmonyPatch(typeof(DialogueHandler_VehicleSalesman), nameof(DialogueHandler_VehicleSalesman.ModifyChoiceList))]
    internal static class DealerListing
    {
        private static bool _reportedListing;

        private static void Prefix(DialogueHandler_VehicleSalesman __instance, string dialogueLabel)
        {
            try
            {
                if (dialogueLabel == "VEHICLE_CHOICE") EnsureListing(__instance.Salesman);
            }
            catch (Exception e) { Core.Log.Error("[Dealer] adding the Yesla Model 3 to Jeremy's list failed: " + e); }
        }

        private static void EnsureListing(Jeremy jeremy)
        {
            if (jeremy == null) { Core.Log.Error("[Dealer] the salesman handler has no Jeremy - the Yesla Model 3 cannot be priced."); return; }
            var listings = jeremy.Listings;
            for (int i = 0; i < listings.Count; i++)
                if (listings[i] != null && string.Equals(listings[i].vehicleCode, YeslaVehicleType.Code, StringComparison.OrdinalIgnoreCase)) return;

            listings.Add(new Jeremy.DealershipListing { vehicleCode = YeslaVehicleType.Code });
            if (!_reportedListing) Core.Log.Msg("[Dealer] added '" + YeslaVehicleType.Code + "' to Jeremy's listings (" + listings.Count + " cars).");
            _reportedListing = true;
        }
    }
}
