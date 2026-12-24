using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Il2CppScheduleOne.Map.Infrastructure;
using Il2CppScheduleOne.NPCs;
using Il2CppScheduleOne.Vehicles;
using Il2CppTMPro;
using Yesla.Driving;
using UnityEngine.Rendering.Universal;
using P2 = System.Numerics.Vector2;
using P3 = System.Numerics.Vector3;

namespace Yesla.Visual
{
    /// <summary>
    /// The driving visualisation: a dark model street seen from behind and above, with the way ahead as a glowing band.
    /// What stands in that way turns orange and gets a ring. The picture is drawn into a texture that feeds the HUD
    /// panel, the full-screen view and the car's centre screen.
    ///
    /// Nothing of it exists in the game world. Each frame reads where the cars and people really are, follows them
    /// with a short lag that swallows the steps of the physics, and draws them with <see cref="VizPaint"/>.
    /// </summary>
    internal static class VizScene
    {
        /// <summary>The layer of the text objects, which the player's camera does not draw ("RuntimePreviewGeneration").</summary>
        internal const int Layer = 20;
        internal const float Aspect = 1.284f;

        private const float FrameInterval = 1f / 60f;
        private const float Range = 70f;
        private const float LightRange = 45f;
        private const float LightCone = 0.75f;   // cosine: about 40 degrees either side of straight ahead
        private const float RoadRadius = 110f;
        private const float RoadRebuildAfter = 30f;
        private const float BuildingRadius = 80f;
        private const float RouteAhead = 60f;
        private const float RouteWidth = 1.95f;     // the car's own width
        private const float FieldOfView = 40f;
        private const float SpotRange = 30f;        // free spots this close to the planned spot, or to a slow car, are drawn
        private const float SpotsNearPlanned = 90f; // the planned spot's lot shows once the car is this close to it
        private const float SpotsBelowKmh = 12f;    // without a planned spot, spots show only when crawling, as when looking for one
        private const float SpotLine = 0.16f;
        private const float RosterEvery = 0.25f;    // who is near enough to be drawn
        private const float RouteEvery = 0.1f;
        private const float Settle = 18f;           // how fast a stand-in closes the gap to the real thing, per second

        // Chase camera: metres behind, above, and the ground point ahead it looks at. Close is the normal view; wide
        // shows more of a junction before a turn and of the road at speed.
        private static readonly P3 CloseCam = new P3(13.4f, 9.6f, 7.6f);
        private static readonly P3 WideCam = new P3(17.5f, 12.6f, 9.4f);
        private const float WideBeforeTurn = 45f;
        private const float WideAboveKmh = 70f;
        private const string ModelName = "YeslaModel";
        private const string VizName = "Body_Viz";

        private static readonly Color Land = VizPaint.Hex(0x10141C);
        private static readonly Color OwnFallback = VizPaint.Hex(0xF2F5FA);

        internal static RenderTexture Texture { get; private set; }
        internal static bool Built { get; private set; }

        private static Material _roadMat, _walkMat, _kerbMat, _lineMat, _centreMat, _barMat, _spotMat, _targetMat, _targetFillMat,
            _bandMat, _bandGlowMat, _chevronMat, _hazardGlowMat, _hazardMat, _shadowMat, _personShadowMat, _ownShadowMat, _ownGlowMat, _pinMat, _pinGlowMat,
            _blockMat, _ghostMat, _ownMat, _ownDarkMat, _carMat, _carDarkMat, _hazardCarMat, _personMat, _hazardPersonMat, _tailMat, _brakeMat;
        private static readonly Material[] LampMats = new Material[4], LampGlowMats = new Material[4];
        private static Mesh _carMesh, _figure, _lying, _standing, _ring, _road, _walk, _kerb, _lines, _centre, _bars, _band, _bandGlow, _chevrons, _spotMesh, _targetMesh, _targetFillMesh;
        private static TextMeshPro _spotLabel;
        private static GameObject _root;
        private static readonly List<ParkTarget> Spots = new List<ParkTarget>();
        private static float _nextSpots, _nextPaint, _nextRoster, _nextRoute, _nextFrame, _lastFrame;
        private static int _spotsShown = -1;
        private static bool _spotsNear;
        private static Vector3 _spotAt;
        private static MeshRenderer _paint;
        private static Bounds _carBounds;
        private static float _zoom;

        /// <summary>A car or person in the picture, following the real one.</summary>
        private sealed class Actor
        {
            internal IntPtr Id;
            internal Transform Real;
            internal bool Car;
            /// <summary>From the real transform to the middle of the car's bounding box.</summary>
            internal Vector3 Offset, Scale;
            internal Vector3 At;
            internal Quaternion Turn;
            internal int Seen;
        }
        private static readonly Dictionary<IntPtr, Actor> Actors = new Dictionary<IntPtr, Actor>();
        private static readonly List<IntPtr> Gone = new List<IntPtr>();
        private static int _roster;

        private struct Signal { internal TrafficLight Light; internal Vector3 At; }
        private static readonly List<Signal> Signals = new List<Signal>();
        private static List<TrafficLight> _trafficLights;

        private static Vector3 _roadCentre;
        private static bool _roadBuilt;
        private static Task<VizRoads.Ground> _roadWork;
        internal static VizRoads.Ground Ground { get; private set; }

        private static Vector3 _heading;
        private static bool _blocked;
        private static Hazard _hazard;
        private static float _hazardShown;

        // Cost of a picture, for 'yesla viz' and the periodic log line.
        private static double _msSum, _msMost;
        private static int _renders;
        private static float _lastCostLog, _costSince;
        internal static double LastMs { get; private set; }
        private static readonly string[] Parts = { "road", "buildings", "route", "who", "spots", "text", "draw list", "picture" };
        private static readonly double[] PartMs = new double[Parts.Length];
        private static readonly Stopwatch Clock = new Stopwatch();

        /// <summary>Books the time since the last call on part <paramref name="i"/> of a picture.</summary>
        private static void Lap(int i) { PartMs[i] += Clock.Elapsed.TotalMilliseconds; Clock.Restart(); }

