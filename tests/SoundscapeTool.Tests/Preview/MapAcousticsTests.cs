using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using SoundscapeTool.Audio.Dsp;
using SoundscapeTool.Audio.Mixing;
using SoundscapeTool.Core.Model;
using SoundscapeTool.Preview;
using SoundscapeTool.SourceFs.Maps;
using SoundscapeTool.Tests.Audio;

namespace SoundscapeTool.Tests.Preview;

/// <summary>Writes a minimal VBSP v20: axis-aligned box brushes, one node whose both sides lead to the one leaf holding them all.</summary>
internal static class TestBsp
{
    public sealed record Box(Vector3 Min, Vector3 Max, string Material = "concrete/wall", bool Sky = false);

    public static BspMap Map(params Box[] boxes) => BspMap.Load(Build(boxes));

    /// <summary>A closed room: six slabs 16 units thick around the inside volume <paramref name="min"/>–<paramref name="max"/>.</summary>
    public static Box[] Room(Vector3 min, Vector3 max, string material = "concrete/wall", bool skyCeiling = false)
    {
        const float t = 16;
        return new[]
        {
            new Box(new(min.X - t, min.Y - t, min.Z - t), new(min.X, max.Y + t, max.Z + t), material),
            new Box(new(max.X, min.Y - t, min.Z - t), new(max.X + t, max.Y + t, max.Z + t), material),
            new Box(new(min.X, min.Y - t, min.Z - t), new(max.X, min.Y, max.Z + t), material),
            new Box(new(min.X, max.Y, min.Z - t), new(max.X, max.Y + t, max.Z + t), material),
            new Box(new(min.X, min.Y, min.Z - t), new(max.X, max.Y, min.Z), material),
            new Box(new(min.X, min.Y, max.Z), new(max.X, max.Y, max.Z + t), skyCeiling ? "tools/toolsskybox" : material, skyCeiling),
        };
    }

    public static byte[] Build(params Box[] boxes) => Build(null, boxes);

