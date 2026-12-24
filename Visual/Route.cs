using DooDesch.Localization;
using System.Collections.Generic;
using Il2CppScheduleOne.Vehicles;
using Yesla.Driving;
using P2 = System.Numerics.Vector2;
using P3 = System.Numerics.Vector3;

namespace Yesla.Visual
{
    internal enum NextStep { None, Left, Right, Arrive }

    /// <summary>What the visualisation's text shows, refreshed for every picture.</summary>
    internal struct VizInfo
    {
        internal float SpeedKmh, LimitKmh;
        internal int Cars, People;
        internal bool Driving;
        internal string State, Destination;
        internal float RouteMetres;
        internal NextStep Next;
        internal float NextMetres;
        /// <summary>There is a way to draw, and it ends in sight at <see cref="End"/>.</summary>
        internal bool HasBand, HasEnd;
        internal Vector3 End;
    }

    /// <summary>
    /// The blue route band and the next manoeuvre, from the way the car drives. The band is as wide as the
    /// car, starts under it, runs a fixed distance ahead and fades out over its last stretch, with arrows that lie still
    /// on the road; the next turn is the first bend of more than 40 degrees over 15 m of road.
    /// </summary>
    internal static class Route
    {
        private const float Lift = 0.06f;
        private const float Sample = 5f;
        private const float TurnAngle = 40f;
        private const float LookAhead = 600f;
        private const float StripStep = 1f;       // the band's resolution along the path
        private const float GlowWidth = 2.4f;     // the glow is this much wider than the band
        private const float FadeIn = 1.6f, FadeOut = 14f;
        private const float ArrowEvery = 3f, ArrowHalf = 0.52f, ArrowBack = 0.42f, ArrowThick = 0.34f;

        private static readonly List<P3> Strip = new List<P3>(), Ways = new List<P3>();

        private static readonly List<Vector3> Pts = new List<Vector3>();
        /// <summary>How far the car is along its way from its first point; the turn samples sit on a grid
        /// counted from there, so they stay put on the road while the car moves.</summary>
        private static float _carAlong;

        /// <summary>A different next step shows once it has been found this long in a row.</summary>
        private const float SwitchAfter = 0.75f;
        /// <summary>The shown turn still counts as on the path within this many metres of it.</summary>
        private const float OnPath = 4f;
        private static NextStep _shown, _pending;
        private static Vector3 _shownAt, _pendingAt;
        private static float _pendingSince;

        internal static VizInfo Update(LandVehicle car, Mesh band, Mesh glow, Mesh arrows, float ahead, float width)
        {
            var info = new VizInfo { State = StateText(car, out bool driving), Driving = driving };
            bool autopilotCar = Autopilot.DrivenCar != null && Autopilot.DrivenCar.Pointer == car.Pointer;
            info.Destination = (autopilotCar || Autopilot.State == DriveState.Ready) && Autopilot.Destination.HasValue ? Autopilot.DestinationLabel : string.Empty;

            Pts.Clear();
            List<Vector3> vp = Driver.Route(car, out _);
            if (vp != null && vp.Count >= 2)
            {
                Vector3 pos = car.transform.position;
                int seg = Closest(vp, pos, out float t);
                _carAlong = 0f;
                for (int i = 0; i < seg; i++) _carAlong += VizScene.Flat(vp[i + 1] - vp[i]).magnitude;
                _carAlong += VizScene.Flat(vp[seg + 1] - vp[seg]).magnitude * t;
                Pts.Add(Vector3.Lerp(vp[seg], vp[seg + 1], t));
                for (int i = seg + 1; i < vp.Count; i++) Pts.Add(vp[i]);
            }

            float total = 0f;
            for (int i = 0; i + 1 < Pts.Count; i++) total += VizScene.Flat(Pts[i + 1] - Pts[i]).magnitude;
            info.HasBand = BuildBand(band, glow, arrows, ahead, width);
            info.RouteMetres = total;
            NextTurn(ref info, total);
            info.HasEnd = (autopilotCar || Autopilot.State == DriveState.Ready) && Autopilot.Destination.HasValue && Pts.Count > 0 && total < ahead + 20f;
            if (info.HasEnd) info.End = Pts[Pts.Count - 1];
            return info;
        }

