using System.Numerics;
using SoundscapeTool.Audio.Dsp;
using SoundscapeTool.SourceFs.Maps;

namespace SoundscapeTool.Preview;

/// <summary>Per-sound state of the obscured-gain fade (<c>ch-&gt;ob_gain</c>, <c>ob_gain_target</c>, <c>ob_gain_inc</c>, <c>bfirstpass</c>, <c>bTraced</c>).</summary>
public sealed class ObscureState
{
    public double Gain { get; internal set; } = 1;

    public double Target { get; internal set; } = 1;

    public double Increment { get; internal set; }

    public bool FirstPass { get; internal set; } = true;

    public bool Traced { get; internal set; }

    /// <summary>How many of the four extent points were hidden at the last trace (0 when the centre was visible).</summary>
    public int HiddenPoints { get; internal set; }
}

/// <summary>
/// What the engine computes from the map's geometry each frame of <c>S_Update</c>, ported from snd_dma.cpp and traced against the
/// world brushes of a loaded <see cref="BspMap"/>:
/// <list type="bullet">
/// <item><c>SND_GetGainObscured</c>: −2.7 dB per hidden extent point (after the first) when the line from the listener to a sound is blocked.</item>
/// <item><c>SND_SetSpatialDelays</c>: distances to the walls left and right set the <c>dsp_spatial</c> delays.</item>
/// <item><c>DAS_CheckNewRoomDSP</c>: the automatic room detector behind <c>dsp 1</c>, which measures the space around the listener and
/// builds a room preset for it (<see cref="DspAutoPreset"/>).</item>
/// </list>
/// Only world brushes are traced: brush entities (doors, func_brush), static props and displacements are not, so a sound behind a
/// closed door or a prop is heard as unobstructed here.
/// </summary>
public sealed class MapAcoustics
{
    private const double ObscuredGainDb = -2.70;
    private const double GainFadeTime = 0.25;
    private const int TraceUpdateMax = 2;
    private const double RadiusMin = 2.0 * 12.0;
    private const double RadiusMax = 20.0 * 12.0;
    private const double DbMin = 60.0;
    private const double DbMax = 140.0;

    private readonly BspMap _map;
    private readonly SurfaceAcoustics? _surfaces;
    private int _traceCount;

    public MapAcoustics(BspMap map, string name, SurfaceAcoustics? surfaces = null)
    {
        _map = map;
        Name = name;
        _surfaces = surfaces;
        InitRoomVectors();
    }

    public string Name { get; }

    public BspMap Map => _map;

    /// <summary>
    /// Beyond the engine, for drawn walls: every change of room is followed at once (the engine waits for 48 units of walking and a
    /// 40 % change, and reuses the presets of rooms in sight) and the preset is built in detail (<see cref="DspAutoPreset.Construct"/>).
    /// </summary>
    public bool Detailed { get; init; }

    /// <summary>
    /// The preset heard under the open sky instead of a measured one; 0 measures there too. It goes through <c>dsp_automatic</c>, so
    /// walking in and out crossfades (switching <c>dsp_room</c> would cut one reverb and freeze the other's tail until the way back).
    /// </summary>
    public int OutdoorPreset { get; set; }

    /// <summary>The room the detector measured last (shape, size, reflectivity), or null.</summary>
    public string? LastRoom { get; private set; }

    /// <summary>Raised on the audio thread when the detector builds a new <c>dsp_automatic</c> preset (preset id, description).</summary>
    public event Action<int, string>? RoomChanged;

    /// <summary>
    /// Goes on numbering presets after <paramref name="previous"/>: the DSP ignores a preset id equal to the current one, so a new
    /// map starting over at the first slot would leave the old map's room playing.
    /// </summary>
    internal void ContinueAfter(MapAcoustics previous) => _storeNext = previous._storeNext;

    // ---- per frame -------------------------------------------------------------------------------------------