    /// <summary>With <paramref name="waterBelowZ"/>, the node's plane is that height: water below it, open air above.</summary>
    public static byte[] Build(float? waterBelowZ, params Box[] boxes)
    {
        var lumps = new Dictionary<int, (byte[] Data, int Version)>();
        var planes = new MemoryStream();
        var sides = new MemoryStream();
        var brushes = new MemoryStream();
        var texinfo = new MemoryStream();
        var texdata = new MemoryStream();
        var strings = new MemoryStream();
        var table = new MemoryStream();

        void Plane(Vector3 n, float d)
        {
            W(planes, n.X); W(planes, n.Y); W(planes, n.Z); W(planes, d); W(planes, 0);
        }

        if (waterBelowZ is { } surface)
        {
            Plane(Vector3.UnitZ, surface);
        }
        else
        {
            Plane(new Vector3(1, 0, 0), 1e6f); // the node's plane: everything lies behind it
        }

        int planeCount = 1;
        for (int b = 0; b < boxes.Length; b++)
        {
            var box = boxes[b];
            W(brushes, b * 6); W(brushes, 6); W(brushes, BspMap.ContentsSolid);
            var faces = new (Vector3 N, float D)[]
            {
                (Vector3.UnitX, box.Max.X), (-Vector3.UnitX, -box.Min.X),
                (Vector3.UnitY, box.Max.Y), (-Vector3.UnitY, -box.Min.Y),
                (Vector3.UnitZ, box.Max.Z), (-Vector3.UnitZ, -box.Min.Z),
            };
            foreach (var (n, d) in faces)
            {
                Plane(n, d);
                W16(sides, (short)planeCount++); W16(sides, (short)b); W16(sides, 0); W16(sides, 0);
            }

            var ti = new byte[72];
            BinaryPrimitives.WriteInt32LittleEndian(ti.AsSpan(64), box.Sky ? BspMap.SurfSky : 0);
            BinaryPrimitives.WriteInt32LittleEndian(ti.AsSpan(68), b);
            texinfo.Write(ti);
            var td = new byte[32];
            BinaryPrimitives.WriteInt32LittleEndian(td.AsSpan(12), b);
            texdata.Write(td);
            W(table, (int)strings.Length);
            strings.Write(Encoding.ASCII.GetBytes(box.Material + "\0"));
        }

        var node = new byte[32];
        BinaryPrimitives.WriteInt32LittleEndian(node.AsSpan(4), waterBelowZ is null ? -1 : -2); // front: leaf 1 (air) when split
        BinaryPrimitives.WriteInt32LittleEndian(node.AsSpan(8), -1);
        var leaf = new byte[waterBelowZ is null ? 32 : 64];
        // traces only clip brushes in leaves whose contents match
        BinaryPrimitives.WriteInt32LittleEndian(leaf, BspMap.ContentsSolid | (waterBelowZ is null ? 0 : BspMap.ContentsWater));
        BinaryPrimitives.WriteUInt16LittleEndian(leaf.AsSpan(26), (ushort)boxes.Length);
        var leafBrushes = new MemoryStream();
        for (int b = 0; b < boxes.Length; b++)
        {
            W16(leafBrushes, (short)b);
        }

        lumps[0] = (Encoding.ASCII.GetBytes("{\n\"classname\" \"worldspawn\"\n}\n\0"), 0);
        lumps[1] = (planes.ToArray(), 0);
        lumps[2] = (texdata.ToArray(), 0);
        lumps[5] = (node, 0);
        lumps[6] = (texinfo.ToArray(), 0);
        lumps[10] = (leaf, 1);
        lumps[17] = (leafBrushes.ToArray(), 0);
        lumps[18] = (brushes.ToArray(), 0);
        lumps[19] = (sides.ToArray(), 0);
        lumps[43] = (strings.ToArray(), 0);
        lumps[44] = (table.ToArray(), 0);

        var file = new MemoryStream();
        file.Write(Encoding.ASCII.GetBytes("VBSP"));
        W(file, 20);
        int offset = 1036;
        var body = new MemoryStream();
        for (int i = 0; i < 64; i++)
        {
            var (data, version) = lumps.TryGetValue(i, out var l) ? l : (Array.Empty<byte>(), 0);
            W(file, data.Length == 0 ? 0 : offset + (int)body.Length);
            W(file, data.Length);
            W(file, version);
            W(file, 0);
            body.Write(data);
        }

        W(file, 1);
        body.Position = 0;
        body.CopyTo(file);
        return file.ToArray();
    }

    private static void W(Stream s, int v)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(b, v);
        s.Write(b);
    }

    private static void W(Stream s, float v)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(b, v);
        s.Write(b);
    }

    private static void W16(Stream s, short v)
    {
        Span<byte> b = stackalloc byte[2];
        BinaryPrimitives.WriteInt16LittleEndian(b, v);
        s.Write(b);
    }
}

public sealed class BspMapTests
{
    [Fact]
    public void Point_contents_finds_the_leaf_on_each_side_of_a_node_like_CM_PointContents()
    {
        var map = BspMap.Load(TestBsp.Build(waterBelowZ: 100f));

        Assert.NotEqual(0, map.PointContents(new Vector3(0, 0, 50)) & BspMap.MaskWater);   // behind the plane: the water leaf
        Assert.Equal(0, map.PointContents(new Vector3(0, 0, 150)) & BspMap.MaskWater);     // in front: open air
        Assert.Equal(0, map.PointContents(new Vector3(0, 0, 100)) & BspMap.MaskWater);     // on the plane counts as front (d < 0 goes back)
    }