        /// <summary>What the overlay shows; filled for every picture.</summary>
        internal static VizInfo Info;

        /// <summary>Prepares meshes and materials once per loaded world. False when something it needs is missing.</summary>
        internal static bool Ensure(LandVehicle car)
        {
            if (Built) return true;
            try
            {
                if (!VizPaint.Init()) return false;
                _carMesh = CarMesh(car, out _carBounds);
                if (_carMesh == null) { VizPaint.Destroy(); return false; }

                Texture2D blob = VizPaint.Blob();
                Texture2D body = VizPaint.Shade("YeslaViz_BodyShade", 0.38f, 0.62f), wall = VizPaint.Shade("YeslaViz_WallShade", 0.4f, 0.5f);
                _walkMat = VizPaint.Layer(VizPaint.Hex(0x1C222E));
                _roadMat = VizPaint.Layer(VizPaint.Hex(0x262E3C));
                _kerbMat = VizPaint.Layer(VizPaint.Hex(0x5A6881));
                _lineMat = VizPaint.Layer(VizPaint.Hex(0xCFD8E6));
                _centreMat = VizPaint.Layer(VizPaint.Hex(0xD8A93A));
                _barMat = VizPaint.Layer(VizPaint.Hex(0xB9C4D6));
                _spotMat = VizPaint.Layer(VizPaint.Hex(0x6B788E));
                _targetMat = VizPaint.Layer(VizPaint.Hex(0x5AA2FF));
                _targetFillMat = VizPaint.Layer(VizPaint.Hex(0x1B3A6B));

                // The band: a bright rim and a blue body that goes soft at its ends (V is how much of it shows).
                _bandMat = VizPaint.Layer(Color.white, VizPaint.Texture("YeslaViz_Band", 128, 16, (u, v) =>
                {
                    float side = MathF.Abs(u * 2f - 1f), rim = MathF.Max(0f, 1f - MathF.Abs(side - 0.9f) * 14f) * 0.55f;
                    float a = MathF.Min(1f, MathF.Min(1f, (1f - side) * 12f) * 0.8f + rim) * v;
                    return (0.184f + 0.816f * rim, 0.525f + 0.475f * rim, 1f, a);
                }));
                _bandGlowMat = VizPaint.Layer(VizPaint.Hex(0x2F86FF, 0.4f), VizPaint.Texture("YeslaViz_BandGlow", 64, 16, (u, v) => (1f, 1f, 1f, MathF.Pow(1f - MathF.Abs(u * 2f - 1f), 1.8f) * v)));
                _chevronMat = VizPaint.Layer(VizPaint.Hex(0xFFFFFF, 0.6f), VizPaint.Texture("YeslaViz_Fade", 4, 16, (u, v) => (1f, 1f, 1f, v)));
                _hazardGlowMat = VizPaint.Layer(VizPaint.Hex(0xFF9A2E, 0.5f), blob);
                _hazardMat = VizPaint.Layer(VizPaint.Hex(0xFFB347));
                _pinMat = VizPaint.Layer(VizPaint.Hex(0x5AA2FF));
                _pinGlowMat = VizPaint.Layer(VizPaint.Hex(0x2F86FF, 0.55f), blob);
                _shadowMat = VizPaint.Layer(VizPaint.Hex(0x000000, 0.6f), blob);
                _personShadowMat = VizPaint.Layer(VizPaint.Hex(0x000000, 0.55f), blob);
                _ownShadowMat = VizPaint.Layer(VizPaint.Hex(0x000000, 0.85f), blob);
                _ownGlowMat = VizPaint.Layer(VizPaint.Hex(0x2F86FF, 0.5f), blob);

                _blockMat = VizPaint.Solid(VizPaint.Hex(0x4A5870), wall);
                _ghostMat = VizPaint.Layer(VizPaint.Hex(0x4A5870, 0.2f), wall);
                _ownMat = VizPaint.Solid(OwnFallback, body);
                _ownDarkMat = VizPaint.Solid(VizPaint.Hex(0x1A212E), body);
                _carMat = VizPaint.Solid(VizPaint.Hex(0xA3AFC3), body);
                _carDarkMat = VizPaint.Solid(VizPaint.Hex(0x232C3C), body);
                _hazardCarMat = VizPaint.Solid(VizPaint.Hex(0xFFB347), body);
                _personMat = VizPaint.Solid(VizPaint.Hex(0xC4CEDF), body);
                _hazardPersonMat = VizPaint.Solid(VizPaint.Hex(0xFFB347), body);
                _tailMat = VizPaint.Solid(VizPaint.Hex(0x9E2A24), null);
                _brakeMat = VizPaint.Solid(VizPaint.Hex(0xFF3B30), null);
                int[] glow = { 0xFF4438, 0xFFC400, 0x25D366 };
                for (int i = 0; i < 4; i++)
                {
                    LampMats[i] = VizPaint.Layer(Color.white, VizPaint.Lamps(i == 3 ? -1 : i));
                    LampGlowMats[i] = i == 3 ? null : VizPaint.Layer(VizPaint.Hex(glow[i], 0.42f), blob);
                }

                _figure = VizPaint.Figure();
                _lying = VizPaint.Square(false);
                _standing = VizPaint.Square(true);
                _ring = VizPaint.Ring(0.88f);
                _road = VizPaint.Empty("Road"); _walk = VizPaint.Empty("Walk"); _kerb = VizPaint.Empty("Kerb");
                _lines = VizPaint.Empty("Lines"); _centre = VizPaint.Empty("Centre"); _bars = VizPaint.Empty("Bars");
                _band = VizPaint.Empty("Band"); _bandGlow = VizPaint.Empty("BandGlow"); _chevrons = VizPaint.Empty("Chevrons");
                _spotMesh = VizPaint.Empty("Spots"); _targetMesh = VizPaint.Empty("Target"); _targetFillMesh = VizPaint.Empty("TargetFill");

                // TextMeshPro needs objects to live on; their own renderers stay off.
                _root = new GameObject("YeslaViz") { layer = Layer };
                UnityEngine.Object.DontDestroyOnLoad(_root);
                _root.hideFlags = HideFlags.DontSave;
                _root.transform.position = new Vector3(0f, -5000f, 0f);
                _spotLabel = SpotLabel();
                VizOverlay.Build(_root.transform);

                _paint = PaintRenderer(car);
                _roadBuilt = false;
                _nextSpots = _nextPaint = _nextRoster = _nextRoute = _zoom = 0f;
                _spotsShown = -1;
                _costSince = _lastCostLog = Time.unscaledTime;
                Built = true;
                Core.Log.Msg("[Viz] ready: car " + _carMesh.vertexCount + " vertices, " + _carMesh.subMeshCount + " parts.");
                return true;
            }
            catch (Exception e)
            {
                Core.Log.Error("[Viz] building the visualisation failed - it stays off: " + e);
                Destroy();
                return false;
            }
        }

