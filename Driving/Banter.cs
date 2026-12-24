using System;
using System.Collections.Generic;
using System.Globalization;
using DooDesch.Localization;
using Il2CppScheduleOne.Vehicles;
using Yesla.Net;
using Yesla.Vehicle;

namespace Yesla.Driving
{
    internal enum Topic { Engage, EngageMad, Red, RedMad, Traffic, Person, Pass, Police, Park, Cruise, Takeover, Rating, RatingKerb, Stuck }

    /// <summary>
    /// What the car has to say about its own driving: a dry line on the driving display now and then, and five stars for
    /// itself at the end. The peer that drives picks the line; everyone sitting in the car reads it in their own
    /// language and hears the tone that goes with it.
    /// </summary>
    internal static class Banter
    {
        private static readonly Dictionary<Topic, string[]> Lines = new Dictionary<Topic, string[]>
        {
            [Topic.Engage] = new[]
            {
                "Hands off. I've watched videos about this.",
                "Relax. I've done this almost twice.",
                "Full Self-Confidence: on.",
                "I'll take it from here. You were the weak point.",
            },
            [Topic.EngageMad] = new[]
            {
                "Seat belt. I'm not asking.",
                "Speed limits are a mindset.",
            },
            [Topic.Red] = new[]
            {
                "I could make this. I'm choosing not to.",
                "Red is just green on low battery.",
                "Waiting. Majestically.",
            },
            [Topic.RedMad] = new[]
            {
                "Red light? I saw a suggestion.",
                "Nobody there. Basically green.",
            },
            [Topic.Traffic] = new[]
            {
                "The human ahead is buffering.",
                "Behind a car with a steering wheel and feelings.",
            },
            [Topic.Person] = new[]
            {
                "Pedestrian detected. The feeling is not mutual.",
                "I'll wait. My patience is a paid feature.",
                "Unknown object. Possibly a customer.",
            },
            [Topic.Pass] = new[]
            {
                "Going around. Some of us have places to be.",
                "Obstacle solved. You're welcome.",
            },
            [Topic.Police] = new[]
            {
                "Act normal. I'm recording everything.",
                "Officer, I'm just the car.",
            },
            [Topic.Park] = new[]
            {
                "Watch closely. This is art.",
                "Parking. Please hold your applause.",
                "That spot and I have chemistry.",
            },
            [Topic.Cruise] = new[]
            {
                "Zero crashes in the last few minutes.",
                "I named this road after myself.",
                "Eyes on the road. One of us should.",
                "My lawyer says you are still the driver.",
            },
            [Topic.Takeover] = new[]
            {
                "Fine. You drive. I'll take notes.",
                "Interesting choice. Logged.",
                "Your turn. Try to keep my average.",
            },
            [Topic.Rating] = new[]
            {
                "\"Flawless.\" - me",
                "\"Best driver in this car.\" - me",
                "\"Would ride with me again.\" - me",
                "\"No scratches I'd admit to.\" - me",
            },
            [Topic.RatingKerb] = new[]
            {
                "\"The kerb is a premium spot.\" - me",
            },
            [Topic.Stuck] = new[]
            {
                "This is exactly where I wanted to stop.",
            },
        };

        /// <summary>Between two lines about the drive, in seconds; the start, the end and a takeover always speak.</summary>
        private const float Quiet = 16f;
        private const float LineSeconds = 5f, RatingSeconds = 8f;
        /// <summary>This long without anything to report the car talks about itself.</summary>
        private const float Bored = 35f;

        private static readonly Dictionary<Topic, int> LastPick = new Dictionary<Topic, int>();
        private static float _saidAt = -100f, _why;
        private static string _reason = string.Empty;
        private static bool _spoken;
        private static int _reds;

        /// <summary>The line on the display right now, or empty.</summary>
        internal static string Text { get; private set; } = string.Empty;
        /// <summary>The line is the car's own review and comes with its five stars.</summary>
        internal static bool Stars { get; private set; }
        private static float _until;

        internal static bool Showing => Text.Length > 0 && Time.unscaledTime < _until;