    [Fact]
    public void A_ray_stops_at_the_first_brush_face_and_reports_its_material_and_sky_flag()
    {
        var map = TestBsp.Map(
            new TestBsp.Box(new(100, -50, -50), new(120, 50, 50), "metal/plate"),
            new TestBsp.Box(new(-50, -50, 200), new(50, 50, 220), "tools/toolsskybox", Sky: true));

        var wall = map.Trace(Vector3.Zero, new Vector3(1000, 0, 0));
        Assert.True(wall.DidHit);
        Assert.Equal(100, wall.EndPos.X, 0.1);
        Assert.Equal("metal/plate", wall.Material);
        Assert.Equal(-Vector3.UnitX, wall.Normal);

        var sky = map.Trace(Vector3.Zero, new Vector3(0, 0, 1000));
        Assert.True((sky.SurfaceFlags & BspMap.SurfSky) != 0);

        Assert.False(map.Trace(Vector3.Zero, new Vector3(0, 1000, 0)).DidHit);
        Assert.False(map.Trace(Vector3.Zero, new Vector3(50, 0, 0)).DidHit); // ends before the wall
        Assert.Equal(2, map.BrushCount);
    }

    [Fact]
    public void Files_that_are_not_bsp_are_refused() =>
        Assert.Throws<InvalidDataException>(() => BspMap.Load(new byte[2000]));
}

public sealed class SurfaceAcousticsTests
{
    [Fact]
    public void Reflectivity_follows_the_material_surfaceprop_its_base_and_the_default_entry()
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["scripts/surfaceproperties_manifest.txt"] = """surfaceprops_manifest { "file" "scripts/surfaceproperties.txt" "file" "scripts/surfaceproperties_mod.txt" }""",
            ["scripts/surfaceproperties.txt"] = """
                "default" { "audioreflectivity" "0.66" }
                "metal" { "base" "default" "audioreflectivity" "0.83" }
                "metalvent" { "base" "metal" }
                "carpet" { "audioreflectivity" "0.03" }
                """,
            ["scripts/surfaceproperties_mod.txt"] = """ "carpet" { "audioreflectivity" "0.2" } """,
            ["materials/metal/vent.vmt"] = """ "LightmappedGeneric" { "$basetexture" "x" "$surfaceprop" "metalvent" } """,
            ["materials/floor/rug.vmt"] = """ "patch" { "include" "materials/floor/carpet.vmt" } """,
            ["materials/floor/carpet.vmt"] = """ "LightmappedGeneric" { "$surfaceprop" "carpet" } """,
            ["materials/plain.vmt"] = """ "LightmappedGeneric" { "$basetexture" "x" } """,
        };
        var acoustics = new SurfaceAcoustics(p => files.GetValueOrDefault(p), SurfaceProperties.Load(p => files.GetValueOrDefault(p)));

        Assert.Equal(0.83, acoustics.Reflectivity("metal/vent")); // inherited from "metal"
        Assert.Equal(0.2, acoustics.Reflectivity("floor/rug")); // patch → include; the later file wins
        Assert.Equal(0.66, acoustics.Reflectivity("plain")); // no $surfaceprop → "default"
        Assert.Equal(0.66, acoustics.Reflectivity("missing/material"));
        Assert.Equal(SurfaceProperties.NormalReflectivity, new SurfaceProperties().AudioReflectivity("anything"));
    }
}

public sealed class DspAutoPresetTests
{
    private const string Templates = """
        { 102 LINEAR 0.3 0.8 0.0 0.0 80 0.5
            { RVA 80.0 30.0 2 0.78 1.1 6000 1 0 0 0 0 0 0 0 0 0 } }
        { 103 LINEAR 0.32 0.8 0.0 0.0 80 0.5
            { RVA 300.0 120.0 4 0.9 1.2 2000 1 0 0 0 0 0 0 0 0 0 } }
        """;

    private static readonly double[] Walls = { 0.66, 0.66, 0.66, 0.66, 0.66, 0.66 };

