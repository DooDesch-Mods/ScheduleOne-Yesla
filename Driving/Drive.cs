using System;
using System.Collections.Generic;
using Chassis.Api;
using Il2CppScheduleOne.Vehicles;
using Il2CppScheduleOne.Vehicles.AI;

namespace Yesla.Driving
{
    /// <summary>One car on its way: see <see cref="Driver"/>.</summary>
    internal sealed class Drive
    {
        private enum Phase { Route, Build, Road, Think, Move }
        private enum Purpose { None, Join, Pass, Park, Kerb }

        private const float RouteSeconds = 12f, BuildAhead = 110f;
        private const double BuildMs = 3.0, ThinkMs = 6.0, SideMs = 3.0;
        private const float HardBrake = 7f;
        /// <summary>A light that would need more than this to stop for, in m/s², is driven through.</summary>
        private const float LateBrake = 3.4f;
        /// <summary>Below this a stop is eased off, in m/s.</summary>
        private const float EaseFrom = 1.2f;
        private const float LightGap = 1f, WalkGap = 0.8f, PersonGap = 2.5f, CrossGap = 2f, BarrierGap = 1.5f;
        private const float PassKmh = 25f, PassRoom = 0.6f;
        /// <summary>No going round something this close before a red light: the queue is waiting for the light.</summary>
        private const float QueueAtLight = 15f;
        /// <summary>Beside the line by more than this the car plans a way back onto it.</summary>
        private const float LostBeside = 1.3f, LostTurned = 0.9f;
        private const float ParkLookAhead = 45f, ParkReach = 35f;
        private const float MeetRadius = 12f;
        private const float Standing = 0.12f;            // m/s
        private const int MaxStuck = 5, MaxParkPlans = 3;

        private static int _ids;

        internal readonly DriveOrder Order;
        internal readonly IntPtr Key;
        internal readonly int Id = ++_ids;
        private readonly LandVehicle _car;
        private readonly CarShape _shape;
        private readonly CarControl _control;
        private readonly LaneWatch _watch;
        private DriveProfile _profile;

        private Phase _phase;
        private float _phaseAt;
        private Purpose _purpose;
        internal DriveLine Line { get; private set; }
        private float _s;
        private Pose _pose;
        private float _v;

        private ManeuverPlan _plan;
        private readonly Queue<Track> _tracks = new Queue<Track>();
        private Track _track;
        private float _trackS;
        private float _capKmh = float.MaxValue, _capUntil;

        private bool _parkAsked, _parkFailed;
        private int _parkPlans;
        private float _parkStart, _parkingSince = -1f;
        private ParkTarget _spot;

        private Hazard _hazard;
        private bool _hasHazard;
        private float _nextLook, _blockedFor, _nextPass, _honkAt;
        private IntPtr _blockedBy;
        private readonly Dictionary<DriveLine.StopLine, bool> _runs = new Dictionary<DriveLine.StopLine, bool>();
        /// <summary>The lights ahead that were green when last looked at.</summary>
        private readonly HashSet<DriveLine.StopLine> _green = new HashSet<DriveLine.StopLine>();
        private readonly Dictionary<int, float> _walkWait = new Dictionary<int, float>();

        private float _policeStop = -1f, _policeFree, _nextPolice;
        private bool _police;

        private float _stall;
        private int _stuck;
        private Vector3 _stuckAt;
        private readonly List<(Block block, float until)> _unknown = new List<(Block, float)>();

        private float _beside, _turned, _wantKmh;
        private string _why = string.Empty, _logged = string.Empty;
        private float _hardLog = -10f;

        /// <summary>Seconds under way, the hardest braking and the changes of direction while parking, for the end of the trip.</summary>
        internal float Started { get; } = Time.time;
        internal float HardestBrake { get; private set; }
        internal int Changes { get; private set; }
        /// <summary>Red lights driven through on purpose.</summary>
        internal int RedsRun { get; private set; }

        internal bool WaitsForRoute => _asking;
        internal bool Parking => _purpose == Purpose.Park && (_phase == Phase.Move || _phase == Phase.Think);
        internal ParkTarget Spot => _spot;
        internal string Why => _why;
        /// <summary>The way of the manoeuvre under way, or null on the road.</summary>
        internal Track Manoeuvre => _phase == Phase.Move ? _track : null;

        internal Drive(DriveOrder order)
        {
            Order = order;
            _car = order.Car;
            Key = _car.Pointer;
            _profile = order.Profile;
            _shape = new CarShape(_car);
            _control = new CarControl(_shape);
            _watch = new LaneWatch(_car, _shape);
        }

        // ---- start and end -----------------------------------------------------------------------------------------

        internal void Begin()
        {
            Core.Log.Msg("[Driver] " + Order.Who + " drives " + _car.VehicleName + " with the " + _profile.Label + " profile: " + _shape + ".");
            _control.Take(_car);
            _pose = _shape.At(_car);
            if (Order.ParkRadius > 0f && Flat(_car.transform.position - Order.Target).magnitude < ParkReach && AskPark(_pose, _car.transform.position.y - 0.4f, true))
            {
                _purpose = Purpose.Park;
                SetPhase(Phase.Think, "the destination is right here");
                return;
            }
            AskRoute();
        }

        private void AskRoute()
        {
            Vector3 to = Order.Target;
            bool lot = false;
            if (Order.ParkRadius > 0f)
            {
                ParkTarget spot = Driving.Parking.Find(_car, Order.Target, out string none, Order.ParkRadius);
                if (spot != null) { to = spot.Entry; _spot = spot; lot = true; }
                else Core.Log.Msg("[Driver] no parking spot there (" + none + ") - the drive ends at the kerb.");
            }
            _toKerb = !lot;
            if (_phase == Phase.Road) Core.Log.Msg("[Driver] looking for a new route to " + to.ToString("F0") + " under way.");
            else SetPhase(Phase.Route, "looking for a route to " + to.ToString("F0"));
            _askedAt = Time.time;
            _noRoute = false;
            _next = null;
            var settings = new NavigationSettings { ensureProximityToGraph = false, endAtRoad = !lot };
            VehicleAgent.NavigationCallback callback = (Action<VehicleAgent.ENavigationResult>)OnRoute;
            _asking = true;
            _car.Agent.Navigate(to, settings, callback);
        }

        private bool _asking, _toKerb;
        private float _askedAt;
        /// <summary>The way to a new destination, built while the car still drives on the old one.</summary>
        private DriveLine _next;
        private bool _pullOver, _pulled;

        /// <summary>
        /// Heads for another place. On the road the car keeps driving while the new way is worked out. False, and nothing
        /// changes, while the car is in a manoeuvre, unless <paramref name="now"/> drops that.
        /// </summary>
        internal bool Redirect(Vector3 target, bool now)
        {
            if (_phase != Phase.Road && !now) return false;
            Order.Target = target;
            _pullOver = _pulled = false;
            if (_phase != Phase.Road)
            {
                _purpose = Purpose.None;
                _plan = null;
                _tracks.Clear();
                _track = null;
                Line = null;
            }
            AskRoute();
            return true;
        }

        /// <summary>Ends the drive close to where the car is: in a free spot within <paramref name="radius"/> metres, else at the kerb.</summary>
        internal void PullOver(float radius, string why)
        {
            Core.Log.Msg("[Driver] pulling over: " + why + ".");
            Order.Target = _car.transform.position;
            Order.ParkRadius = radius;
            _asking = false;
            _next = null;
            if (_phase == Phase.Route || _phase == Phase.Build) { Finish(DriveEnd.AtKerb, "stopped before it set off"); return; }
            _pullOver = true;
        }

