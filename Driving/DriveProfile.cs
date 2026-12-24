using System;

namespace Yesla.Driving
{
    /// <summary>
    /// How hard Assisted Driving and Summon drive: speed, how fast a bend is taken, how hard the car brakes, and how
    /// long it waits behind something. The player picks one on the phone; it is stored per player.
    /// </summary>
    internal sealed class DriveProfile
    {
        internal string Id;
        internal string Label;

        /// <summary>Speed limit multiplier; ignored when <see cref="NoLimit"/> is set.</summary>
        internal float LimitFactor = 1f;
        /// <summary>No speed limit at all: as fast as the car, the bends and the traffic ahead allow.</summary>
        internal bool NoLimit;
        /// <summary>Highest speed in km/h the planner asks for, for a car with no limit.</summary>
        internal float MaxKmh = 200f;

        /// <summary>Sideways acceleration in m/s² a bend may need: v = sqrt(a * r).</summary>
        internal float LateralAccel;
        /// <summary>Deceleration in m/s² the planner brakes with ahead of a bend, an obstacle or the destination.</summary>
        internal float BrakeDecel;
        /// <summary>Strongest acceleration in m/s², and how fast braking and accelerating may build up, in m/s³.</summary>
        internal float Accel, Jerk;
        /// <summary>Metres kept to a standing car ahead, and to a red light's line.</summary>
        internal float StopGap;
        /// <summary>Room kept between the body and the kerb on the road, in metres.</summary>
        internal float KerbGap;

        /// <summary>Red lights are driven through when nobody is near the junction.</summary>
        internal bool RunsRed;

        /// <summary>Seconds behind a standing car or a thing before the car goes round it, and behind a car in traffic.</summary>
        internal float WaitBehindParked, WaitBehindTraffic;
        /// <summary>Somebody in the way: seconds until the horn, until the car goes round them, and how fast it does.</summary>
        internal float PersonHorn, PersonWait, PersonKmh;

        /// <summary>Speed of a manoeuvre forwards and backwards.</summary>
        internal float ManoeuvreKmh, ReverseKmh;
        /// <summary>Parking that takes longer than this ends in a simpler spot.</summary>
        internal float ParkSeconds;

        internal static readonly DriveProfile Chill = new DriveProfile
        {
            Id = "chill", Label = "Chill",
            LateralAccel = 2.0f, BrakeDecel = 2.0f, Accel = 1.6f, Jerk = 2.5f, StopGap = 4f, KerbGap = 0.3f,
            WaitBehindParked = 4f, WaitBehindTraffic = 25f,
            PersonHorn = 4f, PersonWait = 10f, PersonKmh = 5f,
            ManoeuvreKmh = 8f, ReverseKmh = 5f, ParkSeconds = 30f,
        };

        internal static readonly DriveProfile Standard = new DriveProfile
        {
            Id = "standard", Label = "Standard",
            LateralAccel = 2.8f, BrakeDecel = 2.6f, Accel = 2.4f, Jerk = 5f, StopGap = 3.5f, KerbGap = 0.25f,
            WaitBehindParked = 2f, WaitBehindTraffic = 25f,
            PersonHorn = 3f, PersonWait = 10f, PersonKmh = 5f,
            ManoeuvreKmh = 9f, ReverseKmh = 6f, ParkSeconds = 20f,
        };

        internal static readonly DriveProfile MadMax = new DriveProfile
        {
            Id = "madmax", Label = "Mad Max",
            NoLimit = true, MaxKmh = 200f,
            LateralAccel = 4.2f, BrakeDecel = 4.0f, Accel = 4.5f, Jerk = 14f, StopGap = 2.5f, KerbGap = 0.15f,
            RunsRed = true,
            WaitBehindParked = 0.5f, WaitBehindTraffic = 5f,
            PersonHorn = 0.5f, PersonWait = 3f, PersonKmh = 12f,
            ManoeuvreKmh = 13f, ReverseKmh = 9f, ParkSeconds = 12f,
        };

        internal static readonly DriveProfile[] All = { Chill, Standard, MadMax };

        /// <summary>The profile with this id, or null.</summary>
        internal static DriveProfile Find(string id)
        {
            foreach (DriveProfile p in All)
                if (string.Equals(p.Id, id?.Trim(), StringComparison.OrdinalIgnoreCase)) return p;
            return null;
        }

        /// <summary>The local player's profile, from the preferences.</summary>
        internal static DriveProfile Current => Find(Config.Preferences.DriveProfileId) ?? Standard;

        /// <summary>Stores <paramref name="id"/> as the local player's profile. Returns the profile, or null when the
        /// id is unknown.</summary>
        internal static DriveProfile Select(string id)
        {
            DriveProfile p = Find(id);
            if (p == null) { Core.Log.Warning("[Profile] unknown drive profile '" + id + "' - keeping " + Current.Label + "."); return null; }
            Config.Preferences.DriveProfileId = p.Id;
            Core.Log.Msg("[Profile] drive profile set to " + p.Label + ".");
            // A drive in progress switches at once; the route it is on stays.
            if (Autopilot.DrivenCar != null) Driver.ChangeProfile(Autopilot.DrivenCar, p);
            return p;
        }
    }
}