    [Fact]
    public void A_small_room_starts_from_the_min_template_and_takes_the_cutoff_from_its_reflectivity()
    {
        var library = DspPresetFile.Parse(Templates);
        int id = DspAutoPreset.Construct(library, new RoomShape(false, 80, 100, 96, 0, 0.66, Walls), 3, out int shape);

        Assert.Equal(63, id); // 60 + node
        Assert.Equal("room", DspAutoPreset.ShapeName(shape));
        var rva = library.Find(63)!.Processors[0];
        Assert.Equal(0.78, rva.Get(3), 3); // size index 0: the min value
        Assert.Equal(4000, rva.Get(5), 1); // reflectivity class 2 of 4: halfway from max (2000) to min (6000)
        Assert.Equal(0.3, library.Find(63)!.MixMin, 3);
    }

    [Fact]
    public void A_large_room_starts_from_the_max_template_and_interpolates_by_size()
    {
        var library = DspPresetFile.Parse(Templates);
        DspAutoPreset.Construct(library, new RoomShape(false, 1500, 2000, 300, 0, 0.66, Walls), 0, out _);

        var preset = library.Find(60)!;
        Assert.Equal(0.32, preset.MixMin, 3);
        Assert.Equal(0.78 + (0.12 * 0.8), preset.Processors[0].Get(3), 3);
        Assert.Equal(80 + (220 * 0.64), preset.Processors[0].Get(0), 2); // size_max interpolates exponentially
    }

    [Theory]
    [InlineData(false, 40, 400, 96, "duct")]
    [InlineData(false, 80, 400, 96, "hall")]
    [InlineData(false, 150, 900, 200, "tunnel")]
    [InlineData(true, 600, 700, 400, "courtyard")]
    [InlineData(true, 120, 700, 400, "alley")]
    [InlineData(true, 300, 1500, 400, "street")]
    public void Rooms_are_classified_like_ADSP_GetAutoShape(bool sky, int width, int length, int height, string expected)
    {
        DspAutoPreset.Construct(DspPresetFile.Parse(Templates), new RoomShape(sky, width, length, height, 0, 0.66, Walls), 0, out int shape);
        Assert.Equal(expected, DspAutoPreset.ShapeName(shape));
    }

    [Fact]
    public void Open_sides_under_the_sky_make_an_open_shape()
    {
        var walls = new[] { 0.0, 0.66, 0.66, 0.66, 0, 0.66 };
        DspAutoPreset.Construct(DspPresetFile.Parse(Templates), new RoomShape(true, 600, 700, 400, 0, 0.5, walls), 0, out int shape);
        Assert.Equal("open courtyard", DspAutoPreset.ShapeName(shape));
    }
}

public sealed class MapAcousticsTests
{
    private const int Rate = 44100;

    private static readonly double ThreePointsHidden = Math.Pow(10, 3 * -2.70 / 20);

    private static TestBsp.Box BigWall(float x) => new(new(x, -4000, -4000), new(x + 16, 4000, 4000));

    [Fact]
    public void A_sound_behind_a_wall_loses_2_7_dB_per_hidden_extent_point_after_the_first()
    {
        var map = new MapAcoustics(TestBsp.Map(BigWall(200)), "wall");
        var gain = map.ObscuredGain(new ObscureState(), Vector3.Zero, new Vector3(500, 0, 0), 75, looping: true, frameTime: 0.01);
        Assert.Equal(ThreePointsHidden, gain, 4);

        var open = new MapAcoustics(TestBsp.Map(BigWall(800)), "far wall");
        Assert.Equal(1, open.ObscuredGain(new ObscureState(), Vector3.Zero, new Vector3(500, 0, 0), 75, true, 0.01));
    }

    [Fact]
    public void A_thin_pillar_hiding_only_the_centre_costs_nothing()
    {
        var map = new MapAcoustics(TestBsp.Map(new TestBsp.Box(new(200, -8, -8), new(216, 8, 8))), "pillar");
        var state = new ObscureState();
        Assert.Equal(1, map.ObscuredGain(state, Vector3.Zero, new Vector3(500, 0, 0), 75, true, 0.01));
        Assert.Equal(0, state.HiddenPoints);
    }