    /// <summary>The start of <c>S_Update</c>'s channel pass: trace budget reset, spatial delays, then the room detector.</summary>
    public void BeginFrame(double time, ListenerSetup listener, DspBus? bus)
    {
        _traceCount = 0;
        if (bus is not null)
        {
            SetSpatialDelays(time, listener, bus);
            CheckNewRoomDsp(time, listener, bus);
        }
    }

    /// <summary><c>SND_ChannelTraceReset</c>: when a frame made no trace, every sound may be traced again.</summary>
    public void EndFrame(IEnumerable<ObscureState> states)
    {
        if (_traceCount != 0)
        {
            return;
        }

        foreach (var s in states)
        {
            s.Traced = false;
        }
    }

    // ---- SND_GetGainObscured ---------------------------------------------------------------------------------

    /// <summary>
    /// The obscured gain (0–1) of a positioned, attenuated sound at <paramref name="source"/> heard from <paramref name="eye"/>.
    /// Loops keep being re-traced (two sounds per frame at most); one-shots only on their first pass.
    /// </summary>
    public double ObscuredGain(ObscureState ch, Vector3 eye, Vector3 source, int soundLevel, bool looping, double frameTime)
    {
        if ((!ch.FirstPass && !looping) || !ChannelOkToTrace(ch))
        {
            return FadeToNewGain(ch, -1, frameTime);
        }

        double gain = 1.0;
        var tr = _map.Trace(eye, source);
        ch.HiddenPoints = 0;
        if (tr.DidHit && tr.Fraction < 0.99)
        {
            // Extent points on two diagonals through the source, facing the listener, at half and full "radius" of the sound level.
            double radius = RadiusMin + ((RadiusMax - RadiusMin) * (soundLevel - DbMin) / (DbMax - DbMin));
            var forward = eye - source;
            forward = forward == Vector3.Zero ? Vector3.UnitX : Vector3.Normalize(forward);
            VectorVectors(forward, out var right, out var up);
            var vecl = up + right;
            if (source.Z > eye.Z + (10 * 12))
            {
                up.Z = -up.Z;
            }

            var vecr = Vector3.Normalize(up - right);
            vecl = Vector3.Normalize(vecl);
            var points = new[]
            {
                source + (vecl * (float)(radius / 2)),
                source + (vecr * (float)(radius / 2)),
                source + (vecl * (float)radius),
                source + (vecr * (float)radius),
            };

            int count = 0;
            foreach (var p in points)
            {
                var t = _map.Trace(eye, p);
                if (t.DidHit && t.Fraction < 0.99 && !t.StartSolid)
                {
                    count++;

                    // The first hidden point is free: at least two points and the centre must be hidden to lose any level.
                    if (count > 1)
                    {
                        gain *= Math.Pow(10, ObscuredGainDb / 20.0);
                    }
                }
            }

            ch.HiddenPoints = count;
        }

        return FadeToNewGain(ch, gain, frameTime);
    }

    private bool ChannelOkToTrace(ObscureState ch)
    {
        if (ch.FirstPass)
        {
            ch.Traced = true;
            return true;
        }

        if (_traceCount >= TraceUpdateMax || ch.Traced)
        {
            return false;
        }

        ch.Traced = true;
        _traceCount++;
        return true;
    }

    /// <summary><c>SND_FadeToNewGain</c>: −1 keeps fading to the current target; changes glide over 0.25 s.</summary>
    public static double FadeToNewGain(ObscureState ch, double newGain, double frameTime)
    {
        if (newGain == -1.0)
        {
            newGain = ch.Target;
        }

        if (ch.FirstPass || Math.Abs(newGain - ch.Gain) < 0.01)
        {
            ch.Gain = newGain;
            ch.Target = newGain;
            ch.Increment = 0;
            ch.FirstPass = false;
            return newGain;
        }

        ch.Increment = Math.Abs(frameTime / GainFadeTime * (newGain - ch.Gain));
        ch.Target = newGain;
        if (Math.Abs(ch.Gain - ch.Target) > 0.01)
        {
            ch.Gain = ch.Gain < ch.Target ? Math.Min(ch.Target, ch.Gain + ch.Increment) : Math.Max(ch.Target, ch.Gain - ch.Increment);
        }
        else
        {
            ch.Gain = ch.Target;
        }

        return ch.Gain;
    }