        /// <summary>
        /// Strips along the path, one row a metre. V is how much of the strip shows there, so both ends come in and go
        /// out softly. The arrows count from the start of the path, not from the car, so the car drives over them.
        /// </summary>
        private static bool BuildBand(Mesh band, Mesh glow, Mesh arrows, float ahead, float width)
        {
            Strip.Clear();
            Ways.Clear();
            float walked = 0f, next = 0f;
            for (int i = 0; i + 1 < Pts.Count && next <= ahead; i++)
            {
                P3 a = Sheet.Of(Pts[i]), b = Sheet.Of(Pts[i + 1]);
                float len = Level(b - a).Length();
                while (next <= walked + len && next <= ahead)
                {
                    P3 p = P3.Lerp(a, b, len < 0.001f ? 0f : (next - walked) / len);
                    p.Y += Lift;
                    Strip.Add(p);
                    next += StripStep;
                }
                walked += len;
            }
            if (Strip.Count < 3) return false;
            int last = Strip.Count - 1;
            for (int i = 0; i <= last; i++)
            {
                P3 d = Level(Strip[Math.Min(i + 1, last)] - Strip[Math.Max(i - 1, 0)]);
                Ways.Add(d.LengthSquared() > 1e-6f ? P3.Normalize(d) : i > 0 ? Ways[i - 1] : P3.UnitZ);
            }
            Ribbon(width).To(band);
            Ribbon(width * GlowWidth).To(glow);

            var s = new Sheet();
            float full = last * StripStep;
            for (float m = ArrowEvery - _carAlong % ArrowEvery; m < full - 0.5f; m += ArrowEvery)
            {
                int i = Math.Min((int)(m / StripStep), last - 1);
                P3 tip = P3.Lerp(Strip[i], Strip[i + 1], m / StripStep - i), d = Ways[i], side = new P3(d.Z, 0f, -d.X), thick = d * ArrowThick;
                var show = new P2(0.5f, Shown(m, full));
                for (int k = -1; k <= 1; k += 2)
                {
                    P3 wing = tip + side * (ArrowHalf * k) - d * ArrowBack;
                    s.Four(tip - thick, tip, wing - thick, wing);
                    for (int q = 0; q < 4; q++) s.Uv.Add(show);
                }
            }
            s.To(arrows);
            return true;
        }

        private static float Shown(float metres, float full) =>
            Math.Clamp(MathF.Min(metres / FadeIn, (full - metres) / MathF.Min(FadeOut, full / 3f)), 0.03f, 0.97f);

        private static Sheet Ribbon(float width)
        {
            var s = new Sheet();
            float full = (Strip.Count - 1) * StripStep;
            for (int i = 0; i < Strip.Count; i++)
            {
                P3 h = new P3(Ways[i].Z, 0f, -Ways[i].X) * (width * 0.5f);
                float v = Shown(i * StripStep, full);
                s.V.Add(Strip[i] - h); s.V.Add(Strip[i] + h);
                s.Uv.Add(new P2(0f, v)); s.Uv.Add(new P2(1f, v));
                if (i == 0) continue;
                int k = i * 2;
                s.T.Add(k - 2); s.T.Add(k); s.T.Add(k - 1);
                s.T.Add(k - 1); s.T.Add(k); s.T.Add(k + 1);
            }
            return s;
        }

        private static P3 Level(P3 v) { v.Y = 0f; return v; }

        private static string StateText(LandVehicle car, out bool driving)
        {
            driving = Autopilot.DrivenCar != null && Autopilot.DrivenCar.Pointer == car.Pointer;
            if (driving) return Autopilot.State == DriveState.Parking ? L10n.T("Parking") : L10n.T("Assisted Driving");
            switch (Autopilot.State)
            {
                case DriveState.Ready: return L10n.T("Ready");
                case DriveState.Arrived: return L10n.T("Arrived");
                case DriveState.Aborted: return L10n.T("Driver in control");
                default: return string.Empty;
            }
        }

        private static readonly List<Vector3> Samples = new List<Vector3>();

