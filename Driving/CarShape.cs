using Il2CppInterop.Runtime.InteropTypes.Arrays;
using System;
using DooDesch.Compat;
using Il2CppScheduleOne.Vehicles;

namespace Yesla.Driving
{
    /// <summary>
    /// The measures of one car as it stands now, read from the running game: its axles, its body box and how tight it
    /// turns. A tuned car with a longer body or bigger wheels is driven by its own numbers.
    ///
    /// A pose is the point on the ground under the middle of the rear axle plus the heading. A car turns about its rear
    /// axle, so a pose that follows a curve always faces along it, forwards and backwards alike.
    /// </summary>
    internal sealed class CarShape
    {
        /// <summary>Steering lock used by the driver, in degrees. The player's own lock comes back when a drive ends.</summary>
        internal const float Lock = 42f;

        /// <summary>Distance between the axles, in metres.</summary>
        internal readonly float Wheelbase;
        /// <summary>The rear axle ahead of the car's root (negative: behind it), along the car.</summary>
        internal readonly float RearFromRoot;
        /// <summary>From the rear axle to the front and to the rear bumper, both positive.</summary>
        internal readonly float Front, Rear;
        internal readonly float HalfWidth;
        /// <summary>Middle of the wheel tracks from the car's centre line.</summary>
        internal readonly float HalfTrack;
        internal readonly float WheelRadius;
        internal readonly float Height;
        /// <summary>The tightest circle of the rear axle that is planned with: a little wider than full lock.</summary>
        internal readonly float MinRadius;

        /// <summary>The wheels as parts of the car: the game's own list has another name in 0.4.7 than in 0.4.8.</summary>
        internal static Wheel[] WheelsOf(LandVehicle car)
        {
            var found = car.GetComponentsInChildren<Wheel>(true);
            var wheels = new Wheel[found.Length];
            for (int i = 0; i < wheels.Length; i++) wheels[i] = found[i];
            return wheels;
        }

        /// <summary>0.4.7 lists the colliders of the driven wheels, 0.4.8 the wheels.</summary>
        internal static int DrivenOf(LandVehicle car)
        {
            object driven = GameCompat.Get<object>(car, "_driveWheels", "driveWheels");
            if (driven is Il2CppReferenceArray<Wheel> wheels) return wheels.Length;
            if (driven is Il2CppReferenceArray<WheelCollider> colliders) return colliders.Length;
            Core.Log.Warning("[CarShape] the driven wheels of " + car.VehicleCode + " cannot be read - two are assumed.");
            return 2;
        }

        /// <summary>The car's wheels, and how many of them the motor turns.</summary>
        internal readonly Wheel[] Wheels;
        internal readonly int Driven;

        internal CarShape(LandVehicle car)
        {
            Wheels = WheelsOf(car);
            Driven = DrivenOf(car);
            Transform t = car.transform;
            float front = float.MinValue, rear = float.MaxValue, track = 0f, radius = 0f;
            int n = 0;
            for (int i = 0; i < Wheels.Length; i++)
            {
                Wheel w = Wheels[i];
                if (w == null || w.wheelCollider == null) continue;
                Vector3 p = t.InverseTransformPoint(w.wheelCollider.transform.position);
                float scale = t.lossyScale.x;
                front = Mathf.Max(front, p.z * scale);
                rear = Mathf.Min(rear, p.z * scale);
                track += Mathf.Abs(p.x * scale);
                radius += w.wheelCollider.radius * w.wheelCollider.transform.lossyScale.x;
                n++;
            }
            Vector3 dims = car.BoundingBoxDimensions;
            Vector3 middle = t.InverseTransformPoint(car.boundingBox.transform.TransformPoint(car.boundingBox.center));
            if (n < 4 || front - rear < 1f)
            {
                Core.Log.Warning("[CarShape] " + car.VehicleName + " has " + n + " readable wheels - its axles are estimated from the body box.");
                front = middle.z + dims.z * 0.31f;
                rear = middle.z - dims.z * 0.31f;
                track = dims.x * 0.42f * Mathf.Max(1, n);
                radius = 0.35f * Mathf.Max(1, n);
                n = Mathf.Max(1, n);
            }
            Wheelbase = front - rear;
            RearFromRoot = rear;
            Front = middle.z + dims.z * 0.5f - rear;
            Rear = rear - (middle.z - dims.z * 0.5f);
            HalfWidth = dims.x * 0.5f;
            HalfTrack = track / n;
            WheelRadius = Mathf.Max(0.15f, radius / n);
            Height = Mathf.Max(1f, dims.y);
            MinRadius = Wheelbase / Mathf.Tan(Lock * Mathf.Deg2Rad) * 1.15f;
        }