    /// <summary>Mathlib <c>VectorVectors</c>: right and up vectors for a forward vector.</summary>
    private static void VectorVectors(Vector3 forward, out Vector3 right, out Vector3 up)
    {
        if (forward.X == 0 && forward.Y == 0)
        {
            right = new Vector3(1, 0, 0);
            up = new Vector3(-forward.Z, 0, 0);
            return;
        }

        right = Vector3.Normalize(Vector3.Cross(forward, new Vector3(0, 0, 1)));
        up = Vector3.Normalize(Vector3.Cross(right, forward));
    }

    // ---- SND_SetSpatialDelays --------------------------------------------------------------------------------

    private const double WallTraceLength = 100.0 * 12.0;
    private const double SpatialWait = 0.25;
    private readonly int[,] _sspDist = new int[5, 3];
    private readonly float[] _sspPrevious = new float[5];
    private int _sspChan;
    private int _sspCycle;
    private double _sspLastChange = double.NegativeInfinity;

    /// <summary>The last left/right wall distances (game units) sent to <c>dsp_spatial</c>, NaN before the first.</summary>
    public (double Left, double Right) SpatialDistances { get; private set; } = (double.NaN, double.NaN);

    private void SetSpatialDelays(double time, ListenerSetup listener, DspBus bus)
    {
        if (bus.SpatialPreset == 0)
        {
            return;
        }

        if (_sspChan == 0 && _sspCycle == 0 && Math.Abs(time - _sspLastChange) < SpatialWait)
        {
            return;
        }

        // Three traces per ear (sideways, sideways-forward, sideways-back), one per frame; stereo device: 2 ears.
        const int chanMax = 2;
        if (++_sspCycle == 3)
        {
            _sspCycle = 0;
            if (++_sspChan >= chanMax)
            {
                _sspChan = 0;
            }
        }

        var (forward, right) = Axes2D(listener.Yaw);
        var dir = _sspChan == 0 ? -right : right;
        var dir2 = _sspCycle == 0 ? dir : _sspCycle == 1 ? forward * 0.5f : -forward * 0.5f;
        dir = (dir + dir2) / 2f;

        var eye = listener.Origin;
        var tr = _map.Trace(eye, eye + (dir * (float)WallTraceLength));
        double dist = tr.DidHit ? (tr.EndPos - eye).Length() : WallTraceLength;
        _sspDist[_sspChan, _sspCycle] = (int)dist;

        if (_sspCycle != 0 || _sspChan != 0)
        {
            return;
        }

        for (int chan = 0; chan < chanMax; chan++)
        {
            float v = (_sspDist[chan, 0] + _sspDist[chan, 1] + _sspDist[chan, 2]) / 3f;
            float vp = _sspPrevious[chan];

            // Only a change of 10 % or more is passed on, once both ears have their values.
            if (vp != v && (int)v != 0 && PercentDifference(v, vp) >= 0.1 && (chan & 1) == 1)
            {
                double vr = Math.Min(v, 50 * 12.0);
                double vl = Math.Min(_sspPrevious[chan - 1], 50 * 12.0);
                bus.SetSpatialDelay(chan - 1, vl);
                bus.SetSpatialDelay(chan, vr);
                SpatialDistances = (vl, vr);
            }

            _sspPrevious[chan] = v;
        }

        _sspLastChange = time;
    }

