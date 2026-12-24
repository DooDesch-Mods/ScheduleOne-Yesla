using System;
using System.Collections.Generic;
using Il2CppScheduleOne.Vehicles;
using Il2CppScheduleOne.Vehicles.Sound;

namespace Yesla.Vehicle
{
    /// <summary>
    /// Makes a Yesla look and sound driven on every peer, from nothing but how it moves there: the body dips when it
    /// brakes and squats when it sets off, a car that drives itself with nobody inside hums and lights its brake lamps
    /// (the game does both only for a car with a driver), and unlocking greets with two flashes of light.
    /// </summary>
    internal static class Lively
    {
        private const float Range = 70f;
        /// <summary>Degrees of nod for each m/s², and the most of it.</summary>
        private const float NodPer = 0.42f, NodMost = 1.7f;
        private const float Stiff = 90f, Damp = 11f;

        private sealed class Car
        {
            internal LandVehicle V;
            internal Transform Body;
            internal VehicleSound Sound;
            internal VehicleLights Lights;
            internal Vector3 Pos;
            internal float Speed, Accel, Nod, NodSpeed, MovedAt = -10f;
            internal bool Known, Humming, Braking, Locked, LockKnown;
            internal float GreetAt = -10f, GreetFor;
            internal bool GreetLit;
        }

        private static readonly Dictionary<IntPtr, Car> Cars = new Dictionary<IntPtr, Car>();

        /// <summary>Every peer, for each Yesla, after the cars have moved this frame.</summary>
        internal static void Tick(LandVehicle v, Vector3 eye)
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            if (!Cars.TryGetValue(v.Pointer, out Car c))
            {
                c = new Car { V = v, Body = Visual.VizScene.FindDeep(v.transform, YeslaChassis.Frame), Sound = v.GetComponentInChildren<VehicleSound>(true), Lights = v.GetComponent<VehicleLights>() };
                if (c.Body == null) Core.Log.Warning("[Lively] " + v.VehicleName + " has no body to nod.");
                Cars[v.Pointer] = c;
            }
            Motion(c, dt);
            Greet(c);
            Empty(c, dt);
            if (c.Body == null) return;
            bool near = (v.transform.position - eye).sqrMagnitude < Range * Range;
            if (near || c.Nod != 0f) Nod(c, near, Mathf.Min(dt, 0.04f));
        }

        private static void Motion(Car c, float dt)
        {
            Vector3 pos = c.V.transform.position;
            float speed = Vector3.Dot(pos - c.Pos, c.V.transform.forward) / dt;
            c.Pos = pos;
            // A teleport or the first look is no motion.
            if (!c.Known || Mathf.Abs(speed) > 90f) { c.Known = true; c.Speed = 0f; c.Accel = 0f; return; }
            float was = c.Speed;
            c.Speed = Mathf.Lerp(c.Speed, speed, 1f - Mathf.Exp(-dt * 9f));
            c.Accel = Mathf.Lerp(c.Accel, Mathf.Clamp((c.Speed - was) / dt, -12f, 12f), 1f - Mathf.Exp(-dt * 9f));
            if (Mathf.Abs(c.Speed) > 0.4f) c.MovedAt = Time.time;
        }

        private static void Nod(Car c, bool near, float dt)
        {
            float want = near ? Mathf.Clamp(-c.Accel * NodPer, -NodMost, NodMost) : 0f;
            c.NodSpeed += ((want - c.Nod) * Stiff - c.NodSpeed * Damp) * dt;
            c.Nod += c.NodSpeed * dt;
            if (Mathf.Abs(c.Nod) < 0.01f && Mathf.Abs(c.NodSpeed) < 0.05f && want == 0f) { c.Nod = 0f; c.NodSpeed = 0f; }
            c.Body.localRotation = Quaternion.Euler(c.Nod, 0f, 0f);
        }

        // ---- a car with nobody inside ------------------------------------------------------------------------------