        /// <summary>The picture is drawn at twice the panel's pixels, so its edges come out smooth, or as they are when that is plenty.</summary>
        private static void FitTexture(int pixels)
        {
            int h = Math.Clamp(pixels * 2 <= 1100 ? pixels * 2 : pixels, 480, 2160), w = (int)MathF.Round(h * Aspect);
            if (Texture != null && Texture.height == h) return;
            if (Texture != null) { Texture.Release(); UnityEngine.Object.Destroy(Texture); }
            Texture = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32) { name = "YeslaViz", antiAliasing = 4, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontSave };
            Texture.Create();
            Core.Log.Msg("[Viz] picture " + w + "x" + h + " for a panel " + pixels + " px high.");
        }

        /// <summary>Draws a new picture, at most 60 a second; <paramref name="pixels"/> is the height it is shown at.</summary>
        internal static void Tick(LandVehicle car, int pixels)
        {
#if SNITCH
            using var __perf = Snitch.Api.Profiler.Sample("Yesla.VizScene.Tick");
#endif
            if (!Built || car == null) return;
            float now = Time.unscaledTime;
            if (now < _nextFrame - 0.002f) return;
            _nextFrame = MathF.Max(_nextFrame + FrameInterval, now);
            float dt = Math.Clamp(now - _lastFrame, 0.001f, 0.25f);
            _lastFrame = now;

            var sw = Stopwatch.StartNew();
            Clock.Restart();
            FitTexture(pixels);
            Vector3 pos = car.transform.position;
            Road(pos);
            Lap(0);
            VizBuildings.Tick(pos, BuildingRadius);
            Lap(1);
            if (now >= _nextPaint) { UpdatePaint(); _nextPaint = now + 1f; }
            if (now >= _nextRoute)
            {
                _nextRoute = now + RouteEvery;
                int cars = Info.Cars, people = Info.People;
                Info = Route.Update(car, _band, _bandGlow, _chevrons, RouteAhead, RouteWidth);
                Info.Cars = cars; Info.People = people;
                Info.LimitKmh = SpeedLimit(pos);
                Drive drive = Driver.Of(car);
                _blocked = drive != null && drive.Blocked(out _hazard);
            }
            Info.SpeedKmh = Mathf.Abs(car.Speed_Kmh);
            Lap(2);
            if (now >= _nextRoster) { Roster(car, pos); _nextRoster = now + RosterEvery; }
            Follow(dt);
            Lap(3);
            if (now >= _nextSpots) { PlaceSpots(car, pos); _nextSpots = now + 1f; }
            Lap(4);
            VizOverlay.Update(Info);
            Lap(5);
            Paint(car, pos, dt, now);
            Lap(6);
            VizPaint.End();
            Lap(7);

            LastMs = sw.Elapsed.TotalMilliseconds;
            _msSum += LastMs;
            _msMost = Math.Max(_msMost, LastMs);
            _renders++;
            if (now - _lastCostLog > 30f) LogCost(now);
        }

        private static void LogCost(float now)
        {
            Core.Log.Msg("[Viz] " + Cost(now) + ".");
            _lastCostLog = _costSince = now;
            _msSum = _msMost = 0; _renders = 0;
            Array.Clear(PartMs, 0, PartMs.Length);
        }

        private static string Cost(float now)
        {
            int n = Math.Max(1, _renders);
            var split = new List<string>();
            for (int i = 0; i < Parts.Length; i++) split.Add(Parts[i] + " " + (PartMs[i] / n).ToString("F2"));
            return _renders + " picture(s), " + (_renders / MathF.Max(0.1f, now - _costSince)).ToString("F0") + " a second, average " + (_msSum / n).ToString("F2") + " ms, most "
                   + _msMost.ToString("F1") + " ms, " + VizPaint.Draws + " draws; ms per picture: " + string.Join(", ", split);
        }

        // ---- ground ------------------------------------------------------------------------------------------------

        private static void Road(Vector3 pos)
        {
            if (_roadWork != null)
            {
                if (!_roadWork.IsCompleted) return;
                Task<VizRoads.Ground> done = _roadWork;
                _roadWork = null;
                if (done.IsFaulted) { Core.Log.Error("[Viz] working out the road failed, the old one stays: " + done.Exception); return; }
                VizRoads.Ground g = done.Result;
                g.Road.To(_road); g.Walk.To(_walk); g.Kerb.To(_kerb); g.Lines.To(_lines); g.Centre.To(_centre); g.Bars.To(_bars);
                if (Ground == null)
                    Core.Log.Msg("[Viz] road around " + _roadCentre.ToString("F0") + ": " + g.Lanes + " lane(s), " + g.TwoWay + " beside oncoming traffic, " + g.Junctions + " junction(s), "
                                 + g.Crossings + " crossing(s), " + g.Road.V.Count + " road and " + g.Kerb.V.Count + " kerb vertices, " + g.Ms.ToString("F1") + " ms in the background.");
                Ground = g;
                return;
            }
            if (_roadBuilt && Flat(pos - _roadCentre).magnitude < RoadRebuildAfter) return;
            _roadWork = VizRoads.Start(pos, RoadRadius);
            _roadCentre = pos;
            _roadBuilt = true;
        }

