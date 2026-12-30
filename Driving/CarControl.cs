using System;
using System.Collections.Generic;
using Il2CppScheduleOne.Vehicles;

namespace Yesla.Driving
{
    /// <summary>
    /// Turns "this much acceleration, this much steering" into the car's own throttle and wheel angle.
    ///
    /// Throttle and brake are worked out from the car's torque and brake curves, so the same request gives the same
    /// acceleration at any speed and on a tuned car. What the wheels add on their own - drag, a slope, the bite of
    /// the brake - is evened out on the car's body in every physics step, and its lasting part is learned into the pedal.
    /// Below 4 km/h the game drives a negative throttle backwards instead of braking, so there the body does it alone.
    /// </summary>
    internal sealed class CarControl
    {
        private const float BodyBrakeBelow = 1.25f;      // m/s, just above the game's 4 km/h
        internal const float WheelRate = 110f;            // degrees a second
        private const float Coast = 0.35f;               // m/s² that are let go instead of touching a pedal
        private const float Rolling = 1.3f;              // m/s² the car loses with no pedal at all, where learning starts
        private const float Learn = 0.8f;                // how fast the pedal takes over what the body has to add, per second
        private const float Tight = 12f;                 // share of a speed error that is evened out, per second
        private const float Lead = 0.35f;                // m/s the wanted speed may run ahead of or behind the car
        private const float MostBrakeHelp = 7f, MostPushHelp = 4f;   // m/s²

        /// <summary>
        /// How much more the wheels have to turn than the bend alone asks for, per (m/s)²: the tyres slip more the harder
        /// a bend is taken. Measured on the Yesla; without it Mad Max ran 0.6 m wide and met the lamp posts.
        /// </summary>
        private const float Understeer = 0.0035f;

        private readonly CarShape _shape;
        private float _accel, _ask, _jerk, _run, _extra = Rolling, _angle;
        private bool _running, _hold;
        private int _pedal, _dir;
        private readonly List<Collider> _body = new List<Collider>();
        private bool _clears;

        internal CarControl(CarShape shape) { _shape = shape; }

        /// <summary>The acceleration asked for last, in driving direction.</summary>
        internal float Accel => _accel;
        internal float WheelAngle => _angle;
        internal float Learned => _extra;

        internal void Take(LandVehicle car)
        {
            car.overrideControls = true;
            car.OverrideMaxSteerAngle(CarShape.Lock);
            _angle = Mathf.Clamp(car.CurrentSteerAngle, -CarShape.Lock, CarShape.Lock);
            // Only the car's own layer: a passenger sits in it too, and must not fall through the ground after getting out.
            foreach (Collider c in car.GetComponentsInChildren<Collider>())
                if (!c.isTrigger && c.gameObject.layer == car.gameObject.layer && c.TryCast<WheelCollider>() == null) _body.Add(c);
        }

        /// <summary>
        /// The wheels carry the car, and its low nose may pass through a rise in the terrain: at the end of the north
        /// bridge it dug in and held the car. A car that tips over needs the ground under its body again.
        /// </summary>
        private void Clear(bool on)
        {
            if (on == _clears) return;
            _clears = on;
            foreach (TerrainCollider ground in UnityEngine.Object.FindObjectsOfType<TerrainCollider>())
                foreach (Collider c in _body) if (c != null) Physics.IgnoreCollision(c, ground, on);
        }

        internal void Release(LandVehicle car)
        {
            if (car == null) return;
            Clear(false);
            car.throttleOverride = 0f;
            car.steerOverride = 0f;
            car.ResetMaxSteerAngle();
            car.overrideControls = false;
        }

        /// <summary>
        /// Wheel angle for the rear axle to follow a track: the bend of the way itself plus what brings the car back onto
        /// it. The correction is laid out over distance, not time, so it is as calm at 5 km/h as at 50.
        /// </summary>
        internal float Aim(float bend, float beside, float turned, float v, int dir)
        {
            float reach = Mathf.Clamp(1.7f + 0.45f * MathF.Abs(v), 1.7f, 9f);
            beside = Mathf.Clamp(beside, -reach * 0.5f, reach * 0.5f);
            // Backwards the car runs against its heading, which turns the sign of what the offset needs.
            float k = bend * (1f + Understeer * v * v) * MathF.Cos(turned) / MathF.Max(0.3f, 1f - bend * beside)
                    - dir * 1.9f / reach * MathF.Sin(turned)
                    - beside / (reach * reach);
            return Mathf.Clamp(Mathf.Atan(_shape.Wheelbase * k) * Mathf.Rad2Deg, -CarShape.Lock, CarShape.Lock);
        }

        internal void Steer(LandVehicle car, float bend, float beside, float turned, float v, int dir, float dt) =>
            Turn(car, Aim(bend, beside, turned, v, dir), dt);