        /// <summary>The car's pose: the rear axle on the car's root height, and where it faces on the ground plane.</summary>
        internal Pose At(LandVehicle car)
        {
            Transform t = car.transform;
            Vector3 f = t.forward; f.y = 0f; f.Normalize();
            Vector3 p = t.position + t.forward * RearFromRoot;
            return new Pose(p.x, p.z, Mathf.Atan2(f.x, f.z));
        }

        /// <summary>The pose of a car whose root stands at <paramref name="root"/> facing <paramref name="heading"/>.</summary>
        internal Pose FromRoot(Vector3 root, Vector3 heading)
        {
            heading.y = 0f; heading.Normalize();
            Vector3 p = root + heading * RearFromRoot;
            return new Pose(p.x, p.z, Mathf.Atan2(heading.x, heading.z));
        }

        public override string ToString() => "wheelbase " + Wheelbase.ToString("F2") + " m, " + (Front + Rear).ToString("F2") + " x " + (HalfWidth * 2f).ToString("F2")
            + " m, turns on " + MinRadius.ToString("F1") + " m";

        /// <summary>A player sitting in this car: their capsule stays a world object beside the seat, not a child of the car.</summary>
        internal static bool Aboard(Collider c, LandVehicle car)
        {
            var p = c.GetComponentInParent<Player>();
            if (p == null) return false;
            var v = p.CurrentVehicle;
            return v != null && v.gameObject == car.gameObject;
        }

        /// <summary>
        /// The container of the seated occupants' colliders, which 0.4.7 keeps outside the car's hierarchy, or null.
        /// 0.4.8 has no such container.
        /// </summary>
        internal static Transform Seated(LandVehicle car)
        {
            if (car == null || GameCompat.Is048) return null;
            Component c = GameCompat.Get<Component>(car, "HumanoidColliderContainer");
            return c != null ? c.transform : null;
        }
    }

    /// <summary>A rear axle on the ground plane and a heading in radians, 0 along +z, growing to the right like a compass.</summary>
    internal readonly struct Pose
    {
        internal readonly float X, Z, H;
        internal Pose(float x, float z, float h) { X = x; Z = z; H = h; }

        internal float Fx => MathF.Sin(H);
        internal float Fz => MathF.Cos(H);
        internal Vector3 Forward => new Vector3(Fx, 0f, Fz);
        internal Vector3 Right => new Vector3(Fz, 0f, -Fx);

        /// <summary>The point <paramref name="along"/> metres ahead of the rear axle and <paramref name="right"/> to its right.</summary>
        internal Vector3 Point(float along, float right, float y) =>
            new Vector3(X + Fx * along + Fz * right, y, Z + Fz * along - Fx * right);

        /// <summary>The pose after <paramref name="s"/> metres (negative: backwards) on a curve of curvature <paramref name="k"/>, right positive.</summary>
        internal Pose Move(float s, float k)
        {
            float turn = s * k, mid = H + turn * 0.5f;
            float chord = MathF.Abs(turn) < 1e-3f ? s : s * MathF.Sin(turn * 0.5f) / (turn * 0.5f);
            return new Pose(X + MathF.Sin(mid) * chord, Z + MathF.Cos(mid) * chord, Wrap(H + turn));
        }

        internal float DistanceTo(Pose o) => MathF.Sqrt((X - o.X) * (X - o.X) + (Z - o.Z) * (Z - o.Z));

        internal static float Wrap(float a)
        {
            while (a > MathF.PI) a -= 2f * MathF.PI;
            while (a < -MathF.PI) a += 2f * MathF.PI;
            return a;
        }
    }
}