        private static void Empty(Car c, float dt)
        {
            bool drives = !c.V.IsOccupied && Time.time - c.MovedAt < 6f && (c.Humming || Mathf.Abs(c.Speed) > 0.8f);
            Hum(c, drives, dt);
            bool brakes = drives && (c.Accel < -0.9f && Mathf.Abs(c.Speed) > 0.3f || Mathf.Abs(c.Speed) < 0.3f);
            if (brakes == c.Braking || c.Lights == null) return;
            c.Braking = brakes;
            // With a driver the game sets the lamps itself, on its next change.
            if (c.V.IsOccupied) return;
            var meshes = c.Lights.brakeLightMeshes;
            Material on = brakes ? c.Lights.brakeLightMat_On : c.Lights.HeadlightsOn && YeslaBody.TailMat != null ? YeslaBody.TailMat : c.Lights.brakeLightMat_Off;
            for (int i = 0; meshes != null && i < meshes.Length; i++) if (meshes[i] != null) meshes[i].sharedMaterial = on;
            var sources = c.Lights.brakeLightSources;
            for (int i = 0; sources != null && i < sources.Length; i++) if (sources[i] != null) sources[i].enabled = brakes;
        }

        /// <summary>The car's brake lamps are lit from here; the tail lamps leave them alone.</summary>
        internal static bool BrakesLit(LandVehicle v) => Cars.TryGetValue(v.Pointer, out Car c) && c.Braking && !v.IsOccupied;

        private static void Hum(Car c, bool on, float dt)
        {
            if (c.Sound == null || (!on && !c.Humming)) return;
            var loop = c.Sound.EngineLoopSource;
            if (loop == null) return;
            if (c.V.IsOccupied) { c.Humming = false; return; }
            float n = Mathf.Clamp01(Mathf.Abs(c.Speed) * 3.6f / Mathf.Max(1f, c.V.TopSpeed));
            float volume = on ? c.Sound.EngineLoopVolumeCurve.Evaluate(n) * c.Sound.EngineVolumeMultiplier : 0f;
            if (!c.Humming)
            {
                c.Humming = true;
                loop.VolumeMultiplier = 0f;
                loop.Play();
                Core.Log.Msg("[Lively] " + c.V.VehicleName + " #" + Fleet.NetId(c.V) + " hums with nobody inside.");
            }
            loop.VolumeMultiplier = Mathf.MoveTowards(loop.VolumeMultiplier, volume, dt);
            loop.PitchMultiplier = Mathf.MoveTowards(loop.PitchMultiplier, c.Sound.EngineLoopPitchCurve.Evaluate(n) * c.Sound.EnginePitchMultiplier, dt * 2f);
            if (on || loop.VolumeMultiplier > 0.01f) return;
            loop.Stop();
            c.Humming = false;
        }

        // ---- greeting ----------------------------------------------------------------------------------------------

        /// <summary>Unlocked: two flashes, the second one longer. Locked: a single short one.</summary>
        private static void Greet(Car c)
        {
            bool locked = Chassis.Api.ChassisApi.IsLocked(c.V);
            if (!c.LockKnown) { c.LockKnown = true; c.Locked = locked; return; }
            if (locked != c.Locked)
            {
                c.Locked = locked;
                c.GreetAt = Time.time;
                c.GreetFor = locked ? 0.25f : 1.5f;
                Core.Log.Msg("[Lively] " + c.V.VehicleName + " #" + Fleet.NetId(c.V) + (locked ? " says goodbye." : " says hello."));
            }
            float t = Time.time - c.GreetAt;
            bool lit = t < c.GreetFor && (c.GreetFor < 1f || t < 0.22f || t > 0.42f);
            if (lit == c.GreetLit || c.Lights == null) return;
            c.GreetLit = lit;
            bool on = lit || c.Lights.HeadlightsOn;
            var meshes = c.Lights.headLightMeshes;
            for (int i = 0; meshes != null && i < meshes.Length; i++)
                if (meshes[i] != null) meshes[i].sharedMaterial = on ? c.Lights.headlightMat_On : c.Lights.headLightMat_Off;
            var sources = c.Lights.headLightSources;
            for (int i = 0; sources != null && i < sources.Length; i++) if (sources[i] != null) sources[i].Enabled = on;
        }

        internal static string Describe(LandVehicle v) => v != null && Cars.TryGetValue(v.Pointer, out Car c)
            ? "nod " + c.Nod.ToString("F2") + " deg, accel " + c.Accel.ToString("F1") + ", hums " + c.Humming + ", brake lamps " + c.Braking : "not seen yet";

        internal static void Reset() => Cars.Clear();
    }
}
