using System;
using Il2CppScheduleOne.Vehicles;

namespace Yesla.Driving
{
    /// <summary>
    /// Turns "this much acceleration, this much steering" into the car's own throttle and wheel angle.
    ///
    /// Throttle and brake are worked out from the car's torque and brake curves, so the same request gives the same
    /// acceleration at any speed and on a tuned car; what is left over (a slope, drag) is learned while driving. Below
    /// 4 km/h the game drives a negative throttle backwards instead of braking, so the last bit of a stop and standing
    /// still are done on the car's body.
    /// </summary>
    internal sealed class CarControl
    {
        private const float BodyBrakeBelow = 1.25f;      // m/s, just above the game's 4 km/h
        private const float WheelRate = 110f;            // degrees a second
        private const float Coast = 0.35f;               // m/s² that are let go instead of touching a pedal

        private readonly CarShape _shape;
        private float _accel, _extra, _angle, _lastV;
        private int _pedal;

        internal CarControl(CarShape shape) { _shape = shape; }

        /// <summary>The acceleration asked for last, in driving direction.</summary>
        internal float Accel => _accel;
        internal float WheelAngle => _angle;

        internal void Take(LandVehicle car)
        {
            car.overrideControls = true;
            car.OverrideMaxSteerAngle(CarShape.Lock);
            _angle = Mathf.Clamp(car.CurrentSteerAngle, -CarShape.Lock, CarShape.Lock);
        }

        internal static void Release(LandVehicle car)
        {
            if (car == null) return;
            car.throttleOverride = 0f;
            car.steerOverride = 0f;
            car.ResetMaxSteerAngle();
            car.overrideControls = false;
        }

        /// <summary>
        /// Wheel angle for the rear axle to follow a track: the bend of the way itself plus what brings the car back onto
        /// it. The correction is laid out over distance, not time, so it is as calm at 5 km/h as at 50.
        /// </summary>
        internal void Steer(LandVehicle car, float bend, float beside, float turned, float v, int dir, float dt)
        {
            float reach = Mathf.Clamp(1.7f + 0.45f * MathF.Abs(v), 1.7f, 9f);
            beside = Mathf.Clamp(beside, -reach * 0.5f, reach * 0.5f);
            // Backwards the car runs against its heading, which turns the sign of what the offset needs.
            float k = bend * MathF.Cos(turned) / MathF.Max(0.3f, 1f - bend * beside)
                    - dir * 1.9f / reach * MathF.Sin(turned)
                    - beside / (reach * reach);
            float want = Mathf.Clamp(Mathf.Atan(_shape.Wheelbase * k) * Mathf.Rad2Deg, -CarShape.Lock, CarShape.Lock);
            Turn(car, want, dt);
        }

        internal void Turn(LandVehicle car, float degrees, float dt)
        {
            _angle = Mathf.MoveTowards(_angle, degrees, WheelRate * dt);
            car.steerOverride = _angle / MathF.Max(1f, car.ActualMaxSteeringAngle);
        }

        /// <param name="v">Speed in driving direction, m/s.</param>
        /// <param name="accel">Wanted acceleration in driving direction, m/s².</param>
        /// <param name="jerk">How fast the acceleration may change, m/s³.</param>
        internal void Push(LandVehicle car, float v, float accel, float jerk, int dir, float dt)
        {
            if (dt <= 0f) return;
            float was = _accel;
            // Letting go of the brake to a stop is quicker than getting onto it; a stop must not overshoot.
            _accel = Mathf.MoveTowards(_accel, accel, jerk * dt);
            float got = (v - _lastV) / dt;
            _lastV = v;
            if (MathF.Abs(v) > BodyBrakeBelow && MathF.Abs(got) < 12f)
                _extra = Mathf.Clamp(_extra + (was - got) * dt * 0.6f, -2.5f, 2.5f);
            else _extra = Mathf.MoveTowards(_extra, 0f, dt);

            if (v < BodyBrakeBelow && _accel < 0f)
            {
                car.throttleOverride = 0f;
                _pedal = -1;
                Slow(car, -_accel * dt);
                return;
            }
            float need = _accel + _extra;
            if (_pedal >= 0 && need < 0f && need > -Coast && accel > -Coast) { car.throttleOverride = 0f; return; }
            if (_pedal < 0 && need > 0f && need < Coast * 0.5f) { car.throttleOverride = 0f; return; }
            _pedal = need >= 0f ? 1 : -1;
            float mass = car.Rb.mass, kmh = MathF.Abs(v) * 3.6f, pedal;
            if (need >= 0f)
            {
                float torque = car.motorTorque.Evaluate(dir > 0 ? kmh : kmh / MathF.Max(0.05f, car.reverseMultiplier));
                float most = torque * car.diffGearing * 0.5f * Math.Max(1, car.driveWheels.Length) / _shape.WheelRadius / mass;
                pedal = most > 0.01f ? need / most : 1f;
            }
            else
            {
                float torque = car.brakeForce.Evaluate(Mathf.Clamp01(kmh / MathF.Max(1f, car.TopSpeed))) * car.BrakeForceMultiplier * car.wheels.Count;
                pedal = torque > 0.01f ? need * _shape.WheelRadius / torque : -1f;
            }
            car.throttleOverride = Mathf.Clamp(pedal, -1f, 1f) * dir;
        }

        /// <summary>Stands still, against a slope as well.</summary>
        internal void Hold(LandVehicle car, float dt)
        {
            _accel = 0f; _extra = 0f; _lastV = 0f; _pedal = 0;
            car.throttleOverride = 0f;
            Slow(car, 6f * dt);
        }

        private static void Slow(LandVehicle car, float by)
        {
            Rigidbody rb = car.Rb;
            if (rb == null || rb.isKinematic) return;
            Vector3 v = rb.velocity;
            Vector3 flat = Vector3.MoveTowards(new Vector3(v.x, 0f, v.z), Vector3.zero, by);
            rb.velocity = new Vector3(flat.x, v.y, flat.z);
            if (flat.sqrMagnitude < 0.04f) rb.angularVelocity = Vector3.MoveTowards(rb.angularVelocity, Vector3.zero, by * 2f);
        }
    }
}
