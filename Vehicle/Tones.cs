using System;

namespace Yesla.Vehicle
{
    /// <summary>
    /// The cabin's tones, made here instead of recorded: three soft bells up when the car takes the wheel, a small
    /// fanfare when it has parked, two falling notes when it hands back.
    /// </summary>
    internal static class Tones
    {
        internal const string Engage = "tone_engage", Arrive = "tone_arrive", HandBack = "tone_handback";

        private const int Rate = 44100;

        /// <summary>The tone as samples, or null for a name that is none.</summary>
        internal static float[] Make(string name)
        {
            switch (name)
            {
                case Engage: return Play(0.95f, (0f, 523.25f, 0.5f), (0.11f, 659.25f, 0.5f), (0.22f, 987.77f, 0.7f));
                case Arrive: return Play(1.9f, (0f, 523.25f, 0.5f), (0.12f, 659.25f, 0.5f), (0.24f, 783.99f, 0.5f), (0.42f, 1046.5f, 0.8f), (0.42f, 1318.5f, 0.45f), (0.42f, 783.99f, 0.4f));
                case HandBack: return Play(0.8f, (0f, 587.33f, 0.6f), (0.14f, 440f, 0.7f));
                default: return null;
            }
        }

        private static float[] Play(float seconds, params (float at, float hz, float loud)[] notes)
        {
            var data = new float[(int)(seconds * Rate)];
            foreach (var (at, hz, loud) in notes)
            {
                int from = (int)(at * Rate);
                for (int i = from; i < data.Length; i++)
                {
                    float t = (i - from) / (float)Rate, w = 2f * MathF.PI * hz * t;
                    // A struck bell: the overtones die away faster than the note itself.
                    float s = MathF.Sin(w) * MathF.Exp(-4.2f * t) + 0.35f * MathF.Sin(2f * w) * MathF.Exp(-7f * t) + 0.12f * MathF.Sin(3.01f * w) * MathF.Exp(-12f * t);
                    data[i] += 0.42f * loud * MathF.Min(1f, t / 0.006f) * s;
                }
            }
            int fade = Rate / 20;
            for (int i = 0; i < data.Length; i++)
                data[i] = MathF.Tanh(data[i]) * MathF.Min(1f, (data.Length - 1 - i) / (float)fade);
            return data;
        }
    }
}