        internal void Turn(LandVehicle car, float degrees, float dt)
        {
            _angle = Mathf.MoveTowards(_angle, degrees, WheelRate * dt);
            car.steerOverride = _angle / MathF.Max(1f, car.ActualMaxSteeringAngle);
        }

        /// <param name="accel">Wanted acceleration in driving direction, m/s².</param>
        /// <param name="jerk">How fast the acceleration may change, m/s³.</param>
        internal void Push(float accel, float jerk, int dir)
        {
            _hold = false;
            _ask = accel;
            _jerk = jerk;
            if (dir == _dir) return;
            _dir = dir;
            _running = false;
        }

        /// <summary>Stands still, against a slope as well.</summary>
        internal void Hold(LandVehicle car)
        {
            _hold = true;
            _accel = _ask = 0f;
            car.throttleOverride = 0f;
        }

        /// <summary>
        /// One physics step. The pedals do the work they can, and the difference to the speed the car should have now is
        /// taken off or added on its body: the wheels grab in jerks when a brake sets in, and a long frame would hold
        /// a pedal far too long.
        /// </summary>
        internal void Step(LandVehicle car, float dt)
        {
            Rigidbody rb = car.Rb;
            Clear(car.transform.up.y > 0.8f);
            if (_dir == 0 || rb == null || rb.isKinematic) { _running = false; return; }
            if (_hold) { _running = false; Slow(rb, 6f * dt); return; }
            Vector3 f = car.transform.forward;
            float flat = MathF.Sqrt(f.x * f.x + f.z * f.z);
            if (flat < 0.3f) { _running = false; return; }
            float fx = f.x / flat * _dir, fz = f.z / flat * _dir;
            Vector3 vel = rb.velocity;
            float v = vel.x * fx + vel.z * fz;
            if (!_running) { _run = v; _running = true; }

            // Letting go of the brake is quicker than getting onto it, so a stop does not come out short.
            _accel = Mathf.MoveTowards(_accel, _ask, (_accel < 0f && _ask > _accel ? MathF.Max(_jerk, 12f) : _jerk) * dt);
            _run += _accel * dt;
            if (_accel <= 0f && _run < 0f && v > -0.05f) _run = 0f;
            // A car held up by something does not store up speed for later.
            _run = Math.Clamp(_run, v - Lead, v + Lead);
            Pedal(car, rb.mass, v);

            int grip = 0;
            foreach (Wheel w in _shape.Wheels) if (w != null && w.wheelCollider != null && w.wheelCollider.isGrounded) grip++;
            if (grip < 2) return;
            float help = Math.Clamp((_run - v) * Tight, -MostBrakeHelp, MostPushHelp);
            _extra = Math.Clamp(_extra + help * Learn * dt, -2.5f, 3.5f);
            rb.velocity = new Vector3(vel.x + fx * help * dt, vel.y, vel.z + fz * help * dt);
        }

        private void Pedal(LandVehicle car, float mass, float v)
        {
            float need = _accel + _extra, pedal;
            if (v < BodyBrakeBelow && _accel < 0f) { _pedal = -1; pedal = 0f; }
            else if (_pedal >= 0 && need < 0f && need > -Coast) pedal = 0f;
            else if (_pedal < 0 && need > 0f && need < Coast * 0.5f) pedal = 0f;
            // Nobody steps on the power to slow down less: a car that slows and drags too much is only let roll.
            else if (_accel < -0.15f && need > 0f) pedal = 0f;
            else
            {
                _pedal = need >= 0f ? 1 : -1;
                float kmh = MathF.Abs(v) * 3.6f;
                if (need >= 0f)
                {
                    float torque = car.motorTorque.Evaluate(_dir > 0 ? kmh : kmh / MathF.Max(0.05f, car.reverseMultiplier));
                    float most = torque * car.diffGearing * 0.5f * Math.Max(1, _shape.Driven) / _shape.WheelRadius / mass;
                    pedal = most > 0.01f ? need / most : 1f;
                }
                else
                {
                    float torque = car.brakeForce.Evaluate(Mathf.Clamp01(kmh / MathF.Max(1f, car.TopSpeed))) * car.BrakeForceMultiplier * _shape.Wheels.Length;
                    pedal = torque > 0.01f ? need * _shape.WheelRadius / torque : -1f;
                }
            }
            car.throttleOverride = Math.Clamp(pedal, -1f, 1f) * _dir;
        }

        private static void Slow(Rigidbody rb, float by)
        {
            Vector3 v = rb.velocity;
            Vector3 flat = Vector3.MoveTowards(new Vector3(v.x, 0f, v.z), Vector3.zero, by);
            rb.velocity = new Vector3(flat.x, v.y, flat.z);
            if (flat.sqrMagnitude < 0.04f) rb.angularVelocity = Vector3.MoveTowards(rb.angularVelocity, Vector3.zero, by * 2f);
        }
    }
}