        // ---- who is around -----------------------------------------------------------------------------------------

        /// <summary>Notes which cars, people and traffic lights are near enough to be drawn.</summary>
        private static void Roster(LandVehicle own, Vector3 at)
        {
            _roster++;
            int cars = 0, people = 0;
            if (NetworkSingleton<VehicleManager>.InstanceExists)
            {
                var all = NetworkSingleton<VehicleManager>.Instance.AllVehicles;
                for (int i = 0; i < all.Count; i++)
                {
                    LandVehicle v = all[i];
                    if (v == null || v.Pointer == own.Pointer) continue;
                    Transform t = v.transform;
                    if (Flat(t.position - at).sqrMagnitude > Range * Range || !v.gameObject.activeInHierarchy || v.boundingBox == null) continue;
                    BoxCollider bb = v.boundingBox;
                    Vector3 size = Vector3.Scale(bb.size, bb.transform.lossyScale), own3 = _carBounds.size;
                    if (Note(v.Pointer, bb.transform, out Actor a)) a.Car = true;
                    a.Offset = bb.transform.TransformPoint(bb.center) - bb.transform.position;
                    a.Offset = Quaternion.Inverse(bb.transform.rotation) * a.Offset;
                    a.Scale = new Vector3(size.x / own3.x, size.y / own3.y, size.z / own3.z);
                    cars++;
                }
            }
            var npcs = NPCManager.NPCRegistry;
            for (int i = 0; npcs != null && i < npcs.Count; i++)
            {
                NPC npc = npcs[i];
                if (npc == null || Flat(npc.transform.position - at).sqrMagnitude > Range * Range) continue;
                if (!npc.gameObject.activeInHierarchy || !npc.isVisible || npc.IsInVehicle) continue;
                Note(npc.Pointer, npc.transform, out _);
                people++;
            }
            var players = Player.PlayerList;
            for (int i = 0; players != null && i < players.Count; i++)
            {
                Player p = players[i];
                if (p == null || p.CurrentVehicle != null || !p.gameObject.activeInHierarchy || Flat(p.transform.position - at).sqrMagnitude > Range * Range) continue;
                Note(p.Pointer, p.transform, out _);
                people++;
            }
            Gone.Clear();
            foreach (var a in Actors) if (a.Value.Seen != _roster) Gone.Add(a.Key);
            foreach (IntPtr id in Gone) Actors.Remove(id);
            Info.Cars = cars; Info.People = people;
            NoteLights(own, at);
        }

        /// <summary>True when the car or person is new in the picture.</summary>
        private static bool Note(IntPtr id, Transform real, out Actor a)
        {
            bool fresh = !Actors.TryGetValue(id, out a);
            if (fresh) Actors[id] = a = new Actor { Id = id, At = real.position, Turn = real.rotation };
            a.Real = real;
            a.Seen = _roster;
            return fresh;
        }

        /// <summary>
        /// Moves every stand-in towards the real thing. Closing a share of the gap per second instead of jumping there
        /// hides the steps of the physics and of the network.
        /// </summary>
        private static void Follow(float dt)
        {
            float k = 1f - MathF.Exp(-Settle * dt);
            foreach (Actor a in Actors.Values)
            {
                if (a.Real == null) continue;   // removed from the game since the last roster, which drops it next
                Vector3 to = a.Real.position;
                float x = to.x - a.At.x, y = to.y - a.At.y, z = to.z - a.At.z;
                float share = x * x + y * y + z * z > 25f ? 1f : k;   // further than 5 m is a teleport
                a.At.x += x * share; a.At.y += y * share; a.At.z += z * share;
                a.Turn = Quaternion.Slerp(a.Turn, a.Real.rotation, share);
            }
        }

        private static void NoteLights(LandVehicle car, Vector3 at)
        {
            if (_trafficLights == null)
            {
                _trafficLights = new List<TrafficLight>();
                foreach (TrafficLight l in UnityEngine.Object.FindObjectsOfType<TrafficLight>())
                    if (l != null) _trafficLights.Add(l);
                Core.Log.Msg("[Viz] " + _trafficLights.Count + " traffic light(s) in the world.");
            }
            Signals.Clear();
            Vector3 fwd = Flat(car.transform.forward).normalized;
            foreach (TrafficLight l in _trafficLights)
            {
                if (l == null) continue;
                Vector3 p = l.transform.position;
                Vector3 to = Flat(p - at);
                if (to.sqrMagnitude > LightRange * LightRange || Vector3.Dot(to.normalized, fwd) < LightCone) continue;
                // A junction has lights along both roads. The game switches the two directions of one road together
                // (an intersection has two light groups), so the ones along the car's road show its phase, whichever
                // way each one points; the cross road's lights are left out.
                Vector3 facing = Facing(l);
                if (facing != Vector3.zero && Mathf.Abs(Vector3.Dot(facing, fwd)) < 0.5f) continue;
                Signals.Add(new Signal { Light = l, At = new Vector3(p.x, at.y + 2.6f, p.z) });
            }
        }

        // ---- the picture -------------------------------------------------------------------------------------------

        private static Matrix4x4 On(Vector3 at, float width, float length, Quaternion turn, float lift = 0f)
        {
            at.y += lift;
            return Matrix4x4.TRS(at, turn, new Vector3(width, 1f, length));
        }