        private void StartPullOver()
        {
            _pulled = true;
            _parkFailed = false;
            _plan = null;
            StopAgent();
            _parkStart = MathF.Min(Line.Length - 0.2f, _s + BrakeRoom() + 2f);
            if (AskPark(Line.PoseAt(_parkStart), Line.Value(Line.Y, _parkStart), false)) Line.Cut(_parkStart, 0f);
            else ParkingFailed("no free spot within reach");
        }

        /// <summary>Metres the car needs to stop softly.</summary>
        private float BrakeRoom() => _v * _v / (2f * _profile.BrakeDecel * 0.8f) + MathF.Abs(_v) * 0.8f + 1f;

        private void OnRoute(VehicleAgent.ENavigationResult r)
        {
            if (!_asking || !Driver.Current(this)) return;
            Core.Log.Msg("[Driver] the road AI's route search reported " + r + ".");
            if (r != VehicleAgent.ENavigationResult.Failed) return;
            _asking = false;
            // Not from inside the callback: the road AI ends its own drive right after it.
            _noRoute = true;
        }

        private bool _noRoute;

        /// <summary>Places on the road this drive could not get past; <see cref="RoadRouter"/> looks for a way that avoids them.</summary>
        internal readonly List<Vector3> Shut = new List<Vector3>();
        private const int MaxDetours = 3;
        private float _blockedAt;

        /// <summary>Checkpoints on the way that no route went round; for any other one the car looks for a new route.</summary>
        private readonly HashSet<IntPtr> _checkpoints = new HashSet<IntPtr>();
        private float _nextCheckpoint;

        /// <summary>Gives up on the road at <paramref name="at"/> and asks for another one. False when that was tried often enough.</summary>
        private bool Detour(Pose at, string why)
        {
            if (Shut.Count >= MaxDetours || _pullOver) return false;
            var here = new Vector3(at.X, _car.transform.position.y, at.Z);
            Shut.Add(here);
            Core.Log.Msg("[Driver] " + why + " at " + here.ToString("F0") + " - looking for another road (" + Shut.Count + ").");
            _stuck = _passTries = 0;
            _purpose = Purpose.None;
            _plan = null;
            _next = null;
            _tracks.Clear();
            _track = null;
            Line = null;
            _phase = Phase.Route;
            AskRoute();
            return true;
        }

        /// <summary>Ways searched round the thing that blocks the road now, and how often it was honked at.</summary>
        private int _passTries, _honks;
        private const int MaxPassTries = 4;

        /// <summary>Hands the wheel back.</summary>
        internal void Release()
        {
            _asking = false;
            if (_car == null) return;
            StopAgent();
            CarControl.Release(_car);
        }

        private void StopAgent()
        {
            try
            {
                if (_car.Agent != null && (_car.Agent.AutoDriving || _car.Agent.navigationCalculationRoutine != null))
                {
                    _car.Agent.StopNavigating();
                    _car.Agent.Flags.ResetFlags();
                }
            }
            catch (Exception e) { Core.Log.Error("[Driver] could not stop the road AI: " + e.Message); }
        }

        /// <summary>The drive is over and the car is only being brought to a stand.</summary>
        private bool _ending;
        private DriveEnd _end;
        private string _endWhy;
        private float _endBy;

        internal void Finish(DriveEnd end, string why)
        {
            // Nobody may be there to brake: the wheel is handed back when the car stands, not before.
            if (!_ending && _car != null && _car.Rb != null && !_car.Rb.isKinematic && MathF.Abs(_v) > Standing)
            {
                _ending = true;
                _end = end;
                _endWhy = why;
                _endBy = Time.time + 6f;
                return;
            }
            Driver.Remove(this);
            Core.Log.Msg("[Driver] " + Order.Who + " done after " + (Time.time - Started).ToString("F0") + " s: " + end + " (" + why + "), hardest braking "
                       + HardestBrake.ToString("F1") + " m/s2, " + Changes + " change(s) of direction.");
            Release();
            if (end == DriveEnd.Parked && _spot != null && _car != null) Net.Remote.TakeSpot(_car, _spot);
            Order.Done?.Invoke(end, why);
        }

        internal void ChangeProfile(DriveProfile p)
        {
            if (_profile == p) return;
            Core.Log.Msg("[Driver] " + Order.Who + " switches from " + _profile.Label + " to " + p.Label + ".");
            _profile = p;
            Order.Profile = p;
            _runs.Clear();
            Line?.ChangeProfile(p);
        }

        private void SetPhase(Phase p, string why)
        {
            if (_phase != p || why.Length > 0) Core.Log.Msg("[Driver] " + _phase + " -> " + p + (_purpose != Purpose.None ? " (" + _purpose + ")" : "") + ": " + why + ".");
            _phase = p;
            _phaseAt = Time.time;
            _stall = 0f;
            _blockedFor = 0f;
            _hasHazard = false;
            _nextLook = 0f;
        }

        // ---- every frame -------------------------------------------------------------------------------------------

        internal void Tick(float dt)
        {
            if (_car == null || _car.gameObject == null) { Driver.Remove(this); Order.Done?.Invoke(DriveEnd.Stuck, "the car is gone"); return; }
            if (dt <= 0f) return;
            if (_car.Rb == null || _car.Rb.isKinematic)
            {
                // The game freezes an empty car far from everybody. One that was just occupied keeps its physics.
                _car.timeOnLastOccupied = Time.timeSinceLevelLoad;
                if (Time.time - _phaseAt < 8f || _phase == Phase.Route) { if (_phase == Phase.Route) Route(dt); return; }
            }
            _car.overrideControls = true;
            _car.OverrideMaxSteerAngle(CarShape.Lock);
            _pose = _shape.At(_car);
            Vector3 vel = _car.Rb.velocity;
            _v = vel.x * _pose.Fx + vel.z * _pose.Fz;
            if (_ending)
            {
                Stand(dt);
                if (MathF.Abs(_v) > Standing && Time.time < _endBy) return;
                if (MathF.Abs(_v) > Standing) Core.Log.Warning("[Driver] the car still rolls at " + (_v * 3.6f).ToString("F1") + " km/h at the end of the drive.");
                Finish(_end, _endWhy);
                return;
            }
            CheckPolice();
            switch (_phase)
            {
                case Phase.Route: Route(dt); break;
                case Phase.Build: Build(dt); break;
                case Phase.Road: Road(dt); break;
                case Phase.Think: Think(dt); break;
                case Phase.Move: Move(dt); break;
            }
        }

        /// <summary>From the physics step.</summary>
        internal void Step(float dt)
        {
            if (_car != null && _car.overrideControls) _control.Step(_car, dt);
        }

        private void Route(float dt)
        {
            Stand(dt);
            Say("looking for a route");
            DriveLine line = TakeRoute();
            if (line == null) return;
            Line = line;
            Fresh();
            SetPhase(Phase.Build, "measuring the road");
        }

