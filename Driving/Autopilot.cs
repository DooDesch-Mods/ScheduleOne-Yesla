using System;
using DooDesch.Localization;
using Il2CppScheduleOne;
using Il2CppScheduleOne.Vehicles;
using Yesla.Config;

namespace Yesla.Driving
{
    internal enum DriveState { Off, Ready, Driving, Parking, Arrived, Aborted }

    /// <summary>
    /// Yesla Assisted Driving for the local player: a destination, an engage key, and <see cref="Driver"/> at the wheel.
    /// Runs on whichever machine the driver sits at.
    ///
    /// Taking over is instant and needs no key: steering, throttle, brake or handbrake input, leaving the seat, or
    /// the driver giving up all hand the car back.
    ///
    /// At the destination the car parks itself: in a free spot of a parking lot nearby, or at the kerb when there is none.
    /// </summary>
    internal static class Autopilot
    {
        internal static DriveState State { get; private set; } = DriveState.Off;
        internal static Vector3? Destination { get; private set; }
        internal static string DestinationLabel { get; private set; } = string.Empty;
        internal static string LastReason { get; private set; } = string.Empty;

        private static LandVehicle _car;

        /// <summary>Driving towards the destination, or parking there.</summary>
        internal static bool Active => State == DriveState.Driving || State == DriveState.Parking;

        /// <summary>The spot the car parks in or drives to, for the visualisation; null without one.</summary>
        internal static ParkTarget PlannedSpot => Driver.Of(DrivenCar)?.Spot;

        /// <summary>The car Assisted Driving is steering right now, or null.</summary>
        internal static LandVehicle DrivenCar => Active ? _car : null;
        /// <summary>A parking spot counts as at the destination within this many metres.</summary>
        private const float ParkRadius = 60f;

        /// <summary>Input above this on any axis counts as the driver taking over.</summary>
        private const float TakeoverThreshold = 0.5f;

        /// <summary>VehicleAgent.Navigate's own limit before it teleports a car onto the road graph.</summary>
        internal const float MaxDistanceFromRoad = 6f;

        internal static void SetDestination(Vector3 position, string label)
        {
            Destination = position;
            DestinationLabel = string.IsNullOrEmpty(label) ? Phone.Places.NameAt(position) : label;
            if (Active && _car != null)
            {
                Core.Log.Msg("[Autopilot] new destination while driving, rerouting to " + DestinationLabel);
                Drive drive = Driver.Of(_car);
                if (drive == null) { Disengage("nobody at the wheel"); return; }
                SetState(DriveState.Driving, "rerouting to " + DestinationLabel);
                drive.Redirect(position, true);
                return;
            }
            SetState(DriveState.Ready, "destination " + DestinationLabel);
        }

        internal static void ClearDestination()
        {
            if (Active) Disengage("destination cleared");
            Destination = null;
            DestinationLabel = string.Empty;
            SetState(DriveState.Off, "destination cleared");
        }

        /// <summary>The car the local player is sitting in, or null.</summary>
        internal static LandVehicle CurrentCar()
        {
            Player local = Player.Local;
            if (local == null || local.CurrentVehicle == null) return null;
            return local.CurrentVehicle.GetComponent<LandVehicle>();
        }

        internal static bool Engage(out string why)
        {
            LandVehicle car = CurrentCar();
            if (car == null) { why = "not in a car"; Core.Log.Msg("[Autopilot] engage refused: " + why); return false; }
            if (!Phone.YeslaApp.IsYesla(car)) { why = "not a Yesla"; Core.Log.Msg("[Autopilot] engage refused: " + why + " (" + car.VehicleCode + ")"); return false; }
            if (!Vehicle.Fleet.IsMine(car)) { why = "not your Yesla"; Core.Log.Msg("[Autopilot] engage refused: " + why + " (" + Vehicle.Fleet.Describe(car) + ")"); return false; }
            if (!car.LocalPlayerIsDriver) { why = "not in the driver seat"; Core.Log.Msg("[Autopilot] engage refused: " + why); return false; }
            if (Destination == null) { why = "no destination"; Core.Log.Msg("[Autopilot] engage refused: " + why); return false; }
            if (car.Agent == null) { why = "this car has no road AI"; Core.Log.Warning("[Autopilot] engage refused: " + why); return false; }

            // The road AI only starts within 6 m of its graph; vanilla would teleport the car there, we refuse.
            float fromRoad = car.Agent.GetDistanceFromVehicleGraph();
            if (fromRoad > MaxDistanceFromRoad)
            {
                why = "too far from the road";
                Core.Log.Msg("[Autopilot] engage refused: " + why + " (" + fromRoad.ToString("F0") + " m)");
                return false;
            }

            _car = car;
            SetState(DriveState.Driving, "engaged towards " + DestinationLabel);
            Driver.Start(new DriveOrder
            {
                Car = car, Who = "Assisted Driving", Profile = DriveProfile.Current, Target = Destination.Value, ParkRadius = ParkRadius,
                Parking = spot => SetState(DriveState.Parking, "parking in " + spot.Label), Done = OnDone,
            });
            why = Active ? string.Empty : LastReason;
            return Active;
        }