        /// <summary>From OnUpdate, on the peer whose player is being driven.</summary>
        internal static void Tick()
        {
            LandVehicle car = Autopilot.DrivenCar;
            Drive drive = Driver.Of(car);
            if (drive == null) { _reason = string.Empty; _reds = 0; return; }
            if (drive.RedsRun > _reds) { _reds = drive.RedsRun; Say(car, Topic.RedMad); return; }
            string why = drive.Why;
            if (why != _reason) { _reason = why; _why = Time.time; _spoken = false; }
            if (_spoken || Time.time - _saidAt < Quiet) return;
            float since = Time.time - _why;
            bool still = Mathf.Abs(car.Speed_Kmh) < 1f;
            Topic? topic = null;
            if (why == "red light") { if (still && since > 2.5f) topic = Topic.Red; }
            else if (why == "police") { if (still) topic = Topic.Police; }
            else if (why == "going round") topic = Topic.Pass;
            else if (why == "parking") topic = Topic.Park;
            else if (why.StartsWith("somebody", StringComparison.Ordinal)) { if (still && since > 1.5f) topic = Topic.Person; }
            else if (why.StartsWith("behind", StringComparison.Ordinal)) { if (still && since > 3f) topic = Topic.Traffic; }
            else if (Time.time - _saidAt > Bored) topic = Topic.Cruise;
            if (topic == null) return;
            _spoken = true;
            Say(car, topic.Value);
        }

        /// <summary>Picks a line, another one than last time, and shows it to everyone in the car.</summary>
        internal static void Say(LandVehicle car, Topic topic)
        {
            if (car == null) return;
            _saidAt = Time.time;
            int count = Lines[topic].Length, pick = UnityEngine.Random.Range(0, count);
            if (count > 1 && LastPick.TryGetValue(topic, out int last) && pick == last) pick = (pick + 1) % count;
            LastPick[topic] = pick;
            string id = Fleet.NetId(car).ToString(CultureInfo.InvariantCulture), n = pick.ToString(CultureInfo.InvariantCulture);
            Show(topic, pick);
            // The host passes it on; the car itself already said it here.
            YeslaNet.ToHost("req.say", id, Fleet.MyCode(), topic.ToString(), n);
        }

        /// <summary>Somebody else's drive: shown when the local player sits in that car.</summary>
        internal static void Apply(string idText, string from, string topicText, string pickText)
        {
            if (from == Fleet.MyCode()) return;
            if (!int.TryParse(idText, out int id) || !Enum.TryParse(topicText, out Topic topic) || !int.TryParse(pickText, out int pick) || pick < 0 || pick >= Lines[topic].Length)
            {
                Core.Log.Warning("[Banter] unreadable line '" + idText + "' '" + topicText + "' '" + pickText + "'.");
                return;
            }
            LandVehicle mine = Autopilot.CurrentCar();
            if (mine == null || Fleet.NetId(mine) != id) return;
            Show(topic, pick);
        }

        private static void Show(Topic topic, int pick)
        {
            Text = L10n.T(Lines[topic][pick]);
            Stars = topic == Topic.Rating || topic == Topic.RatingKerb;
            _until = Time.unscaledTime + (Stars ? RatingSeconds : LineSeconds);
            Core.Log.Msg("[Banter] " + topic + ": " + Text);
            string tone = Stars ? Tones.Arrive : topic == Topic.Engage || topic == Topic.EngageMad ? Tones.Engage : topic == Topic.Takeover || topic == Topic.Stuck ? Tones.HandBack : null;
            if (tone != null && !Clips.PlayCabin(tone, 0.6f)) Core.Log.Warning("[Banter] the tone '" + tone + "' did not play.");
        }

#if DEBUG
        /// <summary>Console: shows one line now, by topic and number, without anybody driving.</summary>
        internal static string Preview(string topicText, int pick)
        {
            if (!Enum.TryParse(topicText, true, out Topic topic)) return "no topic '" + topicText + "' - " + string.Join(", ", Enum.GetNames(typeof(Topic)));
            Show(topic, Mathf.Clamp(pick, 0, Lines[topic].Length - 1));
            return topic + ": " + Text;
        }

        /// <summary>Console: the lines that do not fit their card in the current language, or that have no translation.</summary>
        internal static string CheckFit()
        {
            int count = 0, same = 0;
            var bad = new List<string>();
            foreach (var topic in Lines)
                foreach (string line in topic.Value)
                {
                    count++;
                    string text = L10n.T(line);
                    if (text == line) same++;
                    if (!Visual.VizOverlay.LineFits(text, topic.Key == Topic.Rating || topic.Key == Topic.RatingKerb)) bad.Add(text);
                }
            return count + " lines, " + same + " as in English, " + bad.Count + " too long" + (bad.Count > 0 ? ": " + string.Join(" / ", bad) : "");
        }
#endif

        internal static void Reset()
        {
            Text = string.Empty;
            Stars = false;
            _reason = string.Empty;
            _saidAt = -100f;
            _reds = 0;
        }
    }
}