        /// <summary>The way to the destination once the road AI has the route; null while it searches or when the drive ended.</summary>
        private DriveLine TakeRoute()
        {
            if (_noRoute) { Finish(DriveEnd.NoRoute, "no route to " + Order.Target.ToString("F0")); return null; }
            var path = _car.Agent.path;
            var points = path != null ? path.vectorPath : null;
            if (points == null || points.Count < 2)
            {
                if (Time.time - _askedAt > RouteSeconds) Finish(DriveEnd.NoRoute, "the route search gave no answer in " + RouteSeconds + " s");
                return null;
            }
            var route = new List<Vector3>(points.Count);
            for (int i = 0; i < points.Count; i++) route.Add(points[i]);
            _asking = false;
            StopAgent();
            _car.overrideControls = true;
            _car.OverrideMaxSteerAngle(CarShape.Lock);
            var line = new DriveLine(route, _shape, _profile, _toKerb);
            RoadRouter.NewCheckpoint(line.Points, _car.transform.position, _checkpoints);
            Core.Log.Msg("[Driver] route of " + route.Count + " points, " + line.FullLength.ToString("F0") + " m, " + line.Lights.Count + " traffic light(s), " + line.Walks.Count + " crossing(s).");
            return line;
        }

        /// <summary>Forgets everything that was counted in metres of the old way.</summary>
        private void Fresh()
        {
            _s = 0f;
            _plan = null;
            _parkAsked = _parkFailed = false;
            _parkPlans = 0;
            _passUntil = -1f;
            _runs.Clear();
            _green.Clear();
            _walkWait.Clear();
            _hasHazard = false;
        }

        private void Build(float dt)
        {
            Stand(dt);
            Say("measuring the road");
            if (Time.time < _retryAt) return;
            if (!Line.Build(ThinkMs, 70f)) return;
            if (Line.Count < 3) { Finish(DriveEnd.Arrived, "the route is only " + Line.FullLength.ToString("F0") + " m long"); return; }
            Join("ready to go");
        }

        /// <summary>Onto the line: straight away when the car already stands on it, else on a planned way.</summary>
        private void Join(string why)
        {
            float s = Line.Project(_pose, _s, 6f, 40f, out float beside, out float turned);
            float room = Line.End - s;
            if (MathF.Abs(beside) < 0.45f && MathF.Abs(turned) < 0.3f && s > -0.5f)
            {
                _s = s;
                _purpose = Purpose.None;
                SetPhase(Phase.Road, why + ", " + MathF.Abs(beside).ToString("F1") + " m from the line");
                return;
            }
            var goals = new List<ManeuverPlan.Goal>();
            float from = MathF.Max(0f, s), side = MathF.Abs(beside);
            for (float d = 3f + side; d < 30f && from + d < Line.Length - 0.5f; d += 2.5f)
                goals.Add(new ManeuverPlan.Goal { Pose = Line.PoseAt(from + d), Y = Line.Value(Line.Y, from + d), Extra = -d / 6f + 5f, Tag = from + d });
            if (goals.Count == 0)
            {
                if (room < 4f) { _s = s; SetPhase(Phase.Road, "at the end of the way"); return; }
                goals.Add(new ManeuverPlan.Goal { Pose = Line.PoseAt(Line.Length - 0.3f), Y = Line.Value(Line.Y, Line.Length - 0.3f), Tag = Line.Length - 0.3f });
            }
            Plan(Purpose.Join, goals, 0.35f, why + ": the car stands " + beside.ToString("F1") + " m beside the line, turned " + (turned * Mathf.Rad2Deg).ToString("F0") + " deg");
        }

        private void Plan(Purpose purpose, List<ManeuverPlan.Goal> goals, float personRoom, string why)
        {
            _purpose = purpose;
            // The second time round a thing that blocks the road the pavement is as good as the road.
            bool wide = purpose == Purpose.Pass && _passTries > 0;
            _plan = new ManeuverPlan(_shape, _pose, Ground(), goals, Blocks(_pose, personRoom), _profile, 60f, wide ? 30000 : 14000, wide ? 0.12f : 0.18f, wide ? 0.2f : 2f);
            SetPhase(Phase.Think, why);
        }

        /// <summary>The mean height under the wheels; on a ramp the front ones can stand half a metre above the rear ones.</summary>
        private float Ground() => GroundMap.Wheels(_shape, _pose, _car.transform.position.y - 0.4f, null, new float[4], out _, out _);

        private List<Block> Blocks(Pose start, float personRoom)
        {
            List<Block> blocks = _watch.Blocks(start, 45f, personRoom);
            for (int i = _unknown.Count - 1; i >= 0; i--)
                if (Time.time > _unknown[i].until) _unknown.RemoveAt(i);
                else blocks.Add(_unknown[i].block);
            return blocks;
        }

        // ---- thinking ----------------------------------------------------------------------------------------------

        private void Think(float dt)
        {
            Stand(dt);
            Say(_purpose == Purpose.Park ? "planning the way into the spot" : "planning a way");
            ManeuverPlan.State state = _plan == null ? ManeuverPlan.State.Failed : _plan.Step(ThinkMs);
            if (state == ManeuverPlan.State.Running || MathF.Abs(_v) > 0.3f) return;
            if (state == ManeuverPlan.State.Found) { StartMove(); return; }
            Core.Log.Msg("[Driver] no way found for " + _purpose + " (" + (_plan?.Nodes ?? 0) + " tried, " + (_plan?.SpentMs ?? 0).ToString("F0") + " ms).");
            NoPlan();
        }

        private void NoPlan()
        {
            _plan = null;
            switch (_purpose)
            {
                case Purpose.Join:
                    _stuck++;
                    if (_stuck > 2 && Detour(Line.PoseAt(MathF.Min(12f, Line.Length)), "no way onto the road")) return;
                    if (_stuck > MaxStuck) { Finish(DriveEnd.Stuck, "boxed in"); return; }
                    // Somebody may be standing in the only way out; what is fixed was measured again by then.
                    GroundMap.Forget(_car.transform.position, 8f);
                    _retryAt = Time.time + 2f;
                    SetPhase(Phase.Build, "looking again in 2 s");
                    break;
                case Purpose.Pass:
                    if (++_passTries >= MaxPassTries && Detour(Line.PoseAt(_blockedAt), "no way past it")) return;
                    if (_passTries >= MaxPassTries) { Finish(DriveEnd.Stuck, "boxed in"); return; }
                    _nextPass = Time.time + 3f;
                    _purpose = Purpose.None;
                    SetPhase(Phase.Road, "waiting behind it");
                    break;
                case Purpose.Park when Line == null:
                    _purpose = Purpose.None;
                    AskRoute();
                    break;
                case Purpose.Park:
                    ToKerb("no way into a spot");
                    break;
                default:
                    Finish(DriveEnd.AtKerb, "stopped where it stands");
                    break;
            }
        }

        private float _retryAt;

        private void StartMove()
        {
            _tracks.Clear();
            for (int i = 0; i < _plan.Tracks.Count; i++)
            {
                Track t = _plan.Tracks[i];
                // Back on the line the car rolls on; only a change of direction and a parking spot are a stop.
                if (i == _plan.Tracks.Count - 1 && t.Dir > 0 && _purpose is Purpose.Join or Purpose.Pass) t.EndSpeed = _profile.ManoeuvreKmh / 3.6f;
                t.Plan(1.3f);
                _tracks.Enqueue(t);
            }
            if (_purpose == Purpose.Park)
            {
                _spot = (ParkTarget)_plan.Reached.Tag;
                Net.Remote.TakeSpot(_car, _spot);
                Changes += _plan.Changes;
                if (_parkingSince < 0f) _parkingSince = Time.time;
                Order.Parking?.Invoke(_spot);
                if (!Driver.Current(this)) return;
            }
            string what = _purpose + (_purpose == Purpose.Park ? " in " + _spot.Label + (_spot.Reverse ? " backwards" : " nose first") : "");
            Core.Log.Msg("[Driver] way for " + what + ": " + _plan.Seconds.ToString("F1") + " s, " + _plan.Changes + " change(s) of direction, " + _plan.Nodes + " nodes in " + _plan.SpentMs.ToString("F0") + " ms.");
            NextTrack();
            SetPhase(Phase.Move, "");
        }

