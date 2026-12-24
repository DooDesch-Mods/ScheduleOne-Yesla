using System;
using System.Collections.Generic;

namespace Yesla.Driving
{
    /// <summary>
    /// A way to drive, point by point for the rear axle: where it is, where the car faces, how much the way bends and how
    /// fast it may go there. Roads and parking manoeuvres are both tracks, so one controller drives them all. A track is
    /// driven in one direction; a manoeuvre with a change of direction is two tracks.
    /// </summary>
    internal class Track
    {
        /// <summary>Metres the car may cover while the wheels swing from one bend into the next, and the speed that is always allowed.</summary>
        private const float SwingMetres = 0.5f, SlowestSwing = 0.75f;

        /// <summary>+1 forwards, -1 backwards.</summary>
        internal int Dir = 1;
        internal Pose[] P = Array.Empty<Pose>();
        /// <summary>Distance driven to each point, in metres.</summary>
        internal float[] S = Array.Empty<float>();
        /// <summary>Curvature the wheels are set to there, right positive, whichever way the car moves.</summary>
        internal float[] K = Array.Empty<float>();
        /// <summary>Ground height.</summary>
        internal float[] Y = Array.Empty<float>();
        /// <summary>Highest speed at each point by itself, in m/s: bend, speed zone, tightness.</summary>
        internal float[] Limit = Array.Empty<float>();
        /// <summary>The speed that still lets the car slow down in time for everything after the point, in m/s.</summary>
        internal float[] V = Array.Empty<float>();
        /// <summary>Points that are final. A road keeps growing while the car is under way.</summary>
        internal int Count;
        /// <summary>Where the car has to be done, in metres from the start.</summary>
        internal float End;
        /// <summary>Speed at <see cref="End"/>, in m/s: above zero when the next track goes on in the same direction.</summary>
        internal float EndSpeed;

        internal float Length => Count > 0 ? S[Count - 1] : 0f;

        internal static Track From(List<Pose> poses, List<float> bends, float y, int dir, float speed, float wheelbase)
        {
            int n = poses.Count;
            var t = new Track { Dir = dir, P = poses.ToArray(), K = bends.ToArray(), S = new float[n], Y = new float[n], Limit = new float[n], V = new float[n], Count = n };
            for (int i = 0; i < n; i++)
            {
                if (i > 0) t.S[i] = t.S[i - 1] + t.P[i].DistanceTo(t.P[i - 1]);
                Pose p = t.P[i];
                GroundMap.Spot g = GroundMap.At(p.X, p.Z, y);
                if (!g.Hole && !g.Solid) y = g.Height;
                t.Y[i] = y;
                t.Limit[i] = speed;
            }
            // Where one bend follows another the wheels need a moment to swing over, and the car leaves the way meanwhile.
            for (int i = 1; i < n; i++)
            {
                float swing = MathF.Abs(MathF.Atan(wheelbase * t.K[i]) - MathF.Atan(wheelbase * t.K[i - 1])) * 57.3f;
                if (swing < 8f) continue;
                float slow = MathF.Max(SlowestSwing, SwingMetres * CarControl.WheelRate / swing);
                for (int m = 0; m < n; m++)
                    if (t.S[m] > t.S[i] - 0.5f && t.S[m] < t.S[i] + SwingMetres) t.Limit[m] = MathF.Min(t.Limit[m], slow);
            }
            t.End = t.Length;
            return t;
        }

        /// <summary>
        /// Works the braking back from <see cref="End"/>: nowhere faster than what <paramref name="brake"/> m/s² brings
        /// down in time.
        /// </summary>
        internal void Plan(float brake)
        {
            float v = EndSpeed;
            for (int i = Count - 1; i >= 0; i--)
            {
                float here = Limit[i];
                if (S[i] >= End) { V[i] = MathF.Min(here, EndSpeed); v = V[i]; continue; }
                float ds = (i + 1 < Count ? MathF.Min(S[i + 1], End) : End) - S[i];
                v = MathF.Min(here, MathF.Sqrt(v * v + 2f * brake * MathF.Max(0f, ds)));
                V[i] = v;
            }
        }

        /// <summary>The last point at or before <paramref name="s"/> and how far on towards the next one.</summary>
        internal int Index(float s, out float t)
        {
            t = 0f;
            if (Count < 2 || s <= 0f) return 0;
            int lo = 0, hi = Count - 1;
            if (s >= S[hi]) { t = 1f; return hi - 1; }
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (S[mid] <= s) lo = mid; else hi = mid;
            }
            t = (s - S[lo]) / MathF.Max(1e-4f, S[lo + 1] - S[lo]);
            return lo;
        }

        internal Pose PoseAt(float s)
        {
            if (Count < 2) return Count == 1 ? P[0] : default;
            int i = Index(s, out float t);
            Pose a = P[i], b = P[i + 1];
            return new Pose(a.X + (b.X - a.X) * t, a.Z + (b.Z - a.Z) * t, Pose.Wrap(a.H + Pose.Wrap(b.H - a.H) * t));
        }

        internal float Value(float[] of, float s)
        {
            if (Count < 2) return Count == 1 ? of[0] : 0f;
            int i = Index(s, out float t);
            return of[i] + (of[i + 1] - of[i]) * t;
        }

        /// <summary>
        /// Where along the track the pose is, searched from <paramref name="near"/> on, with the distance beside it (right
        /// positive) and the heading error in radians.
        /// </summary>
        internal float Project(Pose p, float near, float back, float ahead, out float beside, out float turned)
        {
            beside = 0f; turned = 0f;
            if (Count < 2) return 0f;
            int from = Index(near - back, out _), to = Math.Min(Count - 2, Index(near + ahead, out _));
            float best = float.MaxValue, at = near;
            for (int i = from; i <= to; i++)
            {
                float ax = P[i].X, az = P[i].Z, dx = P[i + 1].X - ax, dz = P[i + 1].Z - az;
                float len2 = dx * dx + dz * dz;
                float t = len2 < 1e-6f ? 0f : Math.Clamp(((p.X - ax) * dx + (p.Z - az) * dz) / len2, 0f, 1f);
                // Past the last point the car is still measured against the line's extension, or it would never arrive.
                float qx = p.X - (ax + dx * t), qz = p.Z - (az + dz * t);
                float d = qx * qx + qz * qz;
                if (d >= best) continue;
                best = d;
                at = S[i] + (S[i + 1] - S[i]) * t;
            }
            Pose on = PoseAt(at);
            float ox = p.X - on.X, oz = p.Z - on.Z;
            beside = ox * on.Fz - oz * on.Fx;
            turned = Pose.Wrap(p.H - on.H);
            float along = (ox * on.Fx + oz * on.Fz) * Dir;
            if (at >= Length - 1e-3f && along > 0f) at += along;
            else if (at <= 1e-3f && along < 0f) at += along;
            return at;
        }
    }
}