    /// <summary>Forward and right on the horizontal plane for a Source yaw (<c>ConvertListenerVectorTo2D</c>).</summary>
    private static (Vector3 Forward, Vector3 Right) Axes2D(double yawDegrees)
    {
        double yaw = yawDegrees * Math.PI / 180;
        var forward = new Vector3((float)Math.Cos(yaw), (float)Math.Sin(yaw), 0);
        var right = new Vector3((float)Math.Sin(yaw), (float)-Math.Cos(yaw), 0);
        return (forward, right);
    }

    /// <summary><c>PercentDifference</c>: 0..1 difference between two values.</summary>
    private static float PercentDifference(float a, float b)
    {
        if ((int)a == 0 && (int)b == 0)
        {
            return 0;
        }

        if ((int)a == 0 || (int)b == 0)
        {
            return 1;
        }

        return 1f - (a > b ? b / a : a / b);
    }

    // ---- DAS: automatic room detection -----------------------------------------------------------------------

    private const int Walls = 20;
    private const double RoomTraceLength = 400.0 * 12.0;
    private const double AutoWait = 0.25;
    private const double DistMin = 4.0 * 12.0;
    private const double DistMax = 40.0 * 12.0;
    private const double DistMaxOutside = 100.0 * 12.0;
    private const int DiagUp = 8;
    private const int Up = 18;
    private const int Down = 19;
    private const double ReflectivitySky = 0.0;
    private const int DoorHeight = 112;
    private const int WallHeight = 128;
    private const int LowCeilingHeight = 108;
    private const int TraceMask = BspMap.ContentsSolid | BspMap.ContentsMoveable | BspMap.ContentsWindow;

    private readonly Vector3[] _vec = new Vector3[Walls];
    private readonly RoomNode[] _nodes = Enumerable.Range(0, DspAutoPreset.AutoCount).Select(_ => new RoomNode()).ToArray();
    private RoomState _room = new();
    private RoomNode? _lastNode;
    private int _checkNext;
    private int _storeNext;
    private bool _allChecked;
    private int _checkedCount;
    private bool _createNewNode;
    private bool _roomInit;

    private sealed class RoomState
    {
        public int[] Dist = new int[Walls];
        public float[] Reflect = new float[Walls];
        public float[] SkyHits = new float[Walls];
        public Vector3[] Hit = new Vector3[Walls];
        public Vector3 Player;
        public Vector3 PlayerEyes;
        public int WidthMax;
        public int LengthMax;
        public int HeightMax;
        public float ReflAvg;
        public float[] ReflWalls = new float[6];
        public float SkyPct;
        public double LastDspChange = double.NegativeInfinity;
        public int Wall;
        public bool SkyAbove;
        public bool Ready;
        public int LowCeiling;

        public RoomState Copy()
        {
            var c = (RoomState)MemberwiseClone();
            c.Dist = (int[])Dist.Clone();
            c.Reflect = (float[])Reflect.Clone();
            c.SkyHits = (float[])SkyHits.Clone();
            c.Hit = (Vector3[])Hit.Clone();
            c.ReflWalls = (float[])ReflWalls.Clone();
            return c;
        }
    }

    private sealed class RoomNode
    {
        public Vector3 Player;
        public bool Used;
        public bool SeesPlayer;
        public int Preset;
        public double RangeMax;
        public double Dist;
        public RoomState Room = new();
        public string? Description;
    }