        private void NextTrack()
        {
            _track = _tracks.Count > 0 ? _tracks.Dequeue() : null;
            _trackS = 0f;
            _hasHazard = false;
            _nextLook = 0f;
        }

        // ---- manoeuvres --------------------------------------------------------------------------------------------

        private void Move(float dt)
        {
            if (_track == null) { MoveDone(); return; }
            _trackS = _track.Project(_pose, _trackS, 2f, 3f, out _beside, out _turned);
            float left = _track.End - _trackS, v = _v * _track.Dir;
            if (left < 0.1f || (left < 0.3f && MathF.Abs(v) < 0.08f))
            {
                NextTrack();
                if (_track == null) { MoveDone(); return; }
                _trackS = _track.Project(_pose, 0f, 2f, 3f, out _beside, out _turned);
                v = _v * _track.Dir;
            }
            if (MathF.Abs(_beside) > 1.2f || MathF.Abs(_turned) > 0.8f) { Again("off the planned way by " + _beside.ToString("F1") + " m"); return; }

            float cap = Order.Profile.ManoeuvreKmh / 3.6f;
            if (Time.time < _capUntil) cap = MathF.Min(cap, _capKmh / 3.6f);
            float accel = Follow(_track, _trackS, v, cap, 1.3f);
            Say(_purpose == Purpose.Park ? "parking" : _purpose == Purpose.Pass ? "going round" : _purpose == Purpose.Join ? "pulling out" : "pulling over");
            Look(_track, _trackS, v, 12f, dt);
            if (_hasHazard) accel = MathF.Min(accel, For(_hazard, _trackS, v));
            // A way that runs along the road can reach a stop line before the car is back on its line.
            if (_track.Dir > 0f && Line != null)
            {
                float at = Line.Project(_pose, _s, 5f, 40f, out float beside, out float turned);
                string why = null;
                // A car that stands across reaches less far ahead, with a front corner. It is not past the line yet where a
                // straight one would be, but its nose swings forward as it comes round, so it stops for the full length.
                float ahead = _shape.Front * MathF.Cos(turned) + _shape.HalfWidth * MathF.Abs(MathF.Sin(turned));
                if (MathF.Abs(beside) < 4f && MathF.Abs(turned) < 1.5f) accel = MathF.Min(accel, Lights(at, v, ref why, MathF.Max(0f, _shape.Front - ahead)));
                if (why != null)
                {
                    Say(why);
                    if (_parkingSince >= 0f && MathF.Abs(v) < 0.1f) _parkingSince += dt;
                }
            }
            if (_police)
            {
                accel = MathF.Min(accel, -2.5f);
                Say("police");
                // The time an officer takes is not time spent on parking.
                if (_parkingSince >= 0f) _parkingSince += dt;
            }
            if (_hasHazard && _blockedFor > 5f && MathF.Abs(_v) < 0.1f)
            {
                // The car stops further from a barrier than a plan keeps from it: the next one has to know.
                if (_hazard.Kind == HazardKind.Barrier)
                    _unknown.Add((new Block(_hazard.Centre, _hazard.Forward, _hazard.HalfLong + BarrierGap - 0.2f, _hazard.HalfWide + BarrierGap - 0.2f), Time.time + 25f));
                Again(_hazard.What + " does not move");
                return;
            }
            if (_purpose == Purpose.Park && Time.time - _parkingSince > _profile.ParkSeconds && _track.End - _trackS > 1.5f && _tracks.Count > 0)
            {
                Simpler("parking takes longer than " + _profile.ParkSeconds.ToString("F0") + " s");
                return;
            }
            Go(_track, _trackS, v, accel, dt);
        }

        private void MoveDone()
        {
            Purpose was = _purpose;
            float at = _plan != null && _plan.Reached.Tag is float f ? f : _s;
            _plan = null;
            switch (was)
            {
                case Purpose.Park:
                    Finish(DriveEnd.Parked, "in " + _spot.Label + ", " + _beside.ToString("F2") + " m beside its middle, turned " + (_turned * Mathf.Rad2Deg).ToString("F0") + " deg");
                    return;
                case Purpose.Kerb:
                    Finish(DriveEnd.AtKerb, "at the side of the road");
                    return;
                default:
                    _s = at;
                    _purpose = Purpose.None;
                    SetPhase(Phase.Road, "on the line at " + at.ToString("F0") + " m");
                    return;
            }
        }

        /// <summary>The planned way does not work out; plan the same thing again from here.</summary>
        private void Again(string why)
        {
            Core.Log.Msg("[Driver] planning again: " + why + ".");
            if (_purpose == Purpose.Park) { Simpler(why); return; }
            _s = Line.Project(_pose, _s, 15f, 60f, out _, out _);
            Join(why);
        }

        /// <summary>Another try into any spot nearby while there are tries left, then the side of the road.</summary>
        private void Simpler(string why)
        {
            if (_parkPlans < MaxParkPlans && Time.time - _parkingSince < _profile.ParkSeconds && AskPark(_pose, Ground(), true)) { SetPhase(Phase.Think, why); return; }
            ToKerb(why);
        }

        private void ToKerb(string why)
        {
            _parkFailed = true;
            _spot = null;
            if (Line == null || Line.Count < 5) { Finish(DriveEnd.AtKerb, why + ", stopped where it stands"); return; }
            float end = _pulled ? MathF.Min(Line.Length, _s + 25f) : Line.Length;
            Line.Project(_pose, end, 60f, 5f, out float beside, out float turned);
            if (_phase == Phase.Think && MathF.Abs(beside) < 1.2f && MathF.Abs(turned) < 0.5f)
            {
                Finish(DriveEnd.AtKerb, why + ", stopped at the side of the road");
                return;
            }
            var goals = new List<ManeuverPlan.Goal>();
            for (float d = 0f; d < 24f; d += 3f)
            {
                float at = end - 0.3f - d;
                if (at < 0f) break;
                Line.RoomAt(at, out _, out float room);
                Pose p = Line.PoseAt(at);
                Vector3 kerb = p.Point(0f, Mathf.Clamp(room - _shape.HalfWidth - _profile.KerbGap, 0f, 2f), 0f);
                goals.Add(new ManeuverPlan.Goal { Pose = new Pose(kerb.x, kerb.z, p.H), Y = Line.Value(Line.Y, at), Extra = d * 0.2f, Tag = at });
            }
            _parkingSince = Time.time;
            Plan(Purpose.Kerb, goals, 0.4f, why + " - to the side of the road instead");
        }

        // ---- on the road -------------------------------------------------------------------------------------------

