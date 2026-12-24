#if DEBUG
using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using Il2CppFishNet;
using Il2CppScheduleOne;
using Il2CppScheduleOne.Vehicles;
using Il2CppScheduleOne.Vehicles.AI;
using Yesla.Driving;

namespace Yesla.Debugging
{
    /// <summary>
    /// DEBUG-only dev console commands under one word: <c>yesla &lt;subcommand&gt;</c>. Console, not hotkeys, so every
    /// check can be scripted through the bridge. The engage key is a player function and lives in Autopilot.
    ///
    /// Both Console.SubmitCommand overloads are patched (string + List&lt;string&gt;): depending on the caller either
    /// one fires, and dispatch dedupes per frame and signature so a command never runs twice.
    /// </summary>
    internal static class DebugConsolePatch
    {
        internal const string Word = "yesla";

        internal const string Usage =
            "yesla help, yesla state, yesla probe, yesla props, yesla go prop motel, yesla go 0 1 0, " +
            "yesla diag, yesla agentdebug on, yesla engage, yesla stop, yesla clear, yesla spawn hounddog 8, yesla enter, yesla tograph";

        private static readonly List<string> _pending = new List<string>();
        private static UnityEngine.GameObject _overhead;

        internal static bool TryHandle(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return false;
            return Dispatch(raw.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries));
        }

        internal static bool TryHandle(Il2CppSystem.Collections.Generic.List<string> args)
        {
            if (args == null || args.Count == 0) return false;
            string[] parts = new string[args.Count];
            for (int i = 0; i < args.Count; i++) parts[i] = args[i];
            return Dispatch(parts);
        }

        private static int _lastFrame = -1;
        private static string _lastSig = "";

        private static bool Dispatch(string[] parts)
        {
            if (parts.Length == 0) return false;
            if (!string.Equals(parts[0], Word, StringComparison.OrdinalIgnoreCase)) return false;

            string sig = string.Join(" ", parts);
            int frame = Time.frameCount;
            if (frame == _lastFrame && sig == _lastSig) return true;
            _lastFrame = frame; _lastSig = sig;

            string sub = parts.Length > 1 ? parts[1].ToLower() : "help";
            try
            {
                switch (sub)
                {
                    case "help":
                        Say("state              - assisted driving state, car, speed, destination");
                        Say("probe              - host/client, seat, road graph distance, agent wiring");
                        Say("props              - every property with its code and position");
                        Say("go prop <name>     - destination = a property (code or part of its name)");
                        Say("go <x> <y> <z>     - destination = a world position");
                        Say("engage / stop      - start or stop assisted driving (same as the key)");
                        Say("steer <x>          - set the steering axis like a key press (0 releases it)");
                        Say("throttle <y>       - set the throttle axis the same way (-1 reverses, 0 releases it)");
                        Say("revlight on|off [i range angle tilt] - switch and tune the reverse ground light while standing");
                        Say("viz [hud|full|off|lights] - driving visualisation view (same as the visualisation key); lights lists nearby traffic lights");
                        Say("viz save [path]    - write the current visualisation picture to a PNG");
                        Say("vizprobe           - road links, layers, shaders and cameras the visualisation uses");
                        Say("cabin <i> [range] [x y z] - tune the first-person cabin light live");
                        Say("clear              - forget the destination");
                        Say("spawn [code] [m] [yaw] - spawn a player-owned car ahead (default hounddog, 8 m, yaw 0)");
                        Say("enter              - get into the nearest owned car within 10 m");
                        Say("use                - hover and interact with the nearest owned car, like the E key");
                        Say("tp <x> <y> <z>     - move the local player (works on a client too)");
                        Say("clean              - remove every Yesla but the one you sit in (host)");
                        Say("feel <x> <z> <dx> <dz> - what the lane line finds for kerbs and posts at a point");
                        Say("tograph            - put the car onto the nearest road (vanilla teleporter)");
                        Say("diag               - road AI internals: target speed, throttle, sensors, path");
                        Say("path [from] [n]    - the planned path points (x,z) with sharp turns marked");
                        Say("agentdebug [off]   - vanilla agent debug logging (obstacles, speed multipliers)");
                        Say("fleet              - Yesla owners, lock, sentry and running summons");
                        Say("summon / honk / lock / sentry - the phone controls, on the nearest own Yesla");
                        Say("sound [play <clip>] - pedestrian warning per Yesla, or play horn/chirp/pws/tone_engage/tone_arrive/tone_handback");
                        Say("sharp [post on|off | aa none|fxaa|smaa | bias <n>] - why the phone looks soft");
                        Say("glass [cast|receive on|off] - the window materials and their shadows");
                        Say("goto [x y z]       - Go to target: the empty car drives to the destination and parks");
                        Say("overhead [h|front|rear|off] - a camera above the car, beside its nose or behind its tail");
                        Say("claim [code]       - host: give the nearest Yesla to a player code (default: me)");
                        Say("profile [chill|standard|madmax] - show or set the drive profile (same as the phone)");
                        Say("zones              - every speed zone with its speed and size");
                        Say("accel / phone [close] - full-throttle run with a speed trace / open the phone the way its key does");
                        Say("jitter [seconds] - frame times, physics steps and position jumps of the car you sit in");
                        Say("trace start [label] | stop - record the drive to UserData/YeslaTrace as CSV");
                        Say("place <x> <y> <z> <yaw> - put the car you sit in there, at rest");
                        Say("put <code> <metres> [side] | off - spawn a standing car that far down the route");
                        Say("person <metres> [side] | off - stand the nearest person that far down the route");
                        Say("say <topic> [number] | check - the car says that line, or measures all lines in this language");
                        Say("lang [code|auto] - show or set the language of the DooDesch mods for this session");
                        Say("frames [count] - saves that many consecutive frames to UserData/YeslaFrames");
                        break;

                    case "state":
                        Say(Autopilot.Describe());
                        break;

                    case "probe":
                        Say(Probe());
                        break;

                    case "diag":
                        Say(Diag());
                        break;

                    case "cars":
                    {
                        // Every car this peer knows of; on the host, a client-driven Yesla shows up moving here.
                        var all = NetworkSingleton<VehicleManager>.Instance?.AllVehicles;
                        if (all == null) { Say("cars: no VehicleManager"); break; }
                        int shown = 0;
                        for (int i = 0; i < all.Count; i++)
                        {
                            var v = all[i];
                            if (v == null || !v.IsPlayerOwned) continue;
                            shown++;
                            Say("car " + v.VehicleCode + " at " + v.transform.position.ToString("F1") + " " + v.Speed_Kmh.ToString("F0") + " km/h owner="
                                + v.OwnerId + " occupied=" + v.IsOccupied + " autoDriving=" + (v.Agent != null && v.Agent.AutoDriving));
                        }
                        Say("cars: " + shown + " player-owned of " + all.Count);
                        break;
                    }

                    case "fleet":
                        Say(Vehicle.Fleet.Describe());
                        Say(Summon.Describe());
                        break;

                    case "summon":
                    {
                        var car = Phone.YeslaApp.MyCar();
                        SummonState ss = car != null ? Summon.StatusOf(car).state : SummonState.Off;
                        bool coming = ss == SummonState.Coming || ss == SummonState.Going;
                        string refused = coming ? Summon.Cancel(car) : Summon.Request(car);
                        Say(refused ?? (coming ? "summon: asked to stop" : "summon: asked to come"));
                        break;
                    }

                    case "goto":
                    {
                        // Go to target from the console: 'goto' sends the car to the destination already set,
                        // 'goto <x> <y> <z>' sets one first.
                        if (parts.Length >= 5
                            && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float gx)
                            && float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float gy)
                            && float.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float gz))
                            Autopilot.SetDestination(new Vector3(gx, gy, gz), "Console pin");
                        if (Autopilot.Destination == null) { Say("goto: no destination - 'yesla goto <x> <y> <z>'"); break; }
                        Say(Summon.SendTo(Phone.YeslaApp.MyCar(), Autopilot.Destination.Value, Autopilot.DestinationLabel) ?? "goto: sent to " + Autopilot.DestinationLabel + " at " + Autopilot.Destination.Value.ToString("F0"));
                        break;
                    }