    private void InitRoomVectors()
    {
        float vl = (float)RoomTraceLength;
        float vlu = (float)(RoomTraceLength * 0.52);
        float vlu2 = (float)(RoomTraceLength * 0.48); // not perfect diagonals
        _vec[0] = new(vl, 0, 0);
        _vec[1] = new(-vl, 0, 0);
        _vec[2] = new(0, vl, 0);
        _vec[3] = new(0, -vl, 0);
        _vec[4] = new(-vlu, vlu2, 0);
        _vec[5] = new(vlu, -vlu2, 0);
        _vec[6] = new(vlu, vlu2, 0);
        _vec[7] = new(-vlu, -vlu2, 0);
        _vec[8] = new(vlu, vlu2, vlu / 2);
        _vec[9] = new(vlu, vlu2, vlu);
        _vec[10] = new(vlu / 2, vlu2 / 2, vlu);
        _vec[11] = new(-vlu, -vlu2, vlu / 2);
        _vec[12] = new(-vlu, -vlu2, vlu);
        _vec[13] = new(-vlu / 2, -vlu2 / 2, vlu);
        _vec[14] = new(-vlu, 0, vlu);
        _vec[15] = new(0, vlu / 2, vlu);
        _vec[16] = new(0, -vlu, vlu);
        _vec[17] = new(vlu / 2, 0, vlu);
        _vec[18] = new(0, 0, vl);
        _vec[19] = new(0, 0, -vl);
    }

    /// <summary><c>DAS_CheckNewRoomDSP</c>: at most three room traces per call; when a new room is found, sets <c>dsp_automatic</c>.</summary>
    private void CheckNewRoomDsp(double time, ListenerSetup listener, DspBus bus)
    {
        if (!bus.AutomaticEnabled || bus.Library is not { } library)
        {
            _roomInit = false;
            return;
        }

        if (!_roomInit)
        {
            _roomInit = true;
            _room = new RoomState();
        }

        if (Math.Abs(time - _room.LastDspChange) < AutoWait)
        {
            return;
        }

        bool ready = false;
        for (int i = 0; i < 3; i++)
        {
            ready = UpdateRoomSize(listener.Origin);
        }

        if (!ready)
        {
            return;
        }

        // A timed preset would never end here: dsp_automatic has no "back to the one before".
        int outdoors = OutdoorPreset;
        if (_room.SkyAbove && outdoors > 0 && library.Find(outdoors) is { Duration: <= 0 })
        {
            if (bus.AutomaticPreset != outdoors)
            {
                bus.AutomaticPreset = outdoors;
                _room.LastDspChange = time;
            }

            LastRoom = FormattableString.Invariant($"open sky, the soundscape's own dsp {outdoors}");
            _lastNode = null; // whatever comes next is another room
            ResetNodes();
            return;
        }

        if (!_createNewNode && !Detailed)
        {
            if (!CheckNextNode())
            {
                return;
            }

            // A node that sees the listener gives its preset.
            int preset = GetDspPreset(_room.SkyAbove);
            if (preset != -1)
            {
                if (preset != bus.AutomaticPreset)
                {
                    _room.LastDspChange = time;
                }

                bus.AutomaticPreset = preset;
                LastRoom = _lastNode!.Description;
                ResetNodes();
                return;
            }
        }

        _createNewNode = true;
        if (CheckNewRoom())
        {
            var surfaces = _room.ReflWalls.Select(r => (double)r).ToArray();
            var shape = new RoomShape(_room.SkyAbove, _room.WidthMax, _room.LengthMax, _room.HeightMax, 0, _room.ReflAvg, surfaces);
            int node = _storeNext;
            int preset = DspAutoPreset.Construct(library, shape, node, out int shapeKind, Detailed);
            bus.AutomaticPreset = preset;
            _room.LastDspChange = time;
            StoreNode(preset);
            _lastNode!.Description = LastRoom = FormattableString.Invariant(
                $"{DspAutoPreset.ShapeName(shapeKind)} {_room.LengthMax / 12.0:0}×{_room.WidthMax / 12.0:0} ft, {_room.HeightMax / 12.0:0} ft high{(_room.SkyAbove ? ", sky above" : string.Empty)}, reflectivity {_room.ReflAvg:0.00}");
            RoomChanged?.Invoke(preset, LastRoom);
        }

        ResetNodes();
    }

    private void ResetNodes()
    {
        foreach (var n in _nodes)
        {
            n.SeesPlayer = false;
            n.Dist = 0;
        }

        _allChecked = false;
        _checkedCount = 0;
        _createNewNode = false;
        _room.Ready = false;
    }