        private static void Paint(LandVehicle car, Vector3 pos, float dt, float now)
        {
            Transform t = car.transform;
            Quaternion ownTurn = t.rotation;
            Aim(t, pos, dt, out Vector3 eye, out Quaternion look);
            // Unity's cameras look along -Z, so the view flips that axis.
            Matrix4x4 view = Matrix4x4.TRS(eye, look, new Vector3(1f, 1f, -1f)).inverse;
            VizPaint.Begin(Texture, Land, view, Matrix4x4.Perspective(FieldOfView, Aspect, 0.5f, 160f));

            Matrix4x4 here = Matrix4x4.identity;
            if (Ground != null)
            {
                VizPaint.Draw(_walk, here, _walkMat);
                VizPaint.Draw(_road, here, _roadMat);
                VizPaint.Draw(_kerb, here, _kerbMat);
                VizPaint.Draw(_lines, here, _lineMat);
                VizPaint.Draw(_bars, here, _barMat);
                VizPaint.Draw(_centre, here, _centreMat);
            }
            if (_spotsNear) VizPaint.Draw(_targetFillMesh, here, _targetFillMat);
            if (Spots.Count > 0) VizPaint.Draw(_spotMesh, here, _spotMat);
            if (_spotsNear) VizPaint.Draw(_targetMesh, here, _targetMat);
            if (Info.HasBand)
            {
                VizPaint.Draw(_bandGlow, here, _bandGlowMat);
                VizPaint.Draw(_band, here, _bandMat);
                VizPaint.Draw(_chevrons, here, _chevronMat);
            }
            float floor = _carBounds.min.y;
            if (Info.HasEnd && !_spotsNear)
            {
                VizPaint.Draw(_lying, On(Info.End, 6f, 6f, Quaternion.identity), _pinGlowMat);
                VizPaint.Draw(_ring, On(Info.End, 1.3f, 1.3f, Quaternion.identity), _pinMat);
            }
            if (_spotsNear) VizOverlay.DrawText(_spotLabel, Matrix4x4.TRS(_spotAt, Quaternion.LookRotation(Vector3.down, _heading), Vector3.one));

            // What stands in the way: the ring opens within a fifth of a second and then breathes.
            _hazardShown = Math.Clamp(_hazardShown + (_blocked ? dt : -dt) * 5f, 0f, 1f);
            Actor blocker = null;
            if (_hazardShown > 0f)
            {
                Actors.TryGetValue(_hazard.Id, out blocker);
                Vector3 at = blocker != null && !blocker.Car ? blocker.At : _hazard.Centre;
                if (blocker == null || blocker.Car) at.y = pos.y + floor;
                float open = _hazardShown * (1f + 0.05f * MathF.Sin(now * 5f));
                bool person = _hazard.HalfLong < 0.5f;
                float wide = person ? 0.85f : _hazard.HalfWide + 0.7f, longs = person ? 0.85f : _hazard.HalfLong + 0.7f;
                Vector3 f = Flat(_hazard.Forward);
                Quaternion turn = f.sqrMagnitude > 0.01f ? Quaternion.LookRotation(f, Vector3.up) : Quaternion.identity;
                VizPaint.Draw(_lying, On(at, wide * 4f * open, longs * 4f * open, turn), _hazardGlowMat);
                VizPaint.Draw(_ring, On(at, wide * open, longs * open, turn), _hazardMat);
            }

            // Shadows and glow lie on the ground, under everything that stands on it.
            Vector3 ownFloor = pos; ownFloor.y += floor;
            if (Info.Driving) VizPaint.Draw(_lying, On(ownFloor, 4.4f, 7f, ownTurn), _ownGlowMat);
            VizPaint.Draw(_lying, On(ownFloor, 2.8f, 5.9f, ownTurn), _ownShadowMat);
            foreach (Actor a in Actors.Values)
            {
                if (!a.Car) { VizPaint.Draw(_lying, On(a.At, 1.2f, 1.2f, Quaternion.identity), _personShadowMat); continue; }
                Vector3 c = a.At + a.Turn * a.Offset;
                c.y -= _carBounds.size.y * a.Scale.y * 0.5f;
                VizPaint.Draw(_lying, On(c, _carBounds.size.x * a.Scale.x * 1.45f, _carBounds.size.z * a.Scale.z * 1.3f, a.Turn), _shadowMat);
            }

            VizBuildings.Draw(eye, look * Vector3.forward, pos, _blockMat, false);
            foreach (Actor a in Actors.Values)
            {
                bool hot = a == blocker && _blocked;
                if (!a.Car)
                {
                    VizPaint.Draw(_figure, Matrix4x4.TRS(a.At, Quaternion.identity, Vector3.one * (hot ? 1.12f : 1.04f)), hot ? _hazardPersonMat : _personMat);
                    continue;
                }
                Vector3 c = _carBounds.center, s = a.Scale;
                Matrix4x4 m = Matrix4x4.TRS(a.At + a.Turn * (a.Offset - new Vector3(c.x * s.x, c.y * s.y, c.z * s.z)), a.Turn, s);
                VizPaint.Draw(_carMesh, m, hot ? _hazardCarMat : _carMat, 0);
                VizPaint.Draw(_carMesh, m, _carDarkMat, 1);
            }
            Matrix4x4 own = Matrix4x4.TRS(pos, ownTurn, Vector3.one);
            VizPaint.Draw(_carMesh, own, _ownMat, 0);
            VizPaint.Draw(_carMesh, own, _ownDarkMat, 1);
            Material tail = car.BrakesApplied ? _brakeMat : _tailMat;
            for (int side = -1; side <= 1; side += 2)
                VizPaint.Draw(_standing, own * Matrix4x4.TRS(new Vector3(side * _carBounds.extents.x * 0.68f, floor + _carBounds.size.y * 0.6f, _carBounds.min.z - 0.02f), Quaternion.identity, new Vector3(0.5f, 0.1f, 1f)), tail);
            VizBuildings.Draw(eye, look * Vector3.forward, pos, _ghostMat, true);

            foreach (Signal s in Signals)
            {
                if (s.Light == null) continue;
                TrafficLight.State st = s.Light.CurrentState;
                int lit = st == TrafficLight.State.Red ? 0 : st == TrafficLight.State.Orange ? 1 : st == TrafficLight.State.Green ? 2 : 3;
                Matrix4x4 at = Matrix4x4.TRS(s.At, look, Vector3.one);
                if (LampGlowMats[lit] != null) VizPaint.Draw(_standing, at * Matrix4x4.TRS(new Vector3(0f, 0.82f - lit * 0.82f, 0.02f), Quaternion.identity, new Vector3(3.2f, 3.2f, 1f)), LampGlowMats[lit]);
                VizPaint.Draw(_standing, at * Matrix4x4.Scale(new Vector3(1.15f, 2.8f, 1f)), LampMats[lit]);
            }
            VizOverlay.Draw();
        }