        /// <summary>
        /// Walks the path in 5 m steps and finds the first bend sharp enough to call a turn, then holds what is shown
        /// until a different answer has stood for <see cref="SwitchAfter"/>: a bend right at the 40 degree line, or a
        /// path the road AI recalculates, otherwise flips the arrow from frame to frame.
        /// </summary>
        private static void NextTurn(ref VizInfo info, float total)
        {
            Find(total, out NextStep next, out Vector3 at);
            bool same = next == _shown && (next == NextStep.None || VizScene.Flat(at - _shownAt).magnitude < 3f * Sample);
            if (!same && _shown != NextStep.None && ShownAhead(out float shownMetres))
            {
                bool stillPending = next == _pending && (next == NextStep.None || VizScene.Flat(at - _pendingAt).magnitude < 3f * Sample);
                if (!stillPending) { _pending = next; _pendingAt = at; _pendingSince = Time.unscaledTime; }
                if (Time.unscaledTime - _pendingSince < SwitchAfter)
                {
                    info.Next = _shown;
                    info.NextMetres = _shown == NextStep.Arrive ? total : shownMetres;
                    return;
                }
            }
            _shown = next;
            _shownAt = at;
            _pending = next;
            _pendingAt = at;
            info.Next = next;
            info.NextMetres = next == NextStep.None ? 0f : next == NextStep.Arrive ? total : Metres(at);
        }

        /// <summary>The first bend of <see cref="TurnAngle"/> or more within <see cref="LookAhead"/>, or the end of the
        /// route when it is that close. Samples sit every <see cref="Sample"/> metres counted from the path's start.</summary>
        private static void Find(float total, out NextStep next, out Vector3 at)
        {
            next = NextStep.None;
            at = Vector3.zero;
            if (Pts.Count < 2) return;
            Samples.Clear();
            float carry = _carAlong % Sample;
            for (int i = 0; i + 1 < Pts.Count && Samples.Count * Sample < LookAhead; i++)
            {
                Vector3 a = Pts[i], b = Pts[i + 1];
                float len = VizScene.Flat(b - a).magnitude;
                float step = Sample - carry;
                while (step <= len) { Samples.Add(Vector3.Lerp(a, b, step / len)); step += Sample; }
                carry = len - (step - Sample);
            }
            for (int k = 1; k + 2 < Samples.Count; k++)
            {
                float angle = Vector3.SignedAngle(VizScene.Flat(Samples[k] - Samples[k - 1]), VizScene.Flat(Samples[k + 2] - Samples[k + 1]), Vector3.up);
                if (Mathf.Abs(angle) < TurnAngle) continue;
                next = angle > 0f ? NextStep.Right : NextStep.Left;
                at = Vector3.Lerp(Samples[k], Samples[k + 1], 0.5f);
                return;
            }
            if (total < LookAhead) { next = NextStep.Arrive; at = Pts[Pts.Count - 1]; }
        }

        /// <summary>Whether the shown step's point is still ahead on the path, and how far along it.</summary>
        private static bool ShownAhead(out float metres)
        {
            metres = 0f;
            if (_shown == NextStep.Arrive) return Pts.Count >= 2;
            metres = Metres(_shownAt, out float side);
            return metres > 0.5f && side < OnPath;
        }

        private static float Metres(Vector3 p) => Metres(p, out _);

        /// <summary>Distance along the path from the car to the point nearest <paramref name="p"/>.</summary>
        private static float Metres(Vector3 p, out float side)
        {
            float walked = 0f, along = 0f, best = float.MaxValue;
            for (int i = 0; i + 1 < Pts.Count && walked < LookAhead; i++)
            {
                Vector3 a = VizScene.Flat(Pts[i]), ab = VizScene.Flat(Pts[i + 1] - Pts[i]);
                float l = ab.sqrMagnitude;
                float k = l < 0.0001f ? 0f : Mathf.Clamp01(Vector3.Dot(VizScene.Flat(p) - a, ab) / l);
                float d = (a + ab * k - VizScene.Flat(p)).magnitude;
                if (d < best) { best = d; along = walked + Mathf.Sqrt(l) * k; }
                walked += Mathf.Sqrt(l);
            }
            side = best;
            return along;
        }

        private static int Closest(List<Vector3> vp, Vector3 p, out float t)
        {
            int best = 0;
            float bestD = float.MaxValue;
            t = 0f;
            for (int i = 0; i + 1 < vp.Count; i++)
            {
                Vector3 a = vp[i], ab = vp[i + 1] - a;
                float l = ab.sqrMagnitude;
                float k = l < 0.0001f ? 0f : Mathf.Clamp01(Vector3.Dot(p - a, ab) / l);
                float d = (a + ab * k - p).sqrMagnitude;
                if (d < bestD) { bestD = d; best = i; t = k; }
            }
            return best;
        }
    }
}