    [Fact]
    public void Obscured_gain_changes_glide_geometrically_and_snap_within_0_01()
    {
        var state = new ObscureState();
        Assert.Equal(1, MapAcoustics.FadeToNewGain(state, 1, 0.05)); // first pass: set at once
        Assert.Equal(1 - (0.05 / 0.25 * 0.6), MapAcoustics.FadeToNewGain(state, 0.4, 0.05), 6);
        for (int i = 0; i < 30; i++) // each frame covers frametime/0.25 of what is left
        {
            MapAcoustics.FadeToNewGain(state, -1, 0.05);
        }

        Assert.Equal(0.4, state.Gain, 6);
    }

    [Fact]
    public void Only_two_sounds_are_re_traced_per_frame_after_their_first_pass()
    {
        var map = new MapAcoustics(TestBsp.Map(BigWall(200)), "wall");
        var states = Enumerable.Range(0, 4).Select(_ => new ObscureState()).ToArray();
        foreach (var s in states)
        {
            map.ObscuredGain(s, Vector3.Zero, new Vector3(500, 0, 0), 75, true, 0.01); // first pass, always traced
        }

        map.BeginFrame(0, ListenerSetup.ConsoleCommand(), null);
        map.EndFrame(states); // a frame without traces frees every sound for re-tracing (SND_ChannelTraceReset)
        Assert.All(states, s => Assert.False(s.Traced));

        map.BeginFrame(0.01, ListenerSetup.ConsoleCommand(), null);
        foreach (var s in states)
        {
            map.ObscuredGain(s, Vector3.Zero, new Vector3(500, 0, 0), 75, true, 0.01);
        }

        Assert.Equal(2, states.Count(s => s.Traced));
    }

    [Fact]
    public void Wall_distances_left_and_right_set_the_dsp_spatial_delays()
    {
        // Facing +X (yaw 0): left is +Y. Walls 100 units to the left and 300 to the right.
        var map = new MapAcoustics(TestBsp.Map(
            new TestBsp.Box(new(-4000, 100, -4000), new(4000, 116, 4000)),
            new TestBsp.Box(new(-4000, -316, -4000), new(4000, -300, 4000))), "corridor");
        var bus = new DspBus(Rate);
        // Preset ids are checked against the number of presets in the file, as in the engine: fill 0–39.
        string filler = string.Concat(Enumerable.Range(0, 40).Select(i => $"{{ {i} LINEAR 0.2 0.7 0.0 0.0 80 0.5 {{ 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 }} }} "));
        bus.SetLibrary(DspPresetFile.Parse(filler + "{ 40 LINEAR 0.2 0.7 0.0 0.0 80 0.5 { MDY LINEAR 100.0 0.0 1.0 0 0 0 0 0 0.0 50 1.0 } }"));
        var mixer = new Mixer(Rate) { Dsp = bus };
        mixer.Read(new float[Mixer.BlockFrames * 2], 0, Mixer.BlockFrames * 2); // the spatial preset is set at the first block

        var listener = ListenerSetup.ConsoleCommand();
        for (int frame = 0; frame < 6; frame++)
        {
            map.BeginFrame(frame * 0.01, listener, bus);
        }

        // Each ear averages a sideways trace and two at ±forward/2 (√1.25 times longer), each truncated to whole units and
        // stopped 1/32 unit short of the wall: left (99 + 111 + 111) / 3, right (299 + 335 + 335) / 3.
        Assert.Equal(107, map.SpatialDistances.Left);
        Assert.Equal(323, map.SpatialDistances.Right);
        int left = ((ModulatedDelay)bus.Spatial.CurrentProcessor(0, 0)!).Tap;
        int right = ((ModulatedDelay)bus.Spatial.CurrentProcessor(1, 0)!).Tap;
        Assert.True(left < right, $"left tap {left} should be shorter than right tap {right}");
    }