        private static void Aim(Transform car, Vector3 pos, float dt, out Vector3 eye, out Quaternion look)
        {
            Vector3 fwd = Flat(car.forward);
            if (fwd.sqrMagnitude < 0.01f) fwd = _heading.sqrMagnitude > 0.01f ? _heading : Vector3.forward;
            fwd.Normalize();
            // The view takes about a third of a second to follow a turn, so the car visibly yaws first.
            _heading = _heading.sqrMagnitude < 0.01f ? fwd : Vector3.Slerp(_heading, fwd, 1f - MathF.Exp(-3f * dt)).normalized;

            bool turnSoon = (Info.Next == NextStep.Left || Info.Next == NextStep.Right) && Info.NextMetres < WideBeforeTurn && Info.SpeedKmh > 5f;
            float target = turnSoon || Info.SpeedKmh > WideAboveKmh ? 1f : 0f;
            _zoom += (target - _zoom) * (1f - MathF.Exp(-1.3f * dt));
            float k = _zoom * _zoom * (3f - 2f * _zoom);
            P3 c = P3.Lerp(CloseCam, WideCam, k);
            eye = pos - _heading * c.X + Vector3.up * c.Y;
            look = Quaternion.LookRotation(pos + _heading * c.Z - eye, Vector3.up);
        }

        // ---- parking spots -----------------------------------------------------------------------------------------

        /// <summary>
        /// The free bays the car could take as grey outlines open towards the aisle, the one it parks in or drives to
        /// filled blue with a "P". Once a second; each free check is a box overlap in the real world.
        /// </summary>
        private static void PlaceSpots(LandVehicle car, Vector3 pos)
        {
            ParkTarget planned = Autopilot.PlannedSpot;
            bool near = planned != null && Flat(planned.Centre - pos).magnitude < SpotsNearPlanned;
            bool crawl = Mathf.Abs(car.Speed_Kmh) < SpotsBelowKmh;
            Spots.Clear();
            if (near || crawl) Parking.Nearby(car, near ? planned.Centre : pos, SpotRange, Spots);

            Vector3 dims = car.BoundingBoxDimensions;
            float halfW = dims.x * 0.5f + 0.35f, halfL = dims.z * 0.5f + 0.3f;
            var sheet = new Sheet();
            foreach (ParkTarget s in Spots)
            {
                if (planned != null && s.Spot != null && planned.Spot != null && s.Spot.Pointer == planned.Spot.Pointer) continue;
                Outline(sheet, OnFloor(car, s), s.Into, halfW, halfL, false);
            }
            sheet.To(_spotMesh);
            if (near)
            {
                Vector3 c = OnFloor(car, planned);
                var line = new Sheet();
                Outline(line, c, planned.Into, halfW, halfL, true);
                line.To(_targetMesh);
                var fill = new Sheet();
                P3 h = Sheet.Of(planned.Heading), m = Sheet.Of(c);
                fill.Quad(m - h * halfL, m + h * halfL, new P3(h.Z, 0f, -h.X), 0f, halfW * 2f);
                fill.To(_targetFillMesh);
                _spotAt = c;
            }
            _spotsNear = near;

            int shown = Spots.Count + (near ? 1000 : 0);
            if (shown != _spotsShown)
            {
                Core.Log.Msg("[Viz] parking: " + Spots.Count + " free spot(s) shown" + (near ? ", target " + planned.Label : "") + ".");
                _spotsShown = shown;
            }
        }

        /// <summary>
        /// A spot's centre on the asphalt. The spot's own centre is where the car's pivot goes, well above the ground,
        /// and paint drawn there covers the lower half of the car standing in it.
        /// </summary>
        private static Vector3 OnFloor(LandVehicle car, ParkTarget s)
        {
            Vector3 c = s.Centre;
            c.y = Parking.Ground(car, c);
            return c;
        }

        /// <summary>A bay's lines around a point on the floor; the side towards the aisle stays open unless <paramref name="closed"/>.</summary>
        private static void Outline(Sheet into, Vector3 centre, Vector3 heading, float halfW, float halfL, bool closed)
        {
            P3 c = Sheet.Of(centre), h = Sheet.Of(heading), r = new P3(h.Z, 0f, -h.X);
            P3 back = c - h * halfL, front = c + h * halfL, end = r * (halfW + SpotLine * 0.5f);
            into.Quad(back - r * halfW, front - r * halfW, r, 0f, SpotLine);
            into.Quad(back + r * halfW, front + r * halfW, r, 0f, SpotLine);
            into.Quad(front - end, front + end, h, 0f, SpotLine);
            if (closed) into.Quad(back - end, back + end, h, 0f, SpotLine);
        }

        private static TextMeshPro SpotLabel()
        {
            TextMeshPro t = VizOverlay.Text("TargetSpotLabel", _root.transform, 16f, TextAlignmentOptions.Midline, Color.white);
            t.rectTransform.sizeDelta = new Vector2(3f, 3f);
            t.fontStyle = FontStyles.Bold;
            t.text = "P";
            t.ForceMeshUpdate();
            return t;
        }