        private void Road(float dt)
        {
            if (_asking)
            {
                _next = TakeRoute();
                if (!Driver.Current(this)) return;
            }
            if (_next != null && _next.Build(BuildMs, 80f))
            {
                Line = _next;
                _next = null;
                Fresh();
                if (_police) _policeStop = 3f;
                Join("new destination");
                if (_phase != Phase.Road) return;
            }
            if (Time.time >= _nextCheckpoint && !_asking && _next == null && !_pullOver && !_parkAsked)
            {
                _nextCheckpoint = Time.time + 1f;
                if (RoadRouter.NewCheckpoint(Line.Points, _car.transform.position, _checkpoints))
                {
                    Core.Log.Msg("[Driver] a police checkpoint closed the road ahead.");
                    AskRoute();
                }
            }
            if (_pullOver && !_pulled) StartPullOver();
            Line.Build(BuildMs, _s + MathF.Max(BuildAhead, BrakeRoom() + 40f));
            _s = Line.Project(_pose, _s, 4f, 10f, out _beside, out _turned);
            float v = MathF.Max(0f, _v), left = Line.End - _s;
            if ((MathF.Abs(_beside) > LostBeside || MathF.Abs(_turned) > LostTurned) && left > 2f)
            {
                if (MathF.Abs(_v) > 0.5f) { Stand(dt); Say("off the line"); return; }
                Join("off the line");
                return;
            }
            ConsiderParking(v);
            if (left < 0.25f || (left < 0.8f && v < 0.08f))
            {
                if (_asking || _next != null) { Stand(dt); Say("looking for a route"); }
                else RoadEnds(dt);
                return;
            }

            float cap = Time.time < _capUntil || _s < _passUntil ? _capKmh / 3.6f : float.MaxValue;
            float accel = Follow(Line, _s, v, cap, _profile.BrakeDecel);
            string why = Line.Value(Line.V, _s) < Line.Value(Line.Limit, _s) - 0.5f ? "slowing for the way ahead" : "cruising";
            accel = Stricter(accel, Lights(_s, v, ref why), ref why, null);
            accel = Stricter(accel, Walks(v, dt), ref why, "somebody on the crossing");
            accel = Stricter(accel, Police(v), ref why, "police");
            Look(Line, _s, v, MathF.Max(18f, v * v / (2f * _profile.BrakeDecel) + v * 1.5f + 12f), dt);
            if (_hasHazard)
            {
                float a = For(_hazard, _s, v);
                if (a < accel) { accel = a; why = Name(_hazard); }
                if (Met(v)) return;
                if (GoRound(v)) return;
            }
            Say(why);
            Go(Line, _s, v, accel, dt);
        }

        /// <summary>
        /// What keeps the car from going on right now: somebody or something in its way that it brakes or stands for.
        /// A car driving ahead does not count, following it is ordinary traffic.
        /// </summary>
        internal bool Blocked(out Hazard what)
        {
            what = _hazard;
            return _hasHazard && _hazard.Kind != HazardKind.Traffic && _hazard.Gap < 14f && MathF.Abs(_v) < 5f;
        }

        /// <summary>A summoned car that stands in front of somebody close to where it was called to has arrived.</summary>
        private bool Met(float v)
        {
            if (!Order.Driverless || Order.ParkRadius > 0f || _hazard.Kind != HazardKind.Person || v > 0.3f || _blockedFor < 0.5f) return false;
            float left = Flat(Order.Target - _car.transform.position).magnitude;
            if (left > MeetRadius) return false;
            Finish(DriveEnd.Arrived, _hazard.What + " stands in front of the car, " + left.ToString("F0") + " m from the target");
            return true;
        }

        private float _passUntil = -1f;

        private static float Stricter(float a, float b, ref string why, string name)
        {
            if (b >= a) return a;
            if (name != null) why = name;
            return b;
        }

        private static string Name(Hazard h) => h.Kind == HazardKind.Crossing ? "cross traffic: " + h.What : h.Kind == HazardKind.Person ? "somebody in the way: " + h.What : "behind " + h.What;

        /// <summary>The strictest traffic light line ahead of the car at <paramref name="s"/> on its line, whose nose is
        /// <paramref name="shorter"/> metres less far ahead than a straight car's.</summary>
        private float Lights(float s, float v, ref string why, float shorter = 0f)
        {
            float best = float.MaxValue;
            foreach (DriveLine.StopLine l in Line.Lights)
            {
                float d = Line.Driven(l.S) - _shape.Front - LightGap - s;
                // A car that was stopping and came to stand a little over the line waits there, it is not in the junction yet.
                bool stopping = _runs.TryGetValue(l, out bool may) && !may;
                if (d + shorter < (stopping ? -2.5f : -1.4f))
                {
                    if (!stopping || d + shorter < -4f || v < 0.5f || l.Light == null || !l.Light.activeInHierarchy) continue;
                    _runs[l] = true;
                    Core.Log.Warning("[Driver] over a red light's line at " + (v * 3.6f).ToString("F0") + " km/h.");
                    continue;
                }
                if (d > 80f) continue;
                if (l.Light == null || !l.Light.activeInHierarchy) { _runs.Remove(l); _green.Add(l); continue; }
                bool seen = _runs.TryGetValue(l, out bool runs), changed = _green.Remove(l);
                float need = v * v / (2f * MathF.Max(0.1f, d));
                if (runs && !_profile.RunsRed)
                {
                    if (need > 1.5f) continue;
                    // Something else slowed the car since, and now it can stop after all.
                    _runs[l] = false;
                }
                // It changed right in front of the car: stopping would take a hard brake, so it goes on. Decided once,
                // when it changes, or the car brakes hard first and lets go again closer to the line.
                if (!seen)
                {
                    // Over the line already on green, it clears the junction.
                    _runs[l] = runs = changed && d + shorter < -LightGap && v > 1f || v > 4f && need > MathF.Max(LateBrake, _profile.BrakeDecel);
                    if (runs) { Core.Log.Msg("[Driver] the light changed " + d.ToString("F0") + " m ahead at " + (v * 3.6f).ToString("F0") + " km/h - too late to stop."); continue; }
                }
                if (_profile.RunsRed)
                {
                    // Near enough to see: nobody about, go; else it counts like for everyone. Once past the line there is no going back.
                    bool clear = runs && (d < 3f || need > _profile.BrakeDecel) || d < 18f && !_watch.Busy(l.Centre + _pose.Forward * 8f, 20f);
                    if (clear)
                    {
                        if (!runs) { _runs[l] = true; RedsRun++; Core.Log.Msg("[Driver] nobody at the junction - through the red light."); }
                        _capKmh = 35f; _capUntil = Time.time + 1f;
                        continue;
                    }
                    _runs[l] = false;
                }
                float a = StopIn(d, 0f, v, "red light", LightGap * 0.8f);
                if (a < best) { best = a; why = "red light"; }
            }
            return best;
        }

        private float Walks(float v, float dt)
        {
            if (_profile.RunsRed) return float.MaxValue;
            float best = float.MaxValue;
            for (int i = 0; i < Line.Walks.Count; i++)
            {
                DriveLine.Walk w = Line.Walks[i];
                float d = Line.Driven(w.From) - _shape.Front - WalkGap - _s;
                if (d < -0.8f || d > 40f) continue;
                if (!_watch.OnWalk(w.Where)) { _walkWait[i] = 0f; continue; }
                if (v * v / (2f * MathF.Max(0.1f, d)) > 5f) continue;
                _walkWait.TryGetValue(i, out float waited);
                if (v < 0.3f) _walkWait[i] = waited += dt;
                if (waited > _profile.PersonWait) continue;
                best = MathF.Min(best, StopIn(d, 0f, v, "somebody on the crossing", WalkGap * 0.6f));
            }
            return best;
        }