    [Fact]
    public void Dsp_1_measures_a_closed_room_and_builds_a_room_preset_for_it()
    {
        // 20 × 15 ft room, 10 ft high, listener at eye height.
        var map = new MapAcoustics(TestBsp.Map(TestBsp.Room(new(-120, -90, 0), new(120, 90, 120))), "room");
        var templates = """
            { 102 LINEAR 0.3 0.8 0.0 0.0 80 0.5 { RVA 80.0 30.0 2 0.78 1.1 6000 1 0 0 0 0 0 0 0 0 0 } }
            { 103 LINEAR 0.32 0.8 0.0 0.0 80 0.5 { RVA 300.0 120.0 4 0.9 1.2 2000 1 0 0 0 0 0 0 0 0 0 } }
            """;
        var bus = new DspBus(Rate);
        bus.SetLibrary(DspPresetFile.Parse(templates));
        bus.SetCvars(DspBus.AutomaticRoom, 0);
        string? room = null;
        map.RoomChanged += (_, r) => room = r;

        var listener = ListenerSetup.ConsoleCommand().At(new Vector3(0, 0, 64), 0);
        for (int frame = 0; frame < 40 && bus.AutomaticPreset == 0; frame++)
        {
            map.BeginFrame(frame * 0.05, listener, bus);
        }

        Assert.Equal(60, bus.AutomaticPreset);
        Assert.NotNull(room);
        // The diagonal spans (2 × 132.7) enclose a 38 % larger area than the axis spans (240 × 180), so DAS_CalcRoomProps takes them.
        Assert.True(room!.StartsWith("room 22×22 ft, 10 ft high", StringComparison.Ordinal), room);
        Assert.NotNull(bus.Library!.Find(60));
    }

    [Fact]
    public void A_positioned_loop_behind_walls_is_heard_obscured_in_the_preview()
    {
        double Rms(bool withMap)
        {
            var mixer = new Mixer(Rate);
            var clip = TestWaves.Pcm16(Rate * 4);
            var engine = new PreviewEngine(mixer, new ClipCache(_ => clip), seed: 1);
            if (withMap)
            {
                // The listener is shut in a small box; position 0 lies 128 units away, outside it.
                engine.SetMap(new MapAcoustics(TestBsp.Map(TestBsp.Room(new(-48, -48, -48), new(48, 48, 48))), "box"));
            }

            var parsed = SoundscapeScript.Parse("""
                "s" { "playlooping" { "volume" "1" "wave" "a.wav" "position" "0" } }
                """);
            engine.Restart(PreviewProgram.Build(parsed.Find("s")!, new SoundscapeLibrary(new[] { parsed })), ListenerSetup.OnlyPosition(0));
            var buffer = new float[Mixer.BlockFrames * 2];
            for (int frames = Rate; frames > 0; frames -= Mixer.BlockFrames)
            {
                mixer.Read(buffer, 0, buffer.Length);
            }

            return Math.Sqrt(buffer.Average(x => (double)x * x));
        }

        double open = Rms(false);
        Assert.True(open > 0.01);
        Assert.Equal(ThreePointsHidden, Rms(true) / open, 2);
    }
}

public sealed class DspBusMapFeatureTests
{
    private const int Rate = 44100;

    [Fact]
    public void Dsp_facingaway_splits_a_directional_sound_by_how_much_its_source_faces_the_listener()
    {
        var bus = new DspBus(Rate);
        bus.SetLibrary(DspPresetFile.Parse("{ 4 LINEAR 0.2 0.7 0.0 0.0 80 0.5 { DLY PLAIN 100 0.5 1.0 0 0 0 0 0 0 0 } }"));
        Assert.Equal(new DspSplit(1f, 0f, 0f), bus.Split(0, dspFace: -1)); // dsp_facingaway 0 (the default): no effect

        bus.FacingAwayPreset = 4;
        Assert.Equal(new DspSplit(1f, 0f, 0f), bus.Split(0, dspFace: 1));
        Assert.Equal(new DspSplit(1f, 0f, 0f), bus.Split(0, dspFace: 0.2)); // inside the 60 % cone
        Assert.Equal(new DspSplit(0.5f, 0f, 0.5f), bus.Split(0, dspFace: -0.4));
        Assert.Equal(new DspSplit(0f, 0f, 1f), bus.Split(0, dspFace: -1));
    }