    private bool CheckNextNode()
    {
        if (_allChecked)
        {
            return true;
        }

        for (int j = 0; j < _nodes.Length; j++)
        {
            _checkedCount++;
            var node = _nodes[_checkNext];
            _checkNext = (_checkNext + 1) % _nodes.Length;
            if (node.Used && NodeInRange(node) && TraceNodeToPlayer(node))
            {
                break;
            }
        }

        if (_checkedCount >= _nodes.Length)
        {
            _allChecked = true;
        }

        return _allChecked;
    }

    private bool NodeInRange(RoomNode node)
    {
        node.Dist = (_room.Player - node.Player).Length();
        return node.Dist <= node.RangeMax;
    }

    private bool TraceNodeToPlayer(RoomNode node)
    {
        var tr = _map.Trace(_room.Player, node.Player, TraceMask);
        double dist = (_room.Player - node.Player).Length();
        node.SeesPlayer = !tr.DidHit && dist <= DistMax;
        if (node.SeesPlayer)
        {
            node.Dist = dist;
        }

        return node.SeesPlayer;
    }

    /// <summary><c>DAS_GetDspPreset</c>: the preset of the visible node with the largest floor area on the listener's side (inside/outside).</summary>
    private int GetDspPreset(bool outside)
    {
        int preset = -1;
        int areaMax = 0;
        foreach (var n in _nodes)
        {
            if (n.Used && n.SeesPlayer && n.Room.SkyAbove == outside)
            {
                int area = n.Room.WidthMax * n.Room.LengthMax;
                if (area > areaMax)
                {
                    areaMax = area;
                    preset = n.Preset;
                    _lastNode = n;
                }
            }
        }

        return preset;
    }

    private void StoreNode(int preset)
    {
        var node = _nodes[_storeNext];
        _storeNext = (_storeNext + 1) % _nodes.Length;
        node.Preset = preset;
        node.Used = true;
        node.Player = _room.Player;
        node.RangeMax = !_room.SkyAbove ? Math.Min(DistMax, Math.Min(_room.WidthMax * 5, _room.LengthMax)) : DistMaxOutside;
        node.SeesPlayer = false;
        node.Dist = 0;
        node.Room = _room.Copy();
        _lastNode = node;
    }

    /// <summary><c>DAS_CheckNewRoom</c>: whether the measured room differs enough from the last node's to lay down a new node.</summary>
    private bool CheckNewRoom()
    {
        var prev = _lastNode?.Room;
        if (Detailed)
        {
            // Not the engine's test: any change that can be heard, against the room of the preset now playing.
            return prev is null || _room.SkyAbove != prev.SkyAbove
                || PercentDifference(_room.WidthMax, prev.WidthMax) > 0.15
                || PercentDifference(_room.LengthMax, prev.LengthMax) > 0.15
                || PercentDifference(_room.HeightMax, prev.HeightMax) > 0.15
                || _room.ReflWalls.Where((r, i) => Math.Abs(r - prev.ReflWalls[i]) > 0.05).Any();
        }

        bool newRoom = true;
        if (prev is not null)
        {
            var d = _room.Player - prev.Player;
            if (new Vector2(d.X, d.Y).Length() <= DistMin)
            {
                return false;
            }

            float dw = prev.WidthMax != 0 ? (float)_room.WidthMax / prev.WidthMax : 0;
            float dw2 = prev.LengthMax != 0 ? (float)_room.LengthMax / prev.LengthMax : 0;
            if (dw > 1)
            {
                dw = 1 / dw;
            }

            // As in the engine: a length ratio above 1 overwrites the width ratio, not its own.
            if (dw2 > 1)
            {
                dw = 1 / dw2;
            }

            int changed = (1 - dw >= 0.4 ? 1 : 0) + (1 - dw2 >= 0.4 ? 1 : 0);
            newRoom = changed >= 1 || _room.SkyAbove != prev.SkyAbove;
        }

        if (newRoom && _room.LowCeiling != 0 && _room.LowCeiling < _room.HeightMax && (float)_room.LowCeiling / _room.HeightMax < 0.8)
        {
            return false; // a doorway, a pipe or a narrow bridge overhead
        }

        return newRoom;
    }