        private static void OnDone(DriveEnd end, string why)
        {
            if (!Active) { Core.Log.Msg("[Autopilot] the drive ended (" + end + ") after Assisted Driving did."); return; }
            DriveState was = State;
            _car = null;
            switch (end)
            {
                case DriveEnd.Parked: SetState(DriveState.Arrived, "parked at a parking spot at " + DestinationLabel, was); break;
                case DriveEnd.AtKerb: SetState(DriveState.Arrived, "parked at the kerb at " + DestinationLabel, was); break;
                case DriveEnd.Arrived: SetState(DriveState.Arrived, "arrived at " + DestinationLabel, was); break;
                case DriveEnd.NoRoute: SetState(DriveState.Aborted, "no route to " + DestinationLabel, was); Tell("No route there."); break;
                default: SetState(DriveState.Aborted, why, was); Tell("Your car got stuck."); break;
            }
        }

        /// <param name="text">English; shown in the player's language.</param>
        private static void Tell(string text) => Phone.YeslaApp.Notify(L10n.T("Assisted Driving"), L10n.T(text), 4f);

        internal static void Disengage(string reason)
        {
            if (!Active) return;
            DriveState was = State;
            LandVehicle car = _car;
            _car = null;
            if (car == null) Core.Log.Warning("[Autopilot] disengaged with no car - nothing to let go of.");
            else Driver.Stop(car, reason);
            SetState(DriveState.Aborted, reason, was);
        }

        /// <summary>Called from OnUpdate: engage key and leaving the seat.</summary>
        internal static void Tick()
        {
#if SNITCH
            using var __perf = Snitch.Api.Profiler.Sample("Yesla.Autopilot.Tick");
#endif
            if (Active)
            {
                if (_car == null) { Disengage("the car is gone"); return; }
                LandVehicle current = CurrentCar();
                if (current == null) { Disengage("left the car"); return; }
                if (current.Pointer != _car.Pointer) { Disengage("sitting in another car (" + current.VehicleName + ")"); return; }
                if (!current.LocalPlayerIsDriver) { Disengage("left the driver seat"); return; }
            }

            if (GameInput.IsTyping || PhoneOpen()) return;
            if (!Input.GetKeyDown(Preferences.EngageKey)) return;
            if (Active) { Disengage("engage key pressed"); return; }
            if (Engage(out string why)) return;
            Core.Log.Msg("[Autopilot] cannot engage: " + why);
            // Nobody at the wheel of another car asked for Assisted Driving; the key may belong to something else there.
            if (why != "not in a car" && why != "not a Yesla") Tell(Phone.YeslaApp.Sentence(why));
        }

        /// <summary>
        /// Called from OnLateUpdate. The player's input is still read while the agent drives - the car just ignores
        /// it - so any deliberate input counts as taking over. With the phone open the car ignores the driving keys
        /// in vanilla too, so they do not take over then.
        /// </summary>
        internal static void LateTick()
        {
#if SNITCH
            using var __perf = Snitch.Api.Profiler.Sample("Yesla.Autopilot.LateTick");
#endif
            if (!Active || _car == null) return;
            if (PhoneOpen())
            {
                if (!_phoneWasOpen) Core.Log.Msg("[Autopilot] phone open - driving keys do not take over until it closes.");
                _phoneWasOpen = true;
                return;
            }
            if (_phoneWasOpen) { _phoneWasOpen = false; Core.Log.Msg("[Autopilot] phone closed - driving keys take over again."); }
            Vector2 motion = GameInput.MotionAxis;
            if (Mathf.Abs(motion.x) > TakeoverThreshold) { Disengage("steering input"); return; }
            if (Mathf.Abs(GameInput.VehicleDriveAxis) > TakeoverThreshold) { Disengage("throttle or brake input"); return; }
            if (GameInput.GetButton(GameInput.ButtonCode.VehicleHandbrake)) { Disengage("handbrake"); return; }
        }

        private static bool _phoneWasOpen;

        private static bool PhoneOpen()
        {
            return PlayerSingleton<Il2CppScheduleOne.UI.Phone.Phone>.InstanceExists
                && PlayerSingleton<Il2CppScheduleOne.UI.Phone.Phone>.Instance.IsOpen;
        }

        internal static string Describe()
        {
            string car = _car != null ? _car.VehicleName : (CurrentCar()?.VehicleName ?? "none");
            string speed = _car != null ? _car.Speed_Kmh.ToString("F0") + " km/h" : "-";
            return "state=" + State + " car=" + car + " speed=" + speed + " dest=" + (DestinationLabel.Length > 0 ? DestinationLabel : "none")
                 + " last=" + (LastReason.Length > 0 ? LastReason : "-") + (Active ? " driver=[" + Driver.Describe(_car) + "]" : "");
        }

        /// <param name="from">The state to log as the previous one, when it has already been cleared.</param>
        private static void SetState(DriveState next, string reason, DriveState? from = null)
        {
            LastReason = reason;
            DriveState was = from ?? State;
            if (was == next) { Core.Log.Msg("[Autopilot] " + next + " (" + reason + ")"); State = next; return; }
            Core.Log.Msg("[Autopilot] " + was + " -> " + next + " (" + reason + ")");
            State = next;
            // The centre screen's chimes: rising when Assisted Driving takes over, falling when it hands back.
            bool wasOn = was == DriveState.Driving || was == DriveState.Parking;
            bool isOn = next == DriveState.Driving || next == DriveState.Parking;
            if (wasOn != isOn && Vehicle.Clips.PlayCabin(isOn ? "chime_on" : "chime_off", 0.6f))
                Core.Log.Msg("[Autopilot] " + (isOn ? "engage" : "disengage") + " chime.");
        }

        internal static void Reset()
        {
            if (Active) Driver.Stop(_car, "the world is going away");
            State = DriveState.Off;
            Destination = null;
            DestinationLabel = string.Empty;
            LastReason = string.Empty;
            _car = null;
        }
    }
}