    [Fact]
    public void A_timed_preset_reverts_to_the_one_before_it_when_its_duration_ends()
    {
        var bus = new DspBus(Rate);
        bus.SetLibrary(DspPresetFile.Parse("""
            { 0 LINEAR 0.2 0.7 0.0 0.0 80 0.5 { 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 } }
            { 1 LINEAR 0.2 0.7 0.0 0.0 80 0.5 { 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 } }
            { 2 LINEAR 0.3 0.9 0.0 0.0 70 0.25 { RVA 80.0 30.0 4 0.85 1.1 4000 1 0 0 0 0 0 0 0 0 0 } }
            { 3 LINEAR 0.3 0.9 0.1 0.0 70 0.25 { DLY PLAIN 100 0.5 1.0 0 0 0 0 0 0 0 } }
            """));
        var mixer = new Mixer(Rate) { Dsp = bus };
        var buffer = new float[Mixer.BlockFrames * 2];
        bus.SetCvars(2, 0);
        mixer.Read(buffer, 0, buffer.Length);
        bus.SetCvars(3, 0); // 0.1 s
        for (int frames = 0; frames < Rate / 2; frames += Mixer.BlockFrames)
        {
            mixer.Read(buffer, 0, buffer.Length);
        }

        Assert.Equal((2, 0), bus.Cvars);
    }
}

/// <summary>Smoke check on a real map; does nothing on machines without Garry's Mod (it is not a CI dependency).</summary>
public sealed class RealMapSmokeTests
{
    private const string GmConstruct = @"C:\Program Files (x86)\Steam\steamapps\common\GarrysMod\garrysmod\maps\gm_construct.bsp";

    [Fact]
    public void Gm_construct_loads_and_the_spawn_point_stands_on_a_floor_under_a_measurable_room()
    {
        if (!File.Exists(GmConstruct))
        {
            return;
        }

        var map = BspMap.Load(GmConstruct);
        Assert.True(map.BrushCount > 100);
        var spawn = System.Text.RegularExpressions.Regex.Match(map.Entities, "\"classname\" \"info_player_start\"[^}]*?\"origin\" \"([-0-9.]+) ([-0-9.]+) ([-0-9.]+)\"|\"origin\" \"([-0-9.]+) ([-0-9.]+) ([-0-9.]+)\"[^}]*?\"classname\" \"info_player_start\"");
        Assert.True(spawn.Success);
        float F(int a, int b) => float.Parse(spawn.Groups[spawn.Groups[a].Success ? a : b].Value, System.Globalization.CultureInfo.InvariantCulture);
        var eye = new Vector3(F(1, 4), F(2, 5), F(3, 6) + 64);
        var floor = map.Trace(eye, eye - new Vector3(0, 0, 4800));
        Assert.True(floor.DidHit && eye.Z - floor.EndPos.Z <= 72, $"floor {eye.Z - floor.EndPos.Z:0} units below the eye");

        var acoustics = new MapAcoustics(map, "gm_construct");
        var bus = new DspBus(44100);
        bus.SetLibrary(DspPresetFile.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(GmConstruct)!, @"..\..\sourceengine\scripts\dsp_presets.txt"))));
        bus.SetCvars(DspBus.AutomaticRoom, 0);
        string? room = null;
        acoustics.RoomChanged += (_, r) => room = r;
        var listener = ListenerSetup.ConsoleCommand().At(eye, 0);
        for (int frame = 0; frame < 200 && room is null; frame++)
        {
            acoustics.BeginFrame(frame * 0.05, listener, bus);
        }

        Assert.NotNull(room);
        Assert.InRange(bus.AutomaticPreset, 60, 99);
        Console.WriteLine($"gm_construct spawn {eye}: {room} → preset {bus.AutomaticPreset}");
    }
}