    /// <summary><c>DAS_UpdateRoomSize</c>: one trace per call; true once all 20 directions are measured at a good spot.</summary>
    private bool UpdateRoomSize(Vector3 eye)
    {
        var room = _room;
        if (room.Ready)
        {
            return true;
        }

        int wall = room.Wall;
        if (wall == 0 && !StartTraceChecks(room, eye))
        {
            return false;
        }

        bool height = wall >= DiagUp;
        var start = height ? room.PlayerEyes : room.Player;
        var end = start + _vec[wall];

        var tr = _map.Trace(start, end, BspMap.ContentsSolid);
        if (!HitSolid(tr) && !height)
        {
            tr = _map.Trace(start, end, TraceMask);
        }

        double dist = RoomTraceLength;
        double reflectivity = ReflectivitySky;
        bool sky = HitSky(tr);
        if (sky && !height)
        {
            dist = 1.0; // horizontal sky hits do not count as distance
        }

        if (HitSolid(tr))
        {
            reflectivity = _surfaces?.Reflectivity(tr.Material) ?? SurfaceProperties.NormalReflectivity;
            dist = (tr.EndPos - tr.Start).Length();
            var hit = tr.EndPos.Z >= tr.Start.Z ? tr.EndPos : tr.Start;
            if (height && wall != Down)
            {
                // Bounce straight down from the ceiling to measure floor-to-ceiling.
                var down = _map.Trace(hit, hit + new Vector3(0, 0, (float)-RoomTraceLength), TraceMask);
                if (down.DidHit)
                {
                    dist = (down.EndPos - down.Start).Length();
                }
            }
        }

        room.Dist[wall] = (int)dist;
        room.Reflect[wall] = (float)Math.Clamp(reflectivity, 0, 1);
        room.SkyHits[wall] = sky ? 0.1f : 0f;
        room.Wall++;
        if (room.Wall == Walls)
        {
            bool good = CalcRoomProps(room, Detailed);
            room.Wall = 0;
            room.Ready = good;
            return good;
        }

        return false;
    }

    private static bool HitSolid(BspTrace tr) => tr.DidHit && (tr.SurfaceFlags & BspMap.SurfSky) == 0;

    private static bool HitSky(BspTrace tr) =>
        (tr.DidHit && (tr.SurfaceFlags & BspMap.SurfSky) != 0) || (!tr.DidHit && tr.EndPos.Z - tr.Start.Z > 200 * 12.0f);

    /// <summary><c>DAS_StartTraceChecks</c>: find the floor and ceiling and pick the height the walls are traced from.</summary>
    private bool StartTraceChecks(RoomState room, Vector3 eye)
    {
        room.PlayerEyes = eye;
        room.Player = eye;
        room.HeightMax = room.WidthMax = room.LengthMax = 0;
        room.LowCeiling = 0;
        var down = _map.Trace(eye, eye + _vec[Down], TraceMask);
        if (down.DidHit && Math.Abs(down.EndPos.Z - down.Start.Z) > 72)
        {
            return false; // jumping or in the air
        }

        var up = _map.Trace(eye, eye + _vec[Up], TraceMask);
        if (HitSolid(down))
        {
            int h = (int)Math.Abs(up.EndPos.Z - up.Start.Z) + (int)Math.Abs(down.EndPos.Z - down.Start.Z);
            float floor = Math.Min(down.EndPos.Z, down.Start.Z);
            if (h > LowCeilingHeight && h <= WallHeight)
            {
                room.Player.Z = h > DoorHeight ? floor + DoorHeight + 1 : floor + h - 1;
            }
            else if (h > WallHeight)
            {
                room.Player.Z = floor + WallHeight + 1;
            }
            else
            {
                room.Player.Z = floor + h - 1;
                room.LowCeiling = h;
            }
        }

        return true;
    }