        private void CheckPolice()
        {
            if (Time.time < _nextPolice) return;
            _nextPolice = Time.time + 0.25f;
            bool now = PoliceStop.Wants(_car, out string who);
            if (now && !_police)
            {
                _police = true;
                _policeStop = _s + _v * _v / (2f * 3f) + MathF.Abs(_v) * 0.3f + 0.5f;
                Core.Log.Msg("[Driver] officer " + who + " wants to search the car - stopping at " + MathF.Abs(_v * 3.6f).ToString("F0") + " km/h.");
            }
            else if (!now && _police)
            {
                // An officer who gives up early must not turn the stop into a brake check: the car stands first.
                if (MathF.Abs(_v) > 0.3f && _phase == Phase.Road) return;
                if (_policeFree == 0f) _policeFree = Time.time + 2f;
                if (Time.time < _policeFree) return;
                _police = false;
                Core.Log.Msg("[Driver] the police stop is over - driving on.");
            }
            if (now) _policeFree = 0f;
        }

        private float Police(float v) => _police ? StopIn(_policeStop - _s, 0f, v, "police", 1f) : float.MaxValue;

        private void RoadEnds(float dt)
        {
            Stand(dt);
            if (Order.ParkRadius <= 0f || _parkFailed) { Finish(Order.ParkRadius > 0f ? DriveEnd.AtKerb : DriveEnd.Arrived, "at the end of the way"); return; }
            if (_plan == null && !_parkAsked && !AskPark(_pose, Ground(), false)) { ToKerb("no way into a spot"); return; }
            if (_plan == null) { ToKerb("no way into a spot"); return; }
            _purpose = Purpose.Park;
            // The plan starts where the way ends; standing somewhere else, it is made again from here.
            if (_plan.Status == ManeuverPlan.State.Found && _plan.Tracks.Count > 0 && _plan.Tracks[0].P[0].DistanceTo(_pose) < 0.8f) { StartMove(); return; }
            if (_plan.Status == ManeuverPlan.State.Running) { SetPhase(Phase.Think, "the way into the spot is not ready yet"); return; }
            if (_plan.Status == ManeuverPlan.State.Found && AskPark(_pose, Ground(), false)) { SetPhase(Phase.Think, "stopped beside the planned start"); return; }
            ToKerb("no way into a spot");
        }

        /// <summary>
        /// Plans the way into the spot while the car is still coming, from the place on the road where it will leave the
        /// line. When nothing fits, there is still road left to pull over to the kerb.
        /// </summary>
        private void ConsiderParking(float v)
        {
            if (Order.ParkRadius <= 0f || _parkFailed) return;
            if (!_parkAsked)
            {
                if (!Line.Done || _asking || _next != null) return;
                if (Line.Length - _s > ParkLookAhead || _toKerb) { if (_toKerb) _parkFailed = true; return; }
                _parkStart = MathF.Min(Line.Length - 0.2f, MathF.Max(_s + BrakeRoom(), Line.Length - 9f));
                Pose at = Line.PoseAt(_parkStart);
                if (!AskPark(at, Line.Value(Line.Y, _parkStart), false)) { ParkingFailed("no free spot within reach"); return; }
                Line.Cut(_parkStart, 0f);
                return;
            }
            if (_plan == null) return;
            bool running = _plan.Status == ManeuverPlan.State.Running;
            ManeuverPlan.State state = _plan.Step(SideMs);
            if (!running || state == ManeuverPlan.State.Running) return;
            Core.Log.Msg("[Driver] parking plan from " + _parkStart.ToString("F0") + " m on, " + (_parkStart - _s).ToString("F0") + " m before it: " + state + " in " + _plan.SpentMs.ToString("F0") + " ms, " + _plan.Nodes + " nodes.");
            if (state == ManeuverPlan.State.Found && _plan.Seconds > _profile.ParkSeconds * 1.4f)
            {
                ParkingFailed("the best way in takes " + _plan.Seconds.ToString("F0") + " s");
                return;
            }
            if (state == ManeuverPlan.State.Failed) { ParkingFailed("no way into a spot from here"); return; }
            _spot = (ParkTarget)_plan.Reached.Tag;
            // The game sets cars down in free spots at any moment; from here on this one is taken.
            Net.Remote.TakeSpot(_car, _spot);
        }

        private void ParkingFailed(string why)
        {
            _plan = null;
            _parkFailed = true;
            _spot = null;
            Core.Log.Msg("[Driver] " + why + " - ending at the kerb.");
            float brake = BrakeRoom(), end = _pulled ? MathF.Min(Line.Length - 0.2f, _s + brake + 14f) : Line.Length - 0.2f;
            if (end - _s > brake + 5f && Line.EndAtKerb(_s, end)) return;
            Line.Cut(MathF.Max(Line.End, _s + brake), 0f);
        }

        /// <summary>Starts planning into the free spots near the destination from the given pose. False without any.</summary>
        private bool AskPark(Pose from, float y, bool standing)
        {
            _parkAsked = true;
            _parkPlans++;
            var goals = new List<ManeuverPlan.Goal>();
            foreach (ParkTarget t in Driving.Parking.Choices(_car, Order.Target, Order.ParkRadius, new Vector3(from.X, y, from.Z), ParkReach))
            {
                float walk = Flat(t.Centre - Order.Target).magnitude;
                goals.Add(new ManeuverPlan.Goal
                {
                    Pose = _shape.FromRoot(t.Centre, t.Heading), Y = y, StraightIn = t.Reverse ? -1 : 1, Tag = t,
                    Extra = walk * 0.3f + (!t.Reverse && Config.Preferences.ParkDirection == "auto" ? 2.5f : 0f),
                });
            }
            if (goals.Count == 0) { _plan = null; return false; }
            _plan = new ManeuverPlan(_shape, from, y, goals, Blocks(from, 0.4f), _profile, 60f);
            return true;
        }

        // ---- things in the way -------------------------------------------------------------------------------------

        private void Look(Track track, float s, float v, float far, float dt)
        {
            if (Time.time >= _nextLook)
            {
                _nextLook = Time.time + 0.1f;
                // People are seen coming as early as a gentle stop needs.
                _hasHazard = _watch.Look(track, s, v, far, _phase == Phase.Move, v / (2f * _profile.BrakeDecel) + 0.6f, out _hazard);
            }
            if (!_hasHazard || MathF.Abs(_v) > 0.4f || _hazard.Speed > 0.5f || _hazard.From - s > 9f)
            {
                _blockedFor = _hasHazard && _hazard.Id == _blockedBy ? _blockedFor : 0f;
                return;
            }
            if (_hazard.Id != _blockedBy) { _blockedBy = _hazard.Id; _blockedFor = 0f; _honks = _passTries = 0; Core.Log.Msg("[Driver] waiting for " + _hazard.Kind + " " + _hazard.What + "."); }
            _blockedFor += dt;
            float honk = _hazard.Kind == HazardKind.Person ? _profile.PersonHorn : _hazard.Kind == HazardKind.Traffic ? _profile.WaitBehindTraffic * 0.5f : float.MaxValue;
            if (_blockedFor > honk && Time.time - _honkAt > (_honks < 3 ? 4f : 20f) && !_police) { _honks++; Honk("for " + _hazard.What); }
        }