        /// <summary>
        /// The Yesla's low-poly stand-in (Body_Viz, built by YeslaBody, never drawn in the world) merged into one mesh
        /// in car space: submesh 0 the body, submesh 1 glass, tyres and black trim. Every car is drawn with it: the own
        /// car at scale one, other cars stretched to their bounding box.
        /// </summary>
        private static Mesh CarMesh(LandVehicle car, out Bounds bounds)
        {
            bounds = default;
            Transform model = FindDeep(car.transform, ModelName);
            if (model == null) { Core.Log.Error("[Viz] the car has no " + ModelName + " - no visualisation."); return null; }
            Transform viz = FindDeep(model, VizName);
            if (viz == null) { Core.Log.Error("[Viz] the Yesla has no " + VizName + " - no visualisation."); return null; }

            // A CombineInstance takes one submesh, so each part's submeshes go in one by one.
            var body = new List<CombineInstance>();
            var dark = new List<CombineInstance>();
            Matrix4x4 toCar = car.transform.worldToLocalMatrix;
            var filters = viz.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < filters.Length; i++)
            {
                Mesh m = filters[i].sharedMesh;
                if (m == null) { Core.Log.Warning("[Viz] " + VizName + " part " + filters[i].name + " has no mesh - skipped."); continue; }
                string mat = filters[i].gameObject.name;
                bool isDark = Vehicle.GlbModel.InGroup(mat, "Glass") || Vehicle.GlbModel.InGroup(mat, "Tyre_Rubber") || Vehicle.GlbModel.InGroup(mat, "Trim_Black");
                for (int s = 0; s < m.subMeshCount; s++)
                    (isDark ? dark : body).Add(new CombineInstance { mesh = m, subMeshIndex = s, transform = toCar * filters[i].transform.localToWorldMatrix });
            }
            if (body.Count == 0 || dark.Count == 0) { Core.Log.Error("[Viz] " + VizName + " is incomplete (" + body.Count + " body, " + dark.Count + " dark part(s)) - no visualisation."); return null; }

            Mesh bodyMesh = Merge("YeslaViz_CarBody", body);
            Mesh darkMesh = Merge("YeslaViz_CarDark", dark);
            var both = new Il2CppStructArray<CombineInstance>(2);
            both[0] = new CombineInstance { mesh = bodyMesh, subMeshIndex = 0, transform = Matrix4x4.identity };
            both[1] = new CombineInstance { mesh = darkMesh, subMeshIndex = 0, transform = Matrix4x4.identity };
            var mesh = new Mesh { name = "YeslaViz_Car", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            mesh.CombineMeshes(both, false, true);
            int glassFrom = bodyMesh.vertexCount;
            UnityEngine.Object.Destroy(bodyMesh);
            UnityEngine.Object.Destroy(darkMesh);
            mesh.RecalculateBounds();
            bounds = mesh.bounds;
            Light(mesh, bounds, glassFrom);
            VizPaint.Own(mesh);
            Core.Log.Msg("[Viz] car mesh from " + VizName + ": " + filters.Length + " part(s), " + body.Count + " body / " + dark.Count + " dark submesh(es), "
                       + mesh.vertexCount + " vertices, " + (mesh.triangles.Length / 3) + " triangles, size " + bounds.size.ToString("F2") + ".");
            return mesh;
        }