    /// <summary><c>DAS_CalcRoomProps</c>: width, length, height, reflectivities and sky from the 20 traces.</summary>
    private static bool CalcRoomProps(RoomState room, bool detailed)
    {
        bool diagonalSky = false;
        for (int i = DiagUp; i < Up; i++)
        {
            diagonalSky |= room.SkyHits[i] > 0;
        }

        if (diagonalSky && !(room.SkyHits[Up] > 0) && !detailed)
        {
            return false; // under an overhang, or just inside a window or doorway
        }

        var dist = new int[4];
        for (int i = 0; i < DiagUp; i += 2)
        {
            dist[i / 2] = room.Dist[i] + room.Dist[i + 1];
        }

        // Axis pair or diagonal pair: the larger area if they differ by more than 25 %, else the one with the longest span.
        float area1 = dist[0] * dist[1];
        float area2 = dist[2] * dist[3];
        area1 = (int)area1 == 0 ? 1 : area1;
        area2 = (int)area2 == 0 ? 1 : area2;
        int j;
        if (PercentDifference(area1, area2) > 0.25)
        {
            j = area1 > area2 ? 0 : 2;
        }
        else
        {
            int iMax = 0;
            int dmax = 0;
            for (int i = 0; i < 4; i++)
            {
                if (dist[i] > dmax)
                {
                    dmax = dist[i];
                    iMax = i;
                }
            }

            j = iMax > 1 ? 2 : 0;
        }

        if (detailed && room.SkyHits[Up] == 0)
        {
            // A ray that got out through a doorway must not stretch the room: use the pair of spans that stayed inside.
            bool Leaks(int first) => Enumerable.Range(first, 4).Any(i => room.Reflect[i] == 0);
            if (Leaks(j * 2) && !Leaks(j == 0 ? 4 : 0))
            {
                j = 2 - j;
            }
        }

        room.WidthMax = Math.Min(dist[j], dist[j + 1]);
        room.LengthMax = Math.Max(dist[j], dist[j + 1]);
        int heightMax = 0;
        for (int i = DiagUp; i < Down; i++)
        {
            heightMax = Math.Max(heightMax, room.Dist[i]);
        }

        room.HeightMax = detailed && room.SkyHits[Up] == 0 ? room.Dist[Up] : heightMax;

        float refl = 0;
        for (int k = 0, i = j * 2; i < 4 + (j * 2); i++, k++)
        {
            refl += room.Reflect[i];
            room.ReflWalls[k] = room.Reflect[i];
        }

        room.ReflWalls[4] = 0;
        for (int i = DiagUp; i < Down; i++)
        {
            if (room.Reflect[i] == 0)
            {
                room.ReflWalls[4] = 0;
                break;
            }

            room.ReflWalls[4] = room.Reflect[i];
        }

        refl += room.ReflWalls[4] + room.Reflect[Down];
        room.ReflWalls[5] = room.Reflect[Down];
        room.ReflAvg = refl / 6f;

        float skyPct = 0;
        for (int i = j * 2; i < 4 + (j * 2); i++)
        {
            skyPct += room.SkyHits[i];
        }

        for (int i = DiagUp; i < Down; i++)
        {
            if (room.SkyHits[i] > 0)
            {
                skyPct += room.SkyHits[i];
                break;
            }
        }

        room.SkyPct = skyPct + room.SkyHits[Down];
        room.SkyAbove = false;
        for (int i = DiagUp; i < Down; i++)
        {
            room.SkyAbove |= room.SkyHits[i] > 0;
        }

        if (detailed)
        {
            room.SkyAbove = room.SkyHits[Up] > 0; // a doorway in sight does not take the roof off
            room.ReflWalls[4] = room.Reflect[Up];
        }

        return true;
    }
}