        private void Honk(string why)
        {
            _honkAt = Time.time;
            Core.Log.Msg("[Driver] horn " + why + ".");
            ChassisApi.Honk(_car, flash: false);
        }

        /// <summary>The acceleration that keeps the right distance to a hazard.</summary>
        private float For(Hazard h, float s, float v)
        {
            float room = h.From - s;
            switch (h.Kind)
            {
                case HazardKind.Person: room -= PersonGap; break;
                case HazardKind.Crossing: room -= CrossGap; break;
                case HazardKind.Barrier: room -= BarrierGap; break;
                default: room -= _phase == Phase.Move ? 0.8f : _profile.StopGap + 0.7f * h.Speed; break;
            }
            if (_phase == Phase.Move && h.Kind == HazardKind.Person) room += PersonGap - 1f;
            // Cross traffic that would need a full brake is already past the point where stopping helps. A car that
            // manoeuvres can always stop.
            if (h.Kind == HazardKind.Crossing && _phase != Phase.Move && v > 2.5f && v * v / (2f * MathF.Max(0.1f, room)) > HardBrake) return float.MaxValue;
            // Part of the gap may go before a full brake is called for: standing a little close beats throwing people about.
            float spare = h.Kind == HazardKind.Person ? 1.2f : h.Kind == HazardKind.Parked || h.Kind == HazardKind.Traffic ? 2f : 1f;
            return StopIn(room, h.Speed, v, h.What, _phase == Phase.Move ? 0f : spare);
        }

        /// <summary>
        /// Goes round something that stands: on a line moved aside when there is room to start early, on a planned way
        /// when the car already stands behind it. True when the phase changed.
        /// </summary>
        private bool GoRound(float v)
        {
            Hazard h = _hazard;
            if (h.Speed > 0.4f || h.Kind == HazardKind.Crossing || Time.time < _nextPass || _police) return false;
            _blockedAt = MathF.Min(h.From + _shape.Front, Line.Length);
            if (h.Kind == HazardKind.Barrier)
            {
                if (_blockedFor > 8f && Detour(Line.PoseAt(_blockedAt), h.What + " stays shut")) return true;
                if (Order.Driverless && _blockedFor > 10f) { Finish(DriveEnd.Checkpoint, "a police checkpoint blocks the way"); return true; }
                return false;
            }
            float waited = h.Kind == HazardKind.Parked ? MathF.Max(_watch.StillFor(h.Id), _blockedFor) : _blockedFor;
            float wait = h.Kind == HazardKind.Person ? _profile.PersonWait : h.Kind == HazardKind.Traffic ? _profile.WaitBehindTraffic : _profile.WaitBehindParked;
            if (waited < wait) return false;
            foreach (DriveLine.StopLine l in Line.Lights)
            {
                float at = Line.Driven(l.S) - _shape.Front;
                if (at < h.From - 2f || at > h.To + QueueAtLight || l.Light == null || !l.Light.activeInHierarchy) continue;
                _nextPass = Time.time + 1f;
                return false;
            }
            float carAt = h.From + _shape.Front, least = float.MaxValue, most = float.MinValue;
            Vector3 f = Flat(h.Forward).normalized, r = new Vector3(f.z, 0f, -f.x);
            for (int i = 0; i < 4; i++)
            {
                float a = Line.Across(h.Centre + f * (i < 2 ? h.HalfLong : -h.HalfLong) + r * ((i & 1) == 0 ? h.HalfWide : -h.HalfWide), carAt);
                least = MathF.Min(least, a); most = MathF.Max(most, a);
            }
            float leftBy = least - _shape.HalfWidth - PassRoom, rightBy = most + _shape.HalfWidth + PassRoom;
            bool oncoming = _watch.Oncoming(Line, h.From - 10f, 60f, out string who);
            string no = string.Empty;
            if (h.Kind != HazardKind.Person)
                foreach (float by in MathF.Abs(leftBy) < MathF.Abs(rightBy) + 1f ? new[] { leftBy, rightBy } : new[] { rightBy, leftBy })
                {
                    if (by < -1.2f && oncoming) { no = who + " is coming"; continue; }
                    float blend = MathF.Max(9f, 3.2f * MathF.Abs(by) + v * 1.2f);
                    if (h.From - 1f - _s < blend + 1f) { no = "too close to swing out"; continue; }
                    if (!Line.Shift(h.From - 1f, h.To + 1f, by, blend, _s, out no)) continue;
                    Core.Log.Msg("[Driver] passing " + h.What + " " + (by < 0f ? "on the left" : "on the right") + ", " + MathF.Abs(by).ToString("F1") + " m aside.");
                    _capKmh = PassKmh;
                    _passUntil = h.To + 3f;
                    _hasHazard = false;
                    _nextLook = 0f;
                    return false;
                }
            if (oncoming) { _nextPass = Time.time + 0.7f; Once("not passing " + h.What + ": " + who + " is coming"); return false; }
            if (v > 0.2f) return false;
            var goals = new List<ManeuverPlan.Goal>();
            for (float d = 2f; d < 16f; d += 2.5f)
                if (h.To + d < Line.Length) goals.Add(new ManeuverPlan.Goal { Pose = Line.PoseAt(h.To + d), Y = Line.Value(Line.Y, h.To + d), Extra = d * 0.05f, Tag = h.To + d });
            if (goals.Count == 0)
            {
                // It stands where the way ends: there is no road behind it, the drive ends in front of it.
                if (Line.Done) { Once(h.What + " stands at the end of the way"); Line.Cut(_s, 0f); }
                _nextPass = Time.time + 3f;
                return false;
            }
            if (h.Kind == HazardKind.Person) { Honk("before going round " + h.What); _capKmh = _profile.PersonKmh; _capUntil = Time.time + 20f; }
            else { _capKmh = 12f; _capUntil = Time.time + 20f; }
            Plan(Purpose.Pass, goals, h.Kind == HazardKind.Person ? 1.0f : 0.4f, "going round " + h.What + " after " + waited.ToString("F0") + " s" + (no.Length > 0 ? " (" + no + ")" : ""));
            return true;
        }

        private void Once(string line)
        {
            if (_logged == line) return;
            _logged = line;
            Core.Log.Msg("[Driver] " + line + ".");
        }

        // ---- pedals and wheel --------------------------------------------------------------------------------------

        /// <summary>The acceleration that follows the way's own speeds.</summary>
        private float Follow(Track t, float s, float v, float cap, float brake)
        {
            float look = MathF.Max(0.6f, v * 0.35f);
            float here = MathF.Min(cap, t.Value(t.V, s + v * 0.1f)), then = MathF.Min(cap, t.Value(t.V, s + v * 0.1f + look));
            if (s >= t.End) here = then = 0f;
            _wantKmh = here * 3.6f;
            float along = Mathf.Clamp((then * then - here * here) / (2f * look), -brake, _profile.Accel);
            return Mathf.Clamp(MathF.Min(0f, along) + 1.6f * (here - v), -brake * 1.15f, _profile.Accel);
        }