        private static Mesh Merge(string name, List<CombineInstance> parts)
        {
            var combine = new Il2CppStructArray<CombineInstance>(parts.Count);
            for (int i = 0; i < parts.Count; i++) combine[i] = parts[i];
            var mesh = new Mesh { name = name, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            mesh.CombineMeshes(combine, true, true);
            return mesh;
        }

        /// <summary>
        /// Writes each corner's shading into the UVs; see <see cref="VizPaint.Lit"/>. Glass from corner
        /// <paramref name="glassFrom"/> on is shaded by height alone: its panes have an inside and an outside so close
        /// together that the picture shows patches of both.
        /// </summary>
        private static void Light(Mesh mesh, Bounds bounds, int glassFrom)
        {
            Vector3[] v = mesh.vertices, n = mesh.normals;
            var uv = new Vector2[v.Length];
            float low = bounds.min.y, high = MathF.Max(0.1f, bounds.size.y);
            if (n.Length != v.Length) Core.Log.Warning("[Viz] the car mesh has " + n.Length + " normals for " + v.Length + " vertices - it is drawn without shading.");
            for (int i = 0; i < v.Length; i++)
            {
                P2 k = i >= glassFrom ? VizPaint.Lit(P3.UnitY, (v[i].y - low) / high) : n.Length == v.Length ? VizPaint.Lit(new P3(n[i].x, n[i].y, n[i].z), (v[i].y - low) / high) : new P2(0.8f, 0.9f);
                uv[i].x = k.X; uv[i].y = k.Y;
            }
            mesh.uv = uv;
        }

        private static void UpdatePaint()
        {
            if (_paint == null || _paint.sharedMaterial == null) return;
            Color c = _paint.sharedMaterial.HasProperty("_BaseColor") ? _paint.sharedMaterial.GetColor("_BaseColor") : OwnFallback;
            // A little lift so black and dark blue paint still read against the dark road.
            c = Color.Lerp(c, VizPaint.Hex(0x8C95A5), 0.22f);
            c.a = 1f;
            if (_ownMat.GetColor("_BaseColor") != c) _ownMat.SetColor("_BaseColor", c);
        }

        /// <summary>
        /// The axis a traffic light points along, flat: its forward axis, which lies along the road it controls. The
        /// lamps sit straight above the pivot and give no direction. Zero for a light whose forward axis points up,
        /// which then counts as being on the car's road.
        /// </summary>
        private static Vector3 Facing(TrafficLight l)
        {
            Vector3 f = Flat(l.transform.forward);
            return f.sqrMagnitude < 0.01f ? Vector3.zero : f.normalized;
        }

        /// <summary>Every traffic light near the car with its facing data, for the 'viz lights' console check.</summary>
        internal static string DescribeLights(LandVehicle car)
        {
            var sb = new System.Text.StringBuilder();
            Vector3 at = car.transform.position, fwd = Flat(car.transform.forward).normalized;
            var near = new List<TrafficLight>();
            foreach (TrafficLight l in UnityEngine.Object.FindObjectsOfType<TrafficLight>())
                if (l != null && Flat(l.transform.position - at).magnitude < 60f) near.Add(l);
            sb.Append(near.Count + " light(s) within 60 m, car forward " + fwd.ToString("F2"));
            foreach (TrafficLight l in near)
            {
                var lamp = l._redLight;
                Vector3 off = lamp != null ? lamp.transform.position - l.transform.position : Vector3.zero;
                sb.Append("\n  " + l.name + " at " + Flat(l.transform.position - at).ToString("F1") + " state " + l.CurrentState
                          + " fwd " + l.transform.forward.ToString("F2") + " lampOff " + off.ToString("F2")
                          + " lampFwd " + (lamp != null ? lamp.transform.forward.ToString("F2") : "-")
                          + " facing.dot(fwd) " + Vector3.Dot(Facing(l), fwd).ToString("F2"));
            }
            return sb.ToString();
        }

        /// <summary>The speed limit where the car is, in km/h: the speed zone's, or the game's unmarked-road speed.</summary>
        private static float SpeedLimit(Vector3 at)
        {
            var zones = SpeedZone.speedZones;
            for (int i = 0; zones != null && i < zones.Count; i++)
            {
                SpeedZone z = zones[i];
                if (z != null && z.col != null && z.col.bounds.Contains(at)) return z.speed;
            }
            return Il2CppScheduleOne.Vehicles.AI.VehicleAgent.UnmarkedSpeed;
        }

        /// <summary>The real car's paint renderer, so the stand-in wears the same colour.</summary>
        private static MeshRenderer PaintRenderer(LandVehicle car)
        {
            Transform model = FindDeep(car.transform, ModelName);
            Transform lod = model != null ? FindDeep(model, "Body_LOD0") : null;
            if (lod != null)
                foreach (MeshRenderer r in lod.GetComponentsInChildren<MeshRenderer>(true))
                    if (Vehicle.GlbModel.InGroup(r.gameObject.name, "Paint")) return r;
            Core.Log.Warning("[Viz] no paint renderer on " + car.name + " - the own car stays white.");
            return null;
        }

        private static readonly List<ScriptableRendererFeature> Paused = new List<ScriptableRendererFeature>();
        private static bool _featuresLogged;

        /// <summary>
        /// The game's renderer features (its fog, rain, outlines, full-screen effects) run for every camera, a
        /// hand-made one too. They go off for the one render and back on right after, as the game's own IconGenerator does.
        /// </summary>
        internal static void FeaturesOff()
        {
            Paused.Clear();
            if (!NetworkSingleton<Il2CppScheduleOne.Weather.EnvironmentManager>.InstanceExists)
            {
                if (!_featuresLogged) { Core.Log.Warning("[Viz] no EnvironmentManager - the game's renderer features stay on for the visualisation."); _featuresLogged = true; }
                return;
            }
            var data = NetworkSingleton<Il2CppScheduleOne.Weather.EnvironmentManager>.Instance._rendererData;
            var features = data != null ? data.rendererFeatures : null;
            if (features == null)
            {
                if (!_featuresLogged) { Core.Log.Warning("[Viz] the EnvironmentManager has no renderer data - the game's renderer features stay on for the visualisation."); _featuresLogged = true; }
                return;
            }
            for (int i = 0; i < features.Count; i++)
            {
                ScriptableRendererFeature f = features[i];
                if (f == null || !f.isActive) continue;
                f.SetActive(false);
                Paused.Add(f);
            }
            if (!_featuresLogged)
            {
                var names = new List<string>();
                foreach (var f in Paused) names.Add(f.name);
                Core.Log.Msg("[Viz] renderer features off for the visualisation: " + (names.Count == 0 ? "none active" : string.Join(", ", names)) + ".");
                _featuresLogged = true;
            }
        }

        internal static void FeaturesBack()
        {
            foreach (var f in Paused)
                if (f != null) f.SetActive(true);
            Paused.Clear();
        }

        internal static Transform FindDeep(Transform t, string name)
        {
            if (t.name == name) return t;
            for (int i = 0; i < t.childCount; i++)
            {
                Transform f = FindDeep(t.GetChild(i), name);
                if (f != null) return f;
            }
            return null;
        }

        internal static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

        /// <summary>Writes the current frame to a PNG, for checks from the console.</summary>
        internal static string Save(string path)
        {
            if (Texture == null) return "no visualisation texture yet";
            RenderTexture active = RenderTexture.active;
            try
            {
                RenderTexture.active = Texture;
                var tex = new Texture2D(Texture.width, Texture.height, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, Texture.width, Texture.height), 0, 0);
                tex.Apply();
                byte[] png = ImageConversion.EncodeToPNG(tex);
                System.IO.File.WriteAllBytes(path, png);
                UnityEngine.Object.Destroy(tex);
                return "saved " + path;
            }
            finally { RenderTexture.active = active; }
        }

        internal static string Describe()
        {
            if (!Built) return "viz: not built";
            return "viz: " + (Texture != null ? Texture.width + "x" + Texture.height : "no picture") + ", " + Cost(Time.unscaledTime) + "; cars " + Info.Cars + ", people " + Info.People + ", lights " + Signals.Count
                   + ", in the way " + (_blocked ? _hazard.Kind + " " + _hazard.What : "nothing") + ", route " + Info.RouteMetres.ToString("F0") + " m, next " + Info.Next
                   + ", speed " + Info.SpeedKmh.ToString("F0") + "/" + Info.LimitKmh.ToString("F0") + " km/h";
        }

        internal static void Destroy()
        {
            VizOverlay.Reset();
            VizBuildings.Reset();
            if (_root != null) UnityEngine.Object.Destroy(_root);
            if (Texture != null) { Texture.Release(); UnityEngine.Object.Destroy(Texture); }
            VizPaint.Destroy();
            Built = false;
            _root = null; Texture = null; _carMesh = null; _paint = null; _spotLabel = null;
            Actors.Clear(); Signals.Clear(); Spots.Clear();
            _trafficLights = null;
            _roadBuilt = false; _roadWork = null; Ground = null;
            _spotsNear = _blocked = false;
            _hazardShown = 0f;
            _heading = Vector3.zero;
            Info = default;
        }
    }
}