                    case "say":
                    {
                        // say <topic> [number]       - the car says that line now; 'say check' measures all of them
                        if (parts.Length < 3) { Say("say: <topic> [number] or check"); break; }
                        int pick = parts.Length > 3 && int.TryParse(parts[3], out int n) ? n : 0;
                        Say("say: " + (parts[2] == "check" ? Banter.CheckFit() : Banter.Preview(parts[2], pick)));
                        break;
                    }

                    case "honk":
                        Say(Net.Remote.Honk(Phone.YeslaApp.MyCar()) ?? "honk: sent");
                        break;

                    case "lock":
                        Say(Net.Remote.ToggleLock(Phone.YeslaApp.MyCar()) ?? "lock: toggle sent");
                        break;

                    case "sentry":
                        Say(Net.Remote.ToggleSentry(Phone.YeslaApp.MyCar()) ?? "sentry: toggle sent");
                        break;

                    case "sound":
                        if (parts.Length > 3 && parts[2] == "play") { Say("sound: " + parts[3] + (Vehicle.Clips.PlayCabin(parts[3], 0.6f) ? " played" : " could not play")); break; }
                        if (parts.Length > 3 && parts[2] == "master" && float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float master))
                        {
                            // The game's own setter, as the settings screen calls it.
                            Il2CppScheduleOne.DevUtilities.Singleton<Il2CppScheduleOne.Audio.AudioManager>.Instance.SetMasterVolume(master);
                        }
                        Say("sound: game volume (master x effects) " + Vehicle.Clips.Volume().ToString("F2", CultureInfo.InvariantCulture));
                        Say("sound: " + Vehicle.Pws.Describe());
                        break;

                    case "claim":
                    {
                        string code = parts.Length > 2 ? parts[2] : Vehicle.Fleet.MyCode();
                        Player me = Player.Local;
                        LandVehicle best = null;
                        float bestDist = float.MaxValue;
                        var all = NetworkSingleton<VehicleManager>.Instance?.AllVehicles;
                        if (all == null || me == null) { Say("claim: no VehicleManager or player"); break; }
                        for (int i = 0; i < all.Count; i++)
                        {
                            var v = all[i];
                            if (v == null || !Phone.YeslaApp.IsYesla(v)) continue;
                            float d = Vector3.Distance(v.transform.position, me.transform.position);
                            if (d < bestDist) { bestDist = d; best = v; }
                        }
                        if (best == null) { Say("claim: no Yesla in the world"); break; }
                        if (!Chassis.Api.ChassisApi.SetOwner(best, code)) { Say("claim: refused, see the [Fleet] line in the log (host only)"); break; }
                        Say("claim: " + Vehicle.Fleet.Describe(best));
                        break;
                    }

                    case "dealer":
                        DealerProbe.Run(parts);
                        break;

                    case "dump":
                        PrefabDump.Dump(parts.Length > 2 ? parts[2] : "hounddog");
                        Say("dump written to the log");
                        break;

                    case "unblock":
                    {
                        // A joining test client starts in the character creator and may land in an arrest notice;
                        // both wait for a mouse click the bridge cannot send.
                        var cc = Il2CppScheduleOne.DevUtilities.Singleton<Il2CppScheduleOne.CharacterCreator.CharacterCreator>.Instance;
                        if (cc == null || !cc.IsOpen) Say("unblock: character creator not open");
                        else { cc.Done(); Say("unblock: character creator done with the default looks"); }
                        var notice = Il2CppScheduleOne.DevUtilities.Singleton<Il2CppScheduleOne.UI.ArrestNoticeScreen>.Instance;
                        if (notice == null || !notice.isOpen) Say("unblock: arrest notice not open");
                        else { notice.Exit(); Say("unblock: arrest notice closed"); }
                        break;
                    }

                    case "path":
                    {
                        LandVehicle car = Autopilot.CurrentCar();
                        List<Vector3> pts = Driver.Route(car, out _);
                        if (pts == null) { Say("no path"); break; }
                        int from = 0, count = 40;
                        if (parts.Length > 2) int.TryParse(parts[2], out from);
                        if (parts.Length > 3) int.TryParse(parts[3], out count);
                        var sb = new System.Text.StringBuilder("path " + pts.Count + " pts:");
                        for (int i = Math.Max(0, from); i < Math.Min(pts.Count, from + count); i++)
                        {
                            sb.Append(" ").Append(i).Append("=").Append(pts[i].x.ToString("F0", CultureInfo.InvariantCulture))
                              .Append(",").Append(pts[i].z.ToString("F0", CultureInfo.InvariantCulture));
                            if (i > 0 && i + 1 < pts.Count)
                            {
                                float turn = Vector3.SignedAngle(pts[i] - pts[i - 1], pts[i + 1] - pts[i], Vector3.up);
                                if (Mathf.Abs(turn) > 20f) sb.Append("(").Append(turn.ToString("F0", CultureInfo.InvariantCulture)).Append("°)");
                            }
                        }
                        Say(sb.ToString());
                        break;
                    }

                    case "feel":
                    {
                        // 'feel x z' reports what the driver's map knows about the ground around a point, 25 cm a cell.
                        if (parts.Length < 4
                            || !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float fx)
                            || !float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float fz))
                        { Say("usage: yesla feel <x> <z>"); break; }
                        float fy = Player.Local.transform.position.y;
                        var map = new System.Text.StringBuilder("feel " + fx.ToString("F1", CultureInfo.InvariantCulture) + "," + fz.ToString("F1", CultureInfo.InvariantCulture) + " (# solid, o hole, else cm):");
                        for (int row = 4; row >= -4; row--)
                        {
                            map.Append('\n');
                            for (int col = -8; col <= 8; col++)
                            {
                                GroundMap.Spot g = GroundMap.At(fx + col * GroundMap.Cell, fz + row * GroundMap.Cell, fy);
                                map.Append((g.Solid ? "#" : g.Hole ? "o" : (g.Height * 100f).ToString("F0", CultureInfo.InvariantCulture)).PadLeft(6));
                            }
                        }
                        Say(map.ToString());
                        break;
                    }

                    case "agentdebug":
                    {
                        LandVehicle car = Autopilot.CurrentCar();
                        if (car == null || car.Agent == null) { Say("not in a car with a road AI"); break; }
                        car.Agent.DEBUG_MODE = parts.Length < 3 || parts[2].ToLower() != "off";
                        Say("vanilla agent debug logging " + (car.Agent.DEBUG_MODE ? "on" : "off"));
                        break;
                    }

                    case "props":
                    {
                        var list = Il2CppScheduleOne.Property.Property.Properties;
                        if (list == null) { Say("no property list yet"); break; }
                        for (int i = 0; i < list.Count; i++)
                        {
                            var p = list[i];
                            if (p == null) continue;
                            Say(p.PropertyCode + " | " + p.PropertyName + " | " + Target(p).ToString("F1") + (p.IsOwned ? " | owned" : ""));
                        }
                        break;
                    }

                    case "go":
                    {
                        if (parts.Length >= 4 && parts[2].ToLower() == "prop")
                        {
                            string query = string.Join(" ", parts, 3, parts.Length - 3);
                            var prop = FindProperty(query);
                            if (prop == null) { Say("no property matches '" + query + "'. Try 'yesla props'."); break; }
                            Autopilot.SetDestination(Target(prop), prop.PropertyName);
                            Say("destination: " + prop.PropertyName + " at " + Target(prop).ToString("F1"));
                            break;
                        }
                        if (parts.Length >= 5
                            && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                            && float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float y)
                            && float.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                        {
                            Autopilot.SetDestination(new Vector3(x, y, z), null);
                            Say("destination: " + new Vector3(x, y, z).ToString("F1"));
                            break;
                        }
                        Say("usage: yesla go prop <name>  |  yesla go <x> <y> <z>");
                        break;
                    }

                    case "engage":
                        Say(Autopilot.Engage(out string why) ? "engaged. " + Autopilot.Describe() : "cannot engage: " + why);
                        break;

                    case "phone":
                    {
                        // Opens the phone the way its key does (GameplayMenu.Open) after reading the key's own gate, so a
                        // drive can be checked with the phone up.
                        var menu = Il2CppScheduleOne.DevUtilities.Singleton<Il2CppScheduleOne.UI.GameplayMenu>.Instance;
                        if (menu == null) { Say("phone: no GameplayMenu"); break; }
                        var state = SceneState.ActiveState;
                        string stateName = state != null ? state.ToString() : "-";
                        bool accepts = menu.AcceptInputFromCurrentState();
                        bool close = parts.Length > 2 && parts[2] == "close";
                        if (close) menu.Close(); else if (!menu.IsOpen) menu.Open();
                        if (parts.Length > 2 && parts[2] == "app" && !Phone.YeslaApp.Open()) { Say("phone: the Yesla app is not registered"); break; }
                        Say("phone: state " + stateName + ", key accepted " + accepts + ", " + (close ? "closed" : "open " + menu.IsOpen) + ". " + Autopilot.Describe());
                        break;
                    }

                    case "accel":
                        Say(AccelTest.Start(Autopilot.CurrentCar()));
                        break;

                    case "frames":
                    {
                        int count = 40;
                        if (parts.Length > 2 && !int.TryParse(parts[2], out count)) { Say("frames: '" + parts[2] + "' is not a number."); break; }
                        Say(FrameBurst.Start(count));
                        break;
                    }

                    case "jitter":
                    {
                        float secs = 20f;
                        if (parts.Length > 2 && !float.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out secs)) { Say("jitter: '" + parts[2] + "' is not a number of seconds."); break; }
                        Say(JitterProbe.Start(Autopilot.CurrentCar(), secs));
                        break;
                    }

                    case "profile":
                        if (parts.Length > 2 && DriveProfile.Select(parts[2]) == null) { Say("profile: unknown '" + parts[2] + "' - chill, standard or madmax."); break; }
                        Say("profile: " + DriveProfile.Current.Label + " (" + DriveProfile.Current.Id + ")"
                            + (Autopilot.DrivenCar != null ? ", running drive " + (Driver.Of(Autopilot.DrivenCar)?.Order.Profile.Label ?? "none") : ""));
                        break;

                    case "zones":
                    {
                        var zones = Il2CppScheduleOne.Vehicles.SpeedZone.speedZones;
                        var sb = new System.Text.StringBuilder("zones: " + (zones?.Count ?? 0) + ", unmarked roads " + Il2CppScheduleOne.Vehicles.AI.VehicleAgent.UnmarkedSpeed + " km/h");
                        for (int i = 0; zones != null && i < zones.Count; i++)
                        {
                            var z = zones[i];
                            if (z == null || z.col == null) continue;
                            Bounds b = z.col.bounds;
                            sb.Append("\n  " + z.name + " " + z.speed + " km/h at " + b.center.ToString("F0") + " size " + b.size.ToString("F0"));
                        }
                        Say(sb.ToString());
                        break;
                    }

                    case "steer":
                    {
                        // Writes the steering axis the way a key press does (GameInput sets it only on an input
                        // event, so it holds until 'yesla steer 0' or the next real key).
                        float x = 1f;
                        if (parts.Length > 2) float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out x);
                        GameInput.MotionAxis = new Vector2(x, GameInput.MotionAxis.y);
                        Say("steering axis set to " + x.ToString("F2", CultureInfo.InvariantCulture) + ". " + Autopilot.Describe());
                        break;
                    }

                    case "throttle":
                    {
                        // Writes the throttle axis like 'steer' writes the steering axis; negative reverses.
                        float y = 0f;
                        if (parts.Length > 2) float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out y);
                        GameInput.MotionAxis = new Vector2(GameInput.MotionAxis.x, y);
                        Say("throttle axis set to " + y.ToString("F2", CultureInfo.InvariantCulture) + ". " + Autopilot.Describe());
                        break;
                    }

                    case "revlight":
                    {
                        // revlight on|off [intensity range angle tilt] - switches the own Yesla's reverse light while it
                        // stands, to look at it; vanilla switches it back on the next reverse change
                        LandVehicle car = Phone.YeslaApp.MyCar();
                        var vl = car != null ? car.GetComponent<VehicleLights>() : null;
                        if (vl == null || vl.reverseLightSources == null || vl.reverseLightSources.Length == 0 || vl.reverseLightSources[0] == null) { Say("revlight: no own Yesla with a reverse light"); break; }
                        Light light = vl.reverseLightSources[0];
                        light.enabled = parts.Length < 3 || parts[2] != "off";
                        float F(int i, float d) => parts.Length > i && float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : d;
                        light.intensity = F(3, light.intensity);
                        light.range = F(4, light.range);
                        light.spotAngle = F(5, light.spotAngle);
                        light.transform.localRotation = Quaternion.Euler(F(6, light.transform.localEulerAngles.x), 180f, 0f);
                        Say("revlight: " + (light.enabled ? "on" : "off") + ", intensity " + light.intensity + ", range " + light.range + ", angle " + light.spotAngle + ", tilt " + light.transform.localEulerAngles.x.ToString("F0") + ", at " + car.transform.InverseTransformPoint(light.transform.position).ToString("F2"));
                        break;
                    }

                    case "tp":
                    {
                        // Moves the local player; the vanilla 'teleport' command only runs on the host.
                        if (parts.Length < 5
                            || !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float tx)
                            || !float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float ty)
                            || !float.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float tz))
                        { Say("usage: yesla tp <x> <y> <z>"); break; }
                        LandVehicle inCar = Autopilot.CurrentCar();
                        if (inCar != null) { Say("tp: get out of " + inCar.VehicleName + " first"); inCar.ExitVehicle(); }
                        PlayerSingleton<Il2CppScheduleOne.PlayerScripts.PlayerMovement>.Instance.Teleport(new Vector3(tx, ty, tz), false);
                        Say("tp: player moved to " + new Vector3(tx, ty, tz).ToString("F1"));
                        break;
                    }

                    case "walkaway":
                    {
                        // Puts the player down the road ahead of the nearest own Yesla, for a summon test.
                        float metres = 120f;
                        if (parts.Length > 2) float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out metres);
                        LandVehicle car = Phone.YeslaApp.MyCar();
                        if (car == null) { Say("walkaway: no own Yesla"); break; }
                        Vector3 to = car.transform.position + car.transform.forward * metres + Vector3.up * 30f;
                        if (Physics.Raycast(to, Vector3.down, out RaycastHit hit, 80f)) to = hit.point + Vector3.up * 1.2f;
                        else { Say("walkaway: no ground under " + to.ToString("F0")); break; }
                        PlayerSingleton<Il2CppScheduleOne.PlayerScripts.PlayerMovement>.Instance.Teleport(to, false);
                        Say("walkaway: player at " + to.ToString("F1") + ", " + Vector3.Distance(to, car.transform.position).ToString("F0") + " m from the car");
                        break;
                    }

                    case "map":
                    {
                        // What the driver takes for solid around the car.
                        LandVehicle car = Autopilot.CurrentCar();
                        if (car == null) { Say("map: sit in a car first"); break; }
                        var shape = new CarShape(car);
                        Say(GroundMap.Draw(shape, shape.At(car), Parking.Ground(car, car.transform.position), 4f));
                        break;
                    }

                    case "lots":
                    {
                        float radius = 120f;
                        if (parts.Length > 2) float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out radius);
                        Say(Parking.DescribeLots(Player.Local.transform.position, radius));
                        break;
                    }

                    case "lotmap":
                    {
                        // 'lotmap [x z] [radius]': the lot nearest the point (or the player) as numbers.
                        LandVehicle car = Autopilot.CurrentCar();
                        if (car == null) { Say("lotmap: sit in a car first, the spots are measured for it"); break; }
                        Vector3 at = Player.Local.transform.position;
                        float r = 18f;
                        if (parts.Length > 3 && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                            && float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float z)) at = new Vector3(x, at.y, z);
                        if (parts.Length > 4) float.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out r);
                        Say(Parking.MapLot(car, at, r));
                        break;
                    }

                    case "park":
                    {
                        // 'park' parks the car the player sits in at the best free lot spot nearby, 'park state' reports it.
                        LandVehicle car = Autopilot.CurrentCar();
                        if (car == null) { Say("park: not in a car"); break; }
                        if (parts.Length > 2 && parts[2] == "state") { Say("park: " + Driver.Describe(car)); break; }
                        Driver.Start(new DriveOrder
                        {
                            Car = car, Who = "Console", Profile = DriveProfile.Current, Target = car.transform.position, ParkRadius = 60f,
                            Done = (end, why) => Core.Log.Msg("[Park] console: " + end + ", " + why + "."),
                        });
                        Say("park: looking for a spot");
                        break;
                    }

                    case "behind":
                    {
                        // Puts the player a few metres behind the nearest own Yesla, looking at its rear, for a
                        // paint or plate screenshot.
                        float metres = 4f;
                        if (parts.Length > 2) float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out metres);
                        LandVehicle car = Phone.YeslaApp.MyCar();
                        if (car == null) { Say("behind: no own Yesla"); break; }
                        // Behind first, then the sides and the front: the first spot with a clear line to the car wins,
                        // so a tree or a wall behind the car does not end up in the shot.
                        Transform ct = car.transform;
                        Vector3[] dirs = parts.Length > 3 && parts[3] == "front"
                            ? new[] { ct.forward - ct.right * 0.6f, ct.forward + ct.right * 0.6f, ct.forward, ct.right, -ct.right }
                            : new[] { -ct.forward, -ct.forward - ct.right, -ct.forward + ct.right, ct.right, -ct.right, ct.forward };
                        Vector3 look = ct.position + Vector3.up * 0.7f;
                        Vector3 to = Vector3.zero;
                        string side = null;
                        for (int i = 0; i < dirs.Length && side == null; i++)
                        {
                            Vector3 d = dirs[i].normalized;
                            Vector3 eye = ct.position + d * (2.4f + metres) + Vector3.up * 1.6f;
                            Vector3 aim = ct.position + d * 2.4f + Vector3.up * 0.7f;
                            bool clear = true;
                            var hits = Physics.RaycastAll(eye, (aim - eye).normalized, Vector3.Distance(eye, aim), Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                            for (int h = 0; h < hits.Length && clear; h++)
                                if (hits[h].collider != null && !hits[h].collider.transform.IsChildOf(ct)) clear = false;
                            if (!clear) continue;
                            to = eye - Vector3.up * 1f;
                            look = aim;
                            side = i == 0 ? "behind" : i == 5 ? "in front" : "beside";
                        }
                        if (side == null) { Say("behind: no clear line to the car from any side"); break; }
                        PlayerSingleton<Il2CppScheduleOne.PlayerScripts.PlayerMovement>.Instance.Teleport(to, false);
                        PlayerSingleton<Il2CppScheduleOne.PlayerScripts.PlayerCamera>.Instance.LookAt(look, 0.1f);
                        Say("behind: player " + side + " the car at " + to.ToString("F1") + ", looking at " + look.ToString("F1"));
                        break;
                    }

                    case "overhead":
                    {
                        // 'overhead [height]' draws the screen from a camera straight above the nearest own Yesla, for a
                        // parking screenshot; 'overhead off' removes it. The player camera keeps running underneath.
                        string arg = parts.Length > 2 ? parts[2].ToLowerInvariant() : "";
                        if (_overhead != null) { UnityEngine.Object.Destroy(_overhead); _overhead = null; }
                        if (arg == "off") { Say("overhead: off"); break; }
                        float height = 14f;
                        if (arg.Length > 0 && arg != "front" && arg != "rear") float.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out height);
                        LandVehicle car = Phone.YeslaApp.MyCar();
                        if (car == null) { Say("overhead: no own Yesla"); break; }
                        _overhead = new GameObject("Yesla_OverheadCam");
                        Camera cam = _overhead.AddComponent<Camera>();
                        Camera main = Camera.main;
                        cam.depth = (main != null ? main.depth : 0f) + 50f;
                        cam.fieldOfView = 50f;
                        cam.farClipPlane = 300f;
                        Vector3 fwd = car.transform.forward; fwd.y = 0f;
                        _overhead.transform.position = car.transform.position + Vector3.up * height;
                        _overhead.transform.rotation = Quaternion.LookRotation(Vector3.down, fwd.normalized);
                        if (arg == "front")
                        {
                            // 'overhead front': low and off to the left of the nose, looking across the head lamps, so
                            // the lamp and the start of its beam are in one shot.
                            Transform ct = car.transform;
                            _overhead.transform.position = ct.position + ct.forward * 4.5f - ct.right * 3.5f + Vector3.up * 0.9f;
                            _overhead.transform.rotation = Quaternion.LookRotation(ct.position + ct.forward * 3f + Vector3.up * 0.2f - _overhead.transform.position, Vector3.up);
                            Say("overhead: camera beside the nose of " + car.VehicleName);
                            break;
                        }
                        if (arg == "rear")
                        {
                            // 'overhead rear': behind and to the left of the tail at eye height, looking at the tail lamps.
                            Transform ct = car.transform;
                            _overhead.transform.position = ct.position - ct.forward * 6.5f - ct.right * 2.5f + Vector3.up * 1.3f;
                            _overhead.transform.rotation = Quaternion.LookRotation(ct.position - ct.forward * 2f + Vector3.up * 0.6f - _overhead.transform.position, Vector3.up);
                            Say("overhead: camera behind the tail of " + car.VehicleName);
                            break;
                        }
                        Say("overhead: camera " + height.ToString("F0") + " m above " + car.VehicleName + " at " + car.transform.position.ToString("F1") + ", car yaw " + car.transform.eulerAngles.y.ToString("F0") + " deg (screen up = car forward)");
                        break;
                    }

                    case "dropon":
                    {
                        // Spawns a Hounddog 4 m above the nearest own Yesla; the fall is a Sentry hit.
                        LandVehicle car = Phone.YeslaApp.MyCar();
                        if (car == null) { Say("dropon: no own Yesla"); break; }
                        NetworkSingleton<VehicleManager>.Instance.SpawnVehicle("hounddog", car.transform.position + Vector3.up * 4f, car.transform.rotation, true);
                        Say("dropon: a hounddog falls onto " + car.VehicleName + " #" + Vehicle.Fleet.NetId(car));
                        break;
                    }

                    case "navcheck":
                        // 'navcheck x y z' checks the route from the nearest own Yesla to that point.
                        if (parts.Length > 4
                            && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float nx)
                            && float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float ny)
                            && float.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float nz))
                            NavCheck.Run(Phone.YeslaApp.MyCar(), new Vector3(nx, ny, nz));
                        else NavCheck.Run();
                        Say("navcheck runs - see the [NavCheck] lines in the log");
                        break;

                    case "viz":
                    {
                        // 'viz' reports, 'viz hud|full|off' sets the view, 'viz save [path]' writes the current picture.
                        string arg = parts.Length > 2 ? parts[2].ToLowerInvariant() : "";
                        if (arg == "hud") Visual.Viz.Set(Visual.VizMode.Hud, "console");
                        else if (arg == "full") Visual.Viz.Set(Visual.VizMode.Full, "console");
                        else if (arg == "off") Visual.Viz.Set(Visual.VizMode.Off, "console");
                        else if (arg == "save")
                        {
                            string path = parts.Length > 3 ? string.Join(" ", parts, 3, parts.Length - 3)
                                : System.IO.Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "yesla-viz.png");
                            Say(Visual.VizScene.Save(path));
                            break;
                        }
                        else if (arg == "lights")
                        {
                            LandVehicle near = Driving.Autopilot.CurrentCar();
                            Say(near != null ? Visual.VizScene.DescribeLights(near) : "not in a car");
                            break;
                        }
                        else if (arg == "hidden")
                        {
                            LandVehicle near = Driving.Autopilot.CurrentCar();
                            int n = parts.Length > 3 && int.TryParse(parts[3], out int k) ? k : 8;
                            Say(near != null ? Visual.VizBuildings.DescribeHidden(near.transform.position, n) : "not in a car");
                            break;
                        }
                        else if (arg != "") { Say("usage: yesla viz [hud|full|off|lights|hidden [n]|save [path]]"); break; }
                        Say("view " + Visual.Viz.Mode + ", " + Visual.VizScene.Describe());
                        break;
                    }

                    case "cabin":
                    {
                        // 'cabin <intensity> [range] [x y z]' tunes the first-person cabin light live.
                        var f = new List<float>();
                        for (int i = 2; i < parts.Length; i++)
                            if (float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float n)) f.Add(n);
                        if (f.Count == 0) { Say("usage: yesla cabin <intensity> [range] [x y z]"); break; }
                        Vector3? at = f.Count >= 5 ? new Vector3(f[2], f[3], f[4]) : (Vector3?)null;
                        Say(Visual.CabinLight.Tune(f[0], f.Count > 1 ? f[1] : 1.8f, at));
                        break;
                    }

                    case "vizprobe":
                        VizProbe.Run();
                        Say("vizprobe done - see the [VizProbe] lines in the log");
                        break;

                    case "stop":
                        Autopilot.Disengage("console stop");
                        Say(Autopilot.Describe());
                        break;

                    case "clear":
                        Autopilot.ClearDestination();
                        Say(Autopilot.Describe());
                        break;

                    case "spawn":
                    {
                        string code = parts.Length > 2 ? parts[2].ToLower() : "hounddog";
                        float dist = 8f;
                        if (parts.Length > 3) float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out dist);
                        Player local = Player.Local;
                        if (local == null) { Say("no local player"); break; }
                        Vector3 fwd = local.transform.forward; fwd.y = 0f; fwd.Normalize();
                        Vector3 pos = local.transform.position + fwd * dist + Vector3.up * 0.5f;
                        float yaw = 0f;
                        if (parts.Length > 4) float.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out yaw);
                        Quaternion rot = Quaternion.LookRotation(fwd) * Quaternion.Euler(0f, yaw, 0f);
                        // A Yesla spawned here belongs to the host; 'yesla claim' hands it to someone else.
                        NetworkSingleton<VehicleManager>.Instance.SpawnVehicle(code, pos, rot, true);
                        Say("asked the server for a '" + code + "' at " + pos.ToString("F1"));
                        break;
                    }

                    case "tograph":
                    {
                        LandVehicle car = Autopilot.CurrentCar() ?? NearestOwnedCar(10f);
                        if (car == null || car.Agent == null) { Say("no car with a road AI nearby"); break; }
                        car.Agent.Teleporter.MoveToGraph();
                        Say("moved " + car.VehicleName + " onto the road graph: " + car.transform.position.ToString("F1"));
                        break;
                    }

                    case "enter":
                    {
                        // The own Yesla first; a save often owns other cars parked closer.
                        LandVehicle car = Phone.YeslaApp.MyCar();
                        if (car == null || Vector3.Distance(car.transform.position, Player.Local.transform.position) > 10f) car = NearestOwnedCar(10f);
                        if (car == null) { Say("no player-owned car within 10 m"); break; }
                        car.EnterVehicle();
                        Say("entering " + car.VehicleName);
                        break;
                    }

                    case "exit":
                    {
                        LandVehicle car = Autopilot.CurrentCar();
                        if (car == null) { Say("exit: not in a car"); break; }
                        // The open phone sits above the seat on the state stack and would swallow the pop.
                        var exitMenu = Il2CppScheduleOne.DevUtilities.Singleton<Il2CppScheduleOne.UI.GameplayMenu>.Instance;
                        if (exitMenu != null && exitMenu.IsOpen) { exitMenu.Close(); Say("exit: closed the phone first"); }
                        car.ExitVehicle();
                        Say("exit: asked to leave " + car.VehicleName + " - 'yesla cars' shows whether it is still occupied");
                        break;
                    }

                    case "sharp":
                    {
                        // Why the phone looks softer than the HUD: the camera that draws it, and mipmapped page images.
                        // sharp            - report
                        // sharp post on|off - the phone camera's post-processing
                        // sharp aa none|fxaa|smaa - its anti-aliasing
                        // sharp bias <n>   - mip bias on every mipmapped texture of 48 or 552 px (our icons and photos)
                        var overlay = GameObject.Find("OverlayCamera");
                        var cam = overlay != null ? overlay.GetComponent<Camera>() : null;
                        var data = overlay != null ? overlay.GetComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>() : null;
                        if (cam == null || data == null) { Say("sharp: no OverlayCamera with URP camera data"); break; }
                        string op = parts.Length > 2 ? parts[2] : "";
                        string val = parts.Length > 3 ? parts[3] : "";
                        if (op == "post") data.renderPostProcessing = val == "on";
                        else if (op == "aa")
                            data.antialiasing = val == "fxaa" ? UnityEngine.Rendering.Universal.AntialiasingMode.FastApproximateAntialiasing
                                : val == "smaa" ? UnityEngine.Rendering.Universal.AntialiasingMode.SubpixelMorphologicalAntiAliasing
                                : UnityEngine.Rendering.Universal.AntialiasingMode.None;
                        else if (op == "bias")
                        {
                            if (!float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float bias)) { Say("sharp: '" + val + "' is not a number."); break; }
                            int set = 0;
                            foreach (Texture2D tex in Resources.FindObjectsOfTypeAll<Texture2D>())
                                if (tex != null && tex.mipmapCount > 1 && (tex.width == 48 || tex.width == 552)) { tex.mipMapBias = bias; set++; }
                            Say("sharp: mip bias " + bias + " on " + set + " texture(s)");
                        }
                        else if (op == "ignore")
                        {
                            // The quality level's texture limit also cuts textures made at runtime, unless they opt out.
                            int set = 0;
                            foreach (Texture2D tex in Resources.FindObjectsOfTypeAll<Texture2D>())
                                if (tex != null && tex.mipmapCount > 1 && (tex.width == 48 || tex.width == 552)) { tex.ignoreMipmapLimit = val == "on"; set++; }
                            Say("sharp: ignoreMipmapLimit " + (val == "on") + " on " + set + " texture(s)");
                        }
                        else if (op == "limit")
                        {
                            if (!int.TryParse(val, out int limit)) { Say("sharp: '" + val + "' is not a number."); break; }
                            QualitySettings.globalTextureMipmapLimit = limit;
                        }
                        int limited = 0, sampled = 0, ignoring = 0;
                        foreach (Texture2D tex in Resources.FindObjectsOfTypeAll<Texture2D>())
                            if (tex != null && tex.mipmapCount > 1 && (tex.width == 48 || tex.width == 552)) { sampled++; if (tex.activeMipmapLimit > 0) limited++; if (tex.ignoreMipmapLimit) ignoring++; }
                        Say("sharp: quality '" + QualitySettings.names[QualitySettings.GetQualityLevel()] + "' globalTextureMipmapLimit="
                            + QualitySettings.globalTextureMipmapLimit + " | page images limited " + limited + "/" + sampled + ", ignoreMipmapLimit set on " + ignoring);
                        Say("sharp: OverlayCamera renderType=" + data.renderType + " post=" + data.renderPostProcessing + " aa=" + data.antialiasing
                            + " msaa=" + cam.allowMSAA + " hdr=" + cam.allowHDR + " fov=" + cam.fieldOfView.ToString("F0")
                            + " | main: " + (Camera.main != null ? Camera.main.name + " " + Camera.main.pixelWidth + "x" + Camera.main.pixelHeight : "none")
                            + " | render scale " + (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline?.TryCast<UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset>() is { } urp ? urp.renderScale.ToString("F2") + " msaa " + urp.msaaSampleCount : "?"));
                        break;
                    }

                    case "lid":
                    {
                        // lid frunk|trunk            - what the app's Frunk and Trunk buttons do
                        if (parts.Length < 3) { Say("lid: frunk or trunk"); break; }
                        string refused = Net.Remote.ToggleLid(Phone.YeslaApp.MyCar(), parts[2]);
                        Say("lid: " + (refused ?? parts[2] + " toggled"));
                        break;
                    }

                    case "parts":
                    {
                        // parts                      - the moving parts of the nearest own Yesla: steering, lids, wipers
                        Say("parts: " + Vehicle.MovingParts.Describe(Phone.YeslaApp.MyCar()));
                        break;
                    }

                    case "storage":
                    {
                        // storage front|rear|close   - opens the nearest own Yesla's storage the way "Access frunk" or
                        //                              "Access trunk" does, or closes the storage menu
                        string end = parts.Length > 2 ? parts[2] : "rear";
                        if (end == "close") { Il2CppScheduleOne.DevUtilities.Singleton<Il2CppScheduleOne.UI.StorageMenu>.Instance?.CloseMenu(); Say("storage: menu closed"); break; }
                        LandVehicle car = Phone.YeslaApp.MyCar();
                        if (car == null) { Say("storage: no own Yesla"); break; }
                        Il2CppScheduleOne.Storage.StorageEntityInteractable pick = null;
                        foreach (var point in car.GetComponentsInChildren<Il2CppScheduleOne.Storage.StorageEntityInteractable>(true))
                            if ((point.gameObject.name == Vehicle.MovingParts.FrunkName) == (end == "front")) { pick = point; break; }
                        if (pick == null) { Say("storage: no " + end + " access point on " + car.VehicleName); break; }
                        pick.StartInteract();
                        Say("storage: opened at " + pick.gameObject.name + ", prompt '" + DooDesch.Compat.GameCompat.Get<string>(pick, "_currentMessage", "message") + "'");
                        break;
                    }

                    case "lamps":
                    {
                        // lamps on|off               - the headlights of the nearest own Yesla
                        LandVehicle car = Phone.YeslaApp.MyCar();
                        if (car == null || car.lights == null) { Say("lamps: no own Yesla with lights"); break; }
                        car.lights.HeadlightsOn = parts.Length < 3 || parts[2] != "off";
                        Say("lamps: headlights " + (car.lights.HeadlightsOn ? "on" : "off"));
                        break;
                    }

                    case "repaint":
                    {
                        // repaint <paint>            - what the app's paint button does, e.g. repaint Red
                        if (parts.Length < 3) { Say("repaint: name a paint, e.g. repaint Red"); break; }
                        Say("repaint: " + Phone.YeslaApp.Paint(parts[2]));
                        break;
                    }

                    case "bake":
                    {
                        // bake [dir]                 - render the app's car photos (white and black paint) into dir,
                        //                              default UserData/YeslaViews; copy them to Assets/views
                        LandVehicle car = Phone.YeslaApp.MyCar();
                        if (car == null) { Say("bake: no own Yesla"); break; }
                        string dir = parts.Length > 2 ? string.Join(" ", parts, 2, parts.Length - 2)
                                                      : System.IO.Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "YeslaViews");
                        Say(CarBake.Start(car, dir, out string bakeWhy) ? "bake: started into " + dir + " - the log says when it is done" : "bake: " + bakeWhy);
                        break;
                    }

                    case "paint":
                    {
                        // paint                      - report the paint finish of the nearest own Yesla
                        // paint <metallic> <smooth>  - set it on every Yesla paint material in the scene
                        LandVehicle car = Phone.YeslaApp.MyCar();
                        if (car == null) { Say("paint: no own Yesla"); break; }
                        if (parts.Length > 3 && float.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float met)
                            && float.TryParse(parts[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float smooth))
                        {
                            Vehicle.YeslaBody.PaintMetallic = met;
                            Vehicle.YeslaBody.PaintSmoothness = smooth;
                        }
                        int n = 0;
                        foreach (LandVehicle v in UnityEngine.Object.FindObjectsOfType<LandVehicle>())
                        {
                            if (v == null || !Phone.YeslaApp.IsYesla(v)) continue;
                            VehicleColor vc = v.Color;
                            if (vc == null || vc.BodyMeshes == null) continue;
                            foreach (var bm in vc.BodyMeshes)
                            {
                                if (bm == null || bm.Renderer == null) continue;
                                Material m = bm.Renderer.materials[bm.MaterialIndex];
                                Vehicle.YeslaBody.Finish(m);
                                n++;
                            }
                        }
                        Say("paint: metallic=" + Vehicle.YeslaBody.PaintMetallic.ToString("F2") + " smoothness=" + Vehicle.YeslaBody.PaintSmoothness.ToString("F2") + " on " + n + " paint material(s)");
                        break;
                    }

                    case "glass":
                    {
                        // glass                      - report the window materials of the nearest own Yesla
                        // glass cast on|off          - their shadow caster pass
                        // glass receive on|off       - whether they receive shadows
                        LandVehicle car = Phone.YeslaApp.MyCar();
                        if (car == null) { Say("glass: no own Yesla"); break; }
                        string op = parts.Length > 2 ? parts[2] : "";
                        bool on = parts.Length > 3 && parts[3] == "on";
                        int n = 0;
                        string state = "";
                        foreach (Renderer r in car.GetComponentsInChildren<Renderer>(true))
                            foreach (Material m in r.sharedMaterials)
                            {
                                if (m == null || !Vehicle.GlbModel.InGroup(m.name.Replace(" (Instance)", "").Replace("Yesla_", ""), "Glass")) continue;
                                if (op == "cast") m.SetShaderPassEnabled("ShadowCaster", on);
                                else if (op == "receive")
                                {
                                    m.SetFloat("_ReceiveShadows", on ? 1f : 0f);
                                    if (on) m.DisableKeyword("_RECEIVE_SHADOWS_OFF"); else m.EnableKeyword("_RECEIVE_SHADOWS_OFF");
                                }
                                n++;
                                state = m.name + " cast=" + m.GetShaderPassEnabled("ShadowCaster") + " receive=" + !m.IsKeywordEnabled("_RECEIVE_SHADOWS_OFF")
                                        + " cull=" + m.GetFloat("_Cull") + " queue=" + m.renderQueue + " | renderer " + r.name + " shadows=" + r.shadowCastingMode;
                            }
                        Say("glass: " + n + " window material slot(s); last: " + state);
                        break;
                    }

                    case "use":
                    {
                        // The player's own way in: the hover prompt, then the interact press, as with the E key.
                        LandVehicle car = NearestOwnedCar(10f);
                        if (car == null) { Say("no player-owned car within 10 m"); break; }
                        car.Hovered();
                        Say("use: prompt '" + DooDesch.Compat.GameCompat.Get<string>(car.intObj, "_currentMessage", "message") + "' state=" + car.intObj.interactionState);
                        car.Interacted();
                        Say("use: interacted with " + car.VehicleName + " - 'yesla probe' shows the seat");
                        break;
                    }

                    case "clean":
                    {
                        // Removes every Yesla except the one the player sits in: test runs leave spawned cars parked
                        // along the route, and the next run has to drive around them.
                        if (!InstanceFinder.IsServer) { Say("clean: host only"); break; }
                        LandVehicle keep = Player.Local?.CurrentVehicle?.GetComponent<LandVehicle>();
                        var all = NetworkSingleton<VehicleManager>.Instance?.AllVehicles;
                        if (all == null) { Say("clean: no vehicle manager"); break; }
                        var doomed = new List<LandVehicle>();
                        foreach (LandVehicle v in all)
                            if (v != null && v != keep && v.VehicleCode == Vehicle.YeslaVehicleType.Code) doomed.Add(v);
                        foreach (LandVehicle v in doomed) v.DestroyVehicle();
                        Say("clean: removed " + doomed.Count + " Yesla(s)" + (keep != null ? ", kept the one you sit in" : ""));
                        break;
                    }

                    case "lang":
                    {
                        // 'lang de' switches the language of every DooDesch mod for this session, 'lang auto' gives it back.
                        var entry = MelonLoader.MelonPreferences.GetEntry<string>("DooDesch", "Language");
                        if (entry == null) { Say("lang: no language preference yet"); break; }
                        if (parts.Length > 2) entry.Value = parts[2];
                        Say("lang: " + entry.Value);
                        break;
                    }

                    case "trace":
                        // 'trace start [label]' records the drive to UserData/YeslaTrace, 'trace stop' writes the file.
                        Say(parts.Length > 2 && parts[2] == "start"
                            ? DriveTrace.Start(Autopilot.CurrentCar(), parts.Length > 3 ? parts[3] : "drive")
                            : DriveTrace.Stop());
                        break;

                    case "place":
                    {
                        // 'place <x> <y> <z> <yaw>' puts the car the player sits in there at rest, for a repeatable start.
                        LandVehicle car = Autopilot.CurrentCar();
                        if (car == null) { Say("place: not in a car"); break; }
                        if (parts.Length < 6 || !Numbers(parts, 2, 4, out float[] n)) { Say("usage: yesla place <x> <y> <z> <yaw>"); break; }
                        if (Autopilot.Active) Autopilot.Disengage("placed from the console");
                        var at = new Vector3(n[0], n[1], n[2]);
                        car.Rb.velocity = Vector3.zero;
                        car.Rb.angularVelocity = Vector3.zero;
                        car.transform.SetPositionAndRotation(at, Quaternion.Euler(0f, n[3], 0f));
                        car.Rb.position = at;
                        car.Rb.rotation = Quaternion.Euler(0f, n[3], 0f);
                        Say("place: " + car.VehicleName + " at " + at.ToString("F1") + " facing " + n[3].ToString("F0"));
                        break;
                    }

                    case "put":
                    {
                        // 'put <code> <metres> [side] [turn]' spawns a standing car that far down the current route, shifted to the
                        // right by [side] and turned by [turn] degrees; 'put <code> at <x> <y> <z> <yaw>' stands it anywhere; 'put off' removes them.
                        if (parts.Length > 2 && parts[2] == "off")
                        {
                            int gone = 0;
                            foreach (LandVehicle v in _put) if (v != null) { v.DestroyVehicle(); gone++; }
                            _put.Clear();
                            Say("put: removed " + gone);
                            break;
                        }
                        Vector3 at;
                        float yaw;
                        if (parts.Length == 8 && parts[3] == "at" && Numbers(parts, 4, 4, out float[] where))
                        {
                            at = new Vector3(where[0], where[1], where[2]);
                            yaw = where[3];
                        }
                        else
                        {
                            if (parts.Length < 4 || !Numbers(parts, 3, 1, out float[] n)) { Say("usage: yesla put <code> <metres> [side] [turn] | <code> at <x> <y> <z> <yaw> | off"); break; }
                            float side = parts.Length > 4 && Numbers(parts, 4, 1, out float[] s) ? s[0] : 0f;
                            float turn = parts.Length > 5 && Numbers(parts, 5, 1, out float[] tu) ? tu[0] : 0f;
                            if (!Ahead(n[0], side, out at, out yaw)) { Say("put: no route that long"); break; }
                            yaw += turn;
                        }
                        LandVehicle put = NetworkSingleton<VehicleManager>.Instance.SpawnAndReturnVehicle(parts[2].ToLower(), at + Vector3.up * 0.4f, Quaternion.Euler(0f, yaw, 0f), false);
                        if (put == null) { Say("put: no vehicle '" + parts[2] + "'"); break; }
                        _put.Add(put);
                        Say("put: " + parts[2] + " at " + at.ToString("F1") + " facing " + yaw.ToString("F0"));
                        break;
                    }

                    case "person":
                    {
                        // 'person <metres> [side]' stands the nearest walking person that far down the current route,
                        // 'person off' lets them go.
                        if (parts.Length > 2 && parts[2] == "off")
                        {
                            if (_person == null) { Say("person: nobody held"); break; }
                            _person.Movement.SpeedController.SetSpeedMultiplier(1f);
                            Say("person: " + DooDesch.Compat.GameCompat.NpcFullName(_person) + " may walk again");
                            _person = null;
                            break;
                        }
                        if (parts.Length < 3 || !Numbers(parts, 2, 1, out float[] n)) { Say("usage: yesla person <metres> [side] | off"); break; }
                        float side = parts.Length > 3 && Numbers(parts, 3, 1, out float[] s) ? s[0] : 0f;
                        if (!Ahead(n[0], side, out Vector3 at, out _)) { Say("person: no route that long"); break; }
                        Il2CppScheduleOne.NPCs.NPC best = null;
                        float bestD = float.MaxValue;
                        foreach (var npc in UnityEngine.Object.FindObjectsOfType<Il2CppScheduleOne.NPCs.NPC>())
                        {
                            if (npc == null || npc.Movement == null || !npc.Movement.CanMove || !npc.IsConscious) continue;
                            float d = Vector3.Distance(npc.transform.position, at);
                            if (d < bestD) { bestD = d; best = npc; }
                        }
                        if (best == null) { Say("person: nobody is walking about"); break; }
                        _person = best;
                        best.Movement.SpeedController.SetSpeedMultiplier(0f);
                        best.Movement.Warp(at);
                        Say("person: " + DooDesch.Compat.GameCompat.NpcFullName(best) + " stands at " + best.transform.position.ToString("F1") + ", asked for " + at.ToString("F1"));
                        break;
                    }

                    default:
                        Say("unknown subcommand '" + sub + "'. Try 'yesla help'.");
                        break;
                }
            }
            catch (Exception e) { Core.Log.Error("[Console] '" + sig + "' failed: " + e); }

            return true;
        }

        private static Il2CppScheduleOne.NPCs.NPC _person;
        private static readonly List<LandVehicle> _put = new List<LandVehicle>();

        /// <summary>The point <paramref name="metres"/> down the route of the car the player sits in.</summary>
        private static bool Ahead(float metres, float side, out Vector3 at, out float yaw)
        {
            at = Vector3.zero; yaw = 0f;
            LandVehicle car = Autopilot.CurrentCar();
            List<Vector3> pts = Driver.Route(car, out _);
            if (pts == null || pts.Count < 2) return false;
            int seg = 0;
            float best = float.MaxValue;
            for (int i = 0; i < pts.Count - 1; i++)
            {
                float d = Vector3.Distance(pts[i], car.transform.position);
                if (d < best) { best = d; seg = i; }
            }
            for (; seg < pts.Count - 1; seg++)
            {
                Vector3 step = pts[seg + 1] - pts[seg];
                if (step.magnitude < metres) { metres -= step.magnitude; continue; }
                yaw = Quaternion.LookRotation(new Vector3(step.x, 0f, step.z)).eulerAngles.y;
                at = pts[seg] + step.normalized * metres + Quaternion.Euler(0f, yaw, 0f) * Vector3.right * side;
                return true;
            }
            return false;
        }

        /// <summary><paramref name="count"/> numbers from <paramref name="parts"/>, starting at <paramref name="from"/>.</summary>
        private static bool Numbers(string[] parts, int from, int count, out float[] n)
        {
            n = new float[count];
            for (int i = 0; i < count; i++)
                if (from + i >= parts.Length || !float.TryParse(parts[from + i], NumberStyles.Float, CultureInfo.InvariantCulture, out n[i])) return false;
            return true;
        }

        private static string Probe()
        {
            string role = InstanceFinder.IsHost ? "host" : (InstanceFinder.IsClient ? "client" : "offline");
            LandVehicle car = Autopilot.CurrentCar();
            if (car == null) return role + " | not in a car";
            var agent = car.Agent;
            string graph = "n/a";
            if (agent != null)
            {
                try { graph = agent.GetDistanceFromVehicleGraph().ToString("F1", CultureInfo.InvariantCulture) + " m"; }
                catch (Exception e) { graph = "threw " + e.GetType().Name + ": " + e.Message; }
            }
            return role + " | car=" + car.VehicleName + " code=" + car.VehicleCode + " driver=" + car.LocalPlayerIsDriver
                 + " simulated=" + car.IsPhysicallySimulated + " kinematic=" + (car.Rb != null && car.Rb.isKinematic)
                 + " agent=" + (agent != null) + " seekers=" + (agent != null && agent.generalSeeker != null && agent.roadSeeker != null)
                 + " graphDistance=" + graph + " | " + Autopilot.Describe();
        }

        /// <summary>The road AI's own view: why it wants the speed it wants, and what its sensors see.</summary>
        private static string Diag()
        {
            LandVehicle car = Autopilot.CurrentCar();
            if (car == null) return "not in a car";
            var a = car.Agent;
            if (a == null) return "car has no road AI";
            var ci = CultureInfo.InvariantCulture;
            var sb = new System.Text.StringBuilder();
            sb.Append("pos=").Append(car.transform.position.ToString("F1"));
            sb.Append(" kmh=").Append(car.Speed_Kmh.ToString("F1", ci));
            sb.Append(" targetSpeed=").Append(a.targetSpeed.ToString("F1", ci));
            sb.Append(" zone=").Append(a.currentSpeedZone != null ? a.currentSpeedZone.speed.ToString("F0", ci) : "none");
            sb.Append(" throttle=").Append(car.throttleOverride.ToString("F2", ci));
            sb.Append(" steer=").Append(car.steerOverride.ToString("F2", ci));
            sb.Append(" handbrake=").Append(car.handbrakeOverride);
            sb.Append(" override=").Append(car.overrideControls);
            sb.Append(" reversing=").Append(a.IsReversing).Append("/").Append(a.reverseCoroutine != null);
            sb.Append(" kinematic=").Append(a.KinematicMode);
            sb.Append(" driver=[").Append(Driver.Describe(car)).Append("]");
            sb.Append(" targetSteer=").Append(a.targetSteerAngle_Normalized.ToString("F2", ci));
            sb.Append(" turn(min/range/thr/div)=").Append(a.minTurningSpeed.ToString("F0", ci)).Append("/")
              .Append(a.turnSpeedReductionRange.ToString("F0", ci)).Append("/").Append(a.minTurnSpeedReductionAngleThreshold.ToString("F0", ci))
              .Append("/").Append(a.turnSpeedReductionDivisor.ToString("F0", ci)).Append(" turnFlag=").Append(a.Flags.TurnBasedSpeedReduction)
              .Append(" maxSteer=").Append(a.maxSteerAngle.ToString("F0", ci)).Append(" len=").Append(a.vehicleLength.ToString("F1", ci));
            try
            {
                var t = a.speedReductionTracker;
                if (t != null) sb.Append(" reduction(min/avg)=").Append(t.GetLowestValue().ToString("F2", ci)).Append("/").Append(t.GetAverageValue().ToString("F2", ci));
                sb.Append(" stuck=").Append(a.GetIsStuck());
            }
            catch (Exception e) { sb.Append(" reduction=threw " + e.GetType().Name); }
            sb.Append(" obstacleMode=").Append(a.Flags.ObstacleMode).Append(" ignoreLights=").Append(a.Flags.IgnoreTrafficLights);
            return sb.ToString();
        }

        private static Il2CppScheduleOne.Property.Property FindProperty(string query)
        {
            var list = Il2CppScheduleOne.Property.Property.Properties;
            if (list == null) return null;
            string q = query.ToLower();
            for (int i = 0; i < list.Count; i++)
            {
                var p = list[i];
                if (p != null && (p.PropertyCode.ToLower() == q)) return p;
            }
            for (int i = 0; i < list.Count; i++)
            {
                var p = list[i];
                if (p != null && p.PropertyName.ToLower().Contains(q)) return p;
            }
            return null;
        }

        /// <summary>Where a car should stop for a property: its map marker, else its spawn point.</summary>
        private static Vector3 Target(Il2CppScheduleOne.Property.Property p)
        {
            if (p.PoI != null) return p.PoI.transform.position;
            if (p.SpawnPoint != null) return p.SpawnPoint.position;
            return p.transform.position;
        }

        private static LandVehicle NearestOwnedCar(float radius)
        {
            Player local = Player.Local;
            // PlayerOwnedVehicles is only filled on the host; IsPlayerOwned is replicated to every peer.
            var all = NetworkSingleton<VehicleManager>.Instance?.AllVehicles;
            if (local == null || all == null) return null;
            LandVehicle best = null;
            float bestDist = radius;
            for (int i = 0; i < all.Count; i++)
            {
                var v = all[i];
                if (v == null || !v.IsPlayerOwned) continue;
                float d = Vector3.Distance(v.transform.position, local.transform.position);
                if (d < bestDist) { best = v; bestDist = d; }
            }
            return best;
        }

        internal static void Say(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            Core.Log.Msg(line);
            _pending.Add("[Yesla] " + line);
        }

        internal static void FlushToConsole()
        {
            if (_pending.Count == 0) return;
            for (int i = 0; i < _pending.Count; i++)
            {
                try { Il2CppScheduleOne.Console.Log(_pending[i]); }
                catch (Exception e) { Core.Log.Warning("[Console] could not echo into the game console: " + e.Message); }
            }
            _pending.Clear();
        }
    }

    [HarmonyPatch(typeof(Il2CppScheduleOne.Console), nameof(Il2CppScheduleOne.Console.SubmitCommand), new Type[] { typeof(string) })]
    internal static class Yesla_Console_SubmitCommand_String_Patch
    {
        private static bool Prefix(string args)
        {
            try { return !DebugConsolePatch.TryHandle(args); }
            catch (Exception e) { Core.Log.Error("[Console] dispatch failed: " + e); return true; }
        }
    }

    [HarmonyPatch(typeof(Il2CppScheduleOne.Console), nameof(Il2CppScheduleOne.Console.SubmitCommand), new Type[] { typeof(Il2CppSystem.Collections.Generic.List<string>) })]
    internal static class Yesla_Console_SubmitCommand_List_Patch
    {
        private static bool Prefix(Il2CppSystem.Collections.Generic.List<string> args)
        {
            try { return !DebugConsolePatch.TryHandle(args); }
            catch (Exception e) { Core.Log.Error("[Console] dispatch failed: " + e); return true; }
        }
    }
}
#endif