        /// <summary>
        /// The acceleration to be down to <paramref name="to"/> m/s in <paramref name="room"/> metres. Without
        /// <paramref name="spare"/> metres to give, the last metre turns every small delay into a hard brake.
        /// </summary>
        private float StopIn(float room, float to, float v, string what, float spare = 0f)
        {
            // Like a good driver, it lets go of half the brake just before it stands: full brake down to zero is a jolt.
            float brake = to < EaseFrom && v <= EaseFrom ? _profile.BrakeDecel * 0.5f : _profile.BrakeDecel;
            float must = room > 0f ? (v * v - to * to) / (2f * room) : float.MaxValue;
            if (spare > 0f && v > to && must > brake) room = MathF.Min(room + spare, (v * v - to * to) / (2f * brake));
            float soft = brake * 0.85f;
            if (to < EaseFrom && v > EaseFrom)
            {
                // The metres that takes, as long as what is left still does without a harder brake.
                float ease = MathF.Min((EaseFrom * EaseFrom - to * to) / soft, room - (v * v - EaseFrom * EaseFrom) / (2f * brake));
                if (ease > 0f) { room -= ease; to = EaseFrom; }
            }
            if (room <= 0.05f) return v > to + 0.2f ? -MathF.Max(soft, MathF.Min(HardBrake, (v - to) * 1.6f)) : MathF.Min(-0.5f, (to - v) * 2f - 0.5f);
            float need = v > to ? (v * v - to * to) / (2f * room) : 0f;
            // The brake builds up over a moment, longest for a gentle profile that is still speeding up; the car rolls on meanwhile.
            float change = MathF.Max(0f, _control.Accel + soft), build = v * change * change / (2f * _profile.Jerk * soft);
            float reach = (MathF.Sqrt(to * to + 2f * soft * MathF.Max(0f, room - build)) - v) * 1.8f;
            // At a crawl a few centimetres too far are nothing, a hard brake is.
            if (v <= EaseFrom) need = MathF.Min(need, _profile.BrakeDecel);
            if (need > soft * 0.65f) reach = MathF.Min(reach, -need);
            if (need > _profile.BrakeDecel * 1.4f)
            {
                reach = -MathF.Min(HardBrake, need * 1.2f);
                if (Time.time - _hardLog > 3f) { _hardLog = Time.time; Core.Log.Msg("[Driver] hard brake: " + what + " in " + room.ToString("F1") + " m at " + (v * 3.6f).ToString("F0") + " km/h."); }
            }
            return reach;
        }

        private void Go(Track t, float s, float v, float accel, float dt)
        {
            // On a planned way the bends change over at once, so the wheels start to turn half a swing earlier.
            float bend = t.Value(t.K, s + MathF.Max(0.2f, v * (_phase == Phase.Move ? 0.24f : 0.14f)));
            if (MathF.Abs(v) < 0.12f)
            {
                // Standing: stay put for anything closer than a small step, and put the wheels right before rolling.
                // The same angle it rolls with: aiming for the bend alone, a car standing beside the way turned its wheels to and fro for good.
                float want = _control.Aim(bend, _beside, _turned, v, t.Dir);
                bool turn = _phase == Phase.Move && MathF.Abs(want - _control.WheelAngle) > 9f;
                if (accel < 0.25f || turn)
                {
                    if (turn) _control.Turn(_car, want, dt);
                    _control.Hold(_car);
                    _stall = 0f;
                    return;
                }
            }
            _control.Steer(_car, bend, _beside, _turned, v, t.Dir, dt);
            bool hard = accel < -_profile.BrakeDecel * 1.3f;
            if (accel > 0.25f && v < 0.15f)
            {
                _stall += dt;
                accel += MathF.Min(6f, _stall * 5f);
                if (_stall > 1.8f) { Wedged(t); return; }
            }
            else _stall = 0f;
            _control.Push(accel, hard ? 60f : _profile.Jerk, t.Dir);
            HardestBrake = MathF.Max(HardestBrake, -_control.Accel);
        }

        /// <summary>Full of power and not moving: something is there the map does not know. It is remembered and planned around.</summary>
        private void Wedged(Track t)
        {
            _stall = 0f;
            Vector3 here = _car.transform.position;
            _stuck = Flat(here - _stuckAt).magnitude > 12f ? 1 : _stuck + 1;
            _stuckAt = here;
            if (_stuck > MaxStuck && _phase == Phase.Road && Detour(Line.PoseAt(MathF.Min(_s + _shape.Front, Line.Length)), "stuck")) return;
            if (_stuck > MaxStuck) { Finish(DriveEnd.Stuck, "stuck"); return; }
            float lead = t.Dir > 0 ? _shape.Front + 0.35f : -_shape.Rear - 0.35f;
            _unknown.Add((new Block(_pose.Point(lead, 0f, 0f), _pose.Forward, 0.25f, _shape.HalfWidth * 0.8f), Time.time + 25f));
            GroundMap.Forget(here, 7f);
            Core.Log.Msg("[Driver] the car does not move although it should (" + _stuck + ") at " + here.ToString("F1") + " - planning around it.");
            if (_phase == Phase.Move) { Again("wedged"); return; }
            var goals = new List<ManeuverPlan.Goal>();
            for (float d = 6f; d < 26f; d += 2.5f)
                if (_s + d < Line.Length) goals.Add(new ManeuverPlan.Goal { Pose = Line.PoseAt(_s + d), Y = Line.Value(Line.Y, _s + d), Extra = d * 0.05f, Tag = _s + d });
            if (goals.Count == 0) { Finish(Order.ParkRadius > 0f ? DriveEnd.AtKerb : DriveEnd.Arrived, "stopped just before the end of the way"); return; }
            Plan(Purpose.Join, goals, 0.35f, "wedged");
        }

        /// <summary>Slows down softly and stands.</summary>
        private void Stand(float dt)
        {
            _wantKmh = 0f;
            if (MathF.Abs(_v) < 0.3f) { _control.Hold(_car); return; }
            int dir = _v >= 0f ? 1 : -1;
            if (Line != null && _phase != Phase.Move && Line.Count > 2) _control.Steer(_car, 0f, 0f, 0f, MathF.Abs(_v), dir, dt);
            _control.Push(-_profile.BrakeDecel, _profile.Jerk, dir);
        }

        private void Say(string why) => _why = why;

        internal string Describe()
        {
            return _phase + (_purpose != Purpose.None ? "/" + _purpose : "") + " " + _why + ", " + (_v * 3.6f).ToString("F0") + " of " + _wantKmh.ToString("F0") + " km/h, "
                 + _beside.ToString("F2") + " m beside, at " + (_phase == Phase.Move ? _trackS : _s).ToString("F0") + " of " + (Line != null ? Line.End.ToString("F0") : "-") + " m"
                 + (_hasHazard ? ", " + _hazard.Kind + " " + _hazard.What + " in " + (_hazard.From - (_phase == Phase.Move ? _trackS : _s)).ToString("F1") + " m for " + _blockedFor.ToString("F0") + " s" : "");
        }

        internal Driver.TraceState Trace() => new Driver.TraceState
        {
            State = _phase == Phase.Move && (_purpose == Purpose.Park || _purpose == Purpose.Kerb) || _phase == Phase.Think && _purpose == Purpose.Park ? "Parking" : "Driving",
            Cte = _beside, Offset = _turned * Mathf.Rad2Deg, PlanKmh = _wantKmh, Ask = _control.Accel, Learned = _control.Learned, Manoeuvre = _phase + (_purpose != Purpose.None ? "/" + _purpose : ""), Why = _why,
        };

        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }
    }
}
