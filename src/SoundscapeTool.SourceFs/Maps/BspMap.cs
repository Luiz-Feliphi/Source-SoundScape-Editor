using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;

namespace SoundscapeTool.SourceFs.Maps;

/// <summary>Result of a line trace through the map's brushes (the engine's <c>trace_t</c>, for a ray).</summary>
/// <param name="Fraction">0..1 of the way from start to end where the first blocking brush was entered (1 = nothing hit).</param>
/// <param name="StartSolid">The start point is inside a blocking brush.</param>
/// <param name="SurfaceFlags">Flags of the brush side hit (<c>SURF_SKY</c> = 4, <c>SURF_SKY2D</c> = 2).</param>
/// <param name="Material">Material of the brush side hit, or null.</param>
public readonly record struct BspTrace(Vector3 Start, Vector3 End, float Fraction, bool StartSolid, bool AllSolid, Vector3 Normal, int SurfaceFlags, string? Material)
{
    /// <summary><c>trace_t::DidHit</c>.</summary>
    public bool DidHit => Fraction < 1 || AllSolid || StartSolid;

    public Vector3 EndPos => Start + ((End - Start) * Fraction);
}

/// <summary>A solid upright box around the line <paramref name="From"/>–<paramref name="To"/>, for <see cref="BspMap.FromBoxes"/>.</summary>
public sealed record BoxBrush(Vector2 From, Vector2 To, float Thickness, float Bottom, float Top, string Material);

/// <summary>
/// The world brushes of a Source <c>.bsp</c> (VBSP versions 19–21, uncompressed lumps) with a ray tracer over them, standing in
/// for the engine's <c>TraceRay</c> with a world-only filter. Brush entities (doors, func_brush), static props and displacement
/// surfaces are not part of the world brushes and are not traced.
/// </summary>
public sealed class BspMap
{
    public const int ContentsSolid = 0x1;
    public const int ContentsWindow = 0x2;
    public const int ContentsMoveable = 0x4000;
    public const int ContentsSlime = 0x10;
    public const int ContentsWater = 0x20;

    /// <summary><c>MASK_WATER</c>: what <c>AudioStateIsUnderwater</c> tests the view point against.</summary>
    public const int MaskWater = ContentsWater | ContentsMoveable | ContentsSlime;

    /// <summary><c>MASK_BLOCK_AUDIO</c> (snd_dma.cpp): solid, moveable and window contents.</summary>
    public const int MaskBlockAudio = ContentsSolid | ContentsMoveable | ContentsWindow;

    public const int SurfSky2D = 0x2;
    public const int SurfSky = 0x4;

    private const float DistEpsilon = 0.03125f;

    private readonly Plane[] _planes;
    private readonly Node[] _nodes;
    private readonly Leaf[] _leafs;
    private readonly ushort[] _leafBrushes;
    private readonly Brush[] _brushes;
    private readonly Side[] _sides;
    private readonly int[] _texinfoFlags;
    private readonly int[] _texinfoData;
    private readonly string[] _texdataNames;
    private readonly byte[] _pakfile;
    private readonly int[] _brushChecked;
    private int _checkCount;

    private BspMap(int version, Plane[] planes, Node[] nodes, Leaf[] leafs, ushort[] leafBrushes, Brush[] brushes, Side[] sides,
        int[] texinfoFlags, int[] texinfoData, string[] texdataNames, string entities, byte[] pakfile)
    {
        Version = version;
        _planes = planes;
        _nodes = nodes;
        _leafs = leafs;
        _leafBrushes = leafBrushes;
        _brushes = brushes;
        _sides = sides;
        _texinfoFlags = texinfoFlags;
        _texinfoData = texinfoData;
        _texdataNames = texdataNames;
        Entities = entities;
        _pakfile = pakfile;
        _brushChecked = new int[brushes.Length];
    }

    public int Version { get; }

    /// <summary>The entity lump text (KeyValues-like blocks).</summary>
    public string Entities { get; }

    public int BrushCount => _brushes.Length;

    /// <summary>Material names used by the map's brush sides (texdata), as written in the BSP.</summary>
    public IReadOnlyList<string> Materials => _texdataNames;

    /// <summary>A map made of solid boxes (the walls drawn in the Spatial Preview), traced like the brushes of a loaded one.</summary>
    public static BspMap FromBoxes(IReadOnlyList<BoxBrush> boxes)
    {
        // shortcut: one leaf holds every brush, so a trace tests them all; build a real tree if maps ever reach thousands of boxes.
        var planes = new List<Plane> { new(Vector3.UnitX, 1e6f) };
        var sides = new List<Side>();
        var brushes = new List<Brush>();
        foreach (var box in boxes)
        {
            var from = new Vector3(box.From, 0);
            var to = new Vector3(box.To, 0);
            var along = from == to ? Vector3.UnitX : Vector3.Normalize(to - from);
            var across = new Vector3(-along.Y, along.X, 0);
            float middle = Vector3.Dot(across, from);
            float half = box.Thickness / 2;
            short texinfo = checked((short)brushes.Count);
            brushes.Add(new Brush(sides.Count, 6, ContentsSolid));
            foreach (var plane in new Plane[]
            {
                new(along, Vector3.Dot(along, to)), new(-along, -Vector3.Dot(along, from)),
                new(across, middle + half), new(-across, half - middle),
                new(Vector3.UnitZ, box.Top), new(-Vector3.UnitZ, -box.Bottom),
            })
            {
                sides.Add(new Side(checked((ushort)planes.Count), texinfo));
                planes.Add(plane);
            }
        }

        var indices = Enumerable.Range(0, brushes.Count).ToArray();
        return new BspMap(20, planes.ToArray(), new[] { new Node(0, -1, -1) }, new[] { new Leaf(ContentsSolid, 0, (ushort)brushes.Count) },
            indices.Select(i => (ushort)i).ToArray(), brushes.ToArray(), sides.ToArray(), new int[brushes.Count], indices,
            boxes.Select(b => b.Material).ToArray(), string.Empty, Array.Empty<byte>());
    }

    public static BspMap Load(string path) => Load(File.ReadAllBytes(path));

    public static BspMap Load(byte[] data)
    {
        if (data.Length < 1036 || Encoding.ASCII.GetString(data, 0, 4) != "VBSP")
        {
            throw new InvalidDataException("Not a Source BSP file (no VBSP header).");
        }

        int version = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        if (version < 19 || version > 21)
        {
            throw new InvalidDataException($"BSP version {version} is not supported (19–21).");
        }

        // lump_t is { fileofs, filelen, version, fourCC }; Left 4 Dead 2's v21 puts version first. Detect it by lump 1 (planes),
        // whose offset in the standard layout is right after the 1036-byte header or later.
        bool versionFirst = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8 + 16)) < 1036;

        (int Offset, int Length, int Version) Lump(int index)
        {
            var s = data.AsSpan(8 + (index * 16));
            int a = BinaryPrimitives.ReadInt32LittleEndian(s);
            int b = BinaryPrimitives.ReadInt32LittleEndian(s[4..]);
            int c = BinaryPrimitives.ReadInt32LittleEndian(s[8..]);
            var lump = versionFirst ? (b, c, a) : (a, b, c);
            if (lump.Item2 < 0 || lump.Item1 < 0 || (long)lump.Item1 + lump.Item2 > data.Length)
            {
                throw new InvalidDataException($"BSP lump {index} lies outside the file.");
            }

            int fourCC = BinaryPrimitives.ReadInt32LittleEndian(s[12..]);
            if (fourCC != 0 && index != 40)
            {
                throw new InvalidDataException($"BSP lump {index} is LZMA-compressed; compressed maps are not supported.");
            }

            return lump;
        }

        ReadOnlySpan<byte> Bytes((int Offset, int Length, int Version) l) => data.AsSpan(l.Offset, l.Length);

        var planesB = Bytes(Lump(1));
        var planes = new Plane[planesB.Length / 20];
        for (int i = 0; i < planes.Length; i++)
        {
            var p = planesB.Slice(i * 20);
            planes[i] = new Plane(new Vector3(F(p), F(p[4..]), F(p[8..])), F(p[12..]));
        }

        var nodesB = Bytes(Lump(5));
        var nodes = new Node[nodesB.Length / 32];
        for (int i = 0; i < nodes.Length; i++)
        {
            var p = nodesB.Slice(i * 32);
            nodes[i] = new Node(I(p), I(p[4..]), I(p[8..]));
        }

        var leafLump = Lump(10);
        int leafSize = leafLump.Version == 0 ? 56 : 32; // version 0 carries a 24-byte ambient light cube
        var leafsB = Bytes(leafLump);
        var leafs = new Leaf[leafsB.Length / leafSize];
        for (int i = 0; i < leafs.Length; i++)
        {
            var p = leafsB.Slice(i * leafSize);
            leafs[i] = new Leaf(I(p), BinaryPrimitives.ReadUInt16LittleEndian(p[24..]), BinaryPrimitives.ReadUInt16LittleEndian(p[26..]));
        }

        var lbB = Bytes(Lump(17));
        var leafBrushes = new ushort[lbB.Length / 2];
        for (int i = 0; i < leafBrushes.Length; i++)
        {
            leafBrushes[i] = BinaryPrimitives.ReadUInt16LittleEndian(lbB[(i * 2)..]);
        }

        var brushesB = Bytes(Lump(18));
        var brushes = new Brush[brushesB.Length / 12];
        for (int i = 0; i < brushes.Length; i++)
        {
            var p = brushesB.Slice(i * 12);
            brushes[i] = new Brush(I(p), I(p[4..]), I(p[8..]));
        }

        var sidesB = Bytes(Lump(19));
        var sides = new Side[sidesB.Length / 8];
        for (int i = 0; i < sides.Length; i++)
        {
            var p = sidesB.Slice(i * 8);
            sides[i] = new Side(BinaryPrimitives.ReadUInt16LittleEndian(p), BinaryPrimitives.ReadInt16LittleEndian(p[2..]));
        }

        var texinfoB = Bytes(Lump(6));
        var texinfoFlags = new int[texinfoB.Length / 72];
        var texinfoData = new int[texinfoFlags.Length];
        for (int i = 0; i < texinfoFlags.Length; i++)
        {
            texinfoFlags[i] = I(texinfoB[((i * 72) + 64)..]);
            texinfoData[i] = I(texinfoB[((i * 72) + 68)..]);
        }

        var texdataB = Bytes(Lump(2));
        var stringData = Bytes(Lump(43));
        var stringTable = Bytes(Lump(44));
        var names = new string[texdataB.Length / 32];
        for (int i = 0; i < names.Length; i++)
        {
            int id = I(texdataB[((i * 32) + 12)..]);
            names[i] = string.Empty;
            if (id >= 0 && ((long)id * 4) + 4 <= stringTable.Length)
            {
                int offset = I(stringTable[(id * 4)..]);
                if (offset >= 0 && offset < stringData.Length)
                {
                    int end = stringData[offset..].IndexOf((byte)0);
                    names[i] = Encoding.ASCII.GetString(stringData.Slice(offset, end < 0 ? stringData.Length - offset : end));
                }
            }
        }

        string entities = Encoding.ASCII.GetString(Bytes(Lump(0))).TrimEnd('\0');
        byte[] pakfile = Bytes(Lump(40)).ToArray();
        Validate(planes, nodes, leafs, leafBrushes, brushes, sides);
        return new BspMap(version, planes, nodes, leafs, leafBrushes, brushes, sides, texinfoFlags, texinfoData, names, entities, pakfile);
    }

    /// <summary>
    /// Checks every index the trace follows, so a damaged map fails here with <see cref="InvalidDataException"/> instead of on the
    /// audio thread. Children must come after their node (vbsp writes the tree in pre-order), which also rules out cycles.
    /// </summary>
    private static void Validate(Plane[] planes, Node[] nodes, Leaf[] leafs, ushort[] leafBrushes, Brush[] brushes, Side[] sides)
    {
        for (int i = 0; i < nodes.Length; i++)
        {
            var n = nodes[i];
            if ((uint)n.Plane >= (uint)planes.Length || !ChildOk(i, n.Front) || !ChildOk(i, n.Back))
            {
                throw new InvalidDataException($"BSP node {i} points outside the map.");
            }
        }

        bool ChildOk(int parent, int child) => child < 0 ? -1 - child < leafs.Length : child > parent && child < nodes.Length;

        foreach (var leaf in leafs)
        {
            if (leaf.FirstLeafBrush + leaf.NumLeafBrushes > leafBrushes.Length)
            {
                throw new InvalidDataException("BSP leaf brush list lies outside the map.");
            }
        }

        if (leafBrushes.Any(b => b >= brushes.Length))
        {
            throw new InvalidDataException("BSP leaf points to a missing brush.");
        }

        foreach (var brush in brushes)
        {
            if (brush.FirstSide < 0 || brush.NumSides < 0 || (long)brush.FirstSide + brush.NumSides > sides.Length)
            {
                throw new InvalidDataException("BSP brush sides lie outside the map.");
            }
        }

        if (sides.Any(side => side.Plane >= planes.Length))
        {
            throw new InvalidDataException("BSP brush side points to a missing plane.");
        }
    }

    /// <summary>Reads a file packed into the map (the pakfile lump, a zip), or null when it is not there.</summary>
    public byte[]? ReadPacked(string path)
    {
        if (_pakfile.Length == 0)
        {
            return null;
        }

        try
        {
            using var zip = new ZipArchive(new MemoryStream(_pakfile), ZipArchiveMode.Read);
            string wanted = path.Replace('\\', '/');
            var entry = zip.Entries.FirstOrDefault(e => string.Equals(e.FullName.Replace('\\', '/'), wanted, StringComparison.OrdinalIgnoreCase));
            if (entry is null)
            {
                return null;
            }

            using var s = entry.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException)
        {
            return null; // LZMA-packed entries
        }
    }

    /// <summary>Traces a ray from <paramref name="start"/> to <paramref name="end"/> against world brushes whose contents match <paramref name="mask"/>.</summary>
    /// <summary>
    /// <c>CM_PointContents</c>: the contents of the leaf holding the point (world brushes only, no entities).
    /// The point goes to the back child when it is behind a node's plane, to the front child otherwise.
    /// </summary>
    public int PointContents(Vector3 point)
    {
        if (_nodes.Length == 0)
        {
            return 0;
        }

        int num = 0;
        for (int guard = 0; num >= 0 && guard <= _nodes.Length; guard++)
        {
            var node = _nodes[num];
            var plane = _planes[node.Plane];
            num = Vector3.Dot(plane.Normal, point) - plane.Dist < 0 ? node.Back : node.Front;
        }

        int leaf = -1 - num;
        return num < 0 && leaf < _leafs.Length ? _leafs[leaf].Contents : 0;
    }

    public BspTrace Trace(Vector3 start, Vector3 end, int mask = MaskBlockAudio)
    {
        lock (_brushChecked)
        {
            var state = new TraceState { Start = start, End = end, Mask = mask, Fraction = 1, Side = -1 };
            if (++_checkCount == int.MaxValue)
            {
                _checkCount = 1;
                Array.Clear(_brushChecked);
            }

            if (_nodes.Length > 0)
            {
                RecursiveTrace(ref state, 0, 0, 1, start, end);
            }

            Vector3 normal = default;
            int flags = 0;
            string? material = null;
            if (state.Side >= 0)
            {
                var side = _sides[state.Side];
                normal = _planes[side.Plane].Normal;
                if (side.Texinfo >= 0 && side.Texinfo < _texinfoFlags.Length)
                {
                    flags = _texinfoFlags[side.Texinfo];
                    int td = _texinfoData[side.Texinfo];
                    material = td >= 0 && td < _texdataNames.Length ? _texdataNames[td] : null;
                }
            }

            return new BspTrace(start, end, state.AllSolid ? 0 : state.Fraction, state.StartSolid, state.AllSolid, normal, flags, material);
        }
    }

    // Walks the BSP tree along the ray, splitting it at each node plane, and clips against the brushes of every leaf reached.
    private void RecursiveTrace(ref TraceState t, int num, float p1f, float p2f, Vector3 p1, Vector3 p2)
    {
        while (true)
        {
            if (t.Fraction <= p1f)
            {
                return;
            }

            if (num < 0)
            {
                TraceLeaf(ref t, -1 - num);
                return;
            }

            var node = _nodes[num];
            var plane = _planes[node.Plane];
            float d1 = Vector3.Dot(plane.Normal, p1) - plane.Dist;
            float d2 = Vector3.Dot(plane.Normal, p2) - plane.Dist;
            if (d1 >= 0 && d2 >= 0)
            {
                num = node.Front;
                continue;
            }

            if (d1 < 0 && d2 < 0)
            {
                num = node.Back;
                continue;
            }

            int side;
            float frac;
            float frac2;
            if (d1 < d2)
            {
                float inv = 1f / (d1 - d2);
                side = 1;
                frac2 = (d1 + DistEpsilon) * inv;
                frac = (d1 - DistEpsilon) * inv;
            }
            else if (d1 > d2)
            {
                float inv = 1f / (d1 - d2);
                side = 0;
                frac2 = (d1 - DistEpsilon) * inv;
                frac = (d1 + DistEpsilon) * inv;
            }
            else
            {
                side = 0;
                frac = 1;
                frac2 = 0;
            }

            frac = Math.Clamp(frac, 0, 1);
            frac2 = Math.Clamp(frac2, 0, 1);
            float midf = p1f + ((p2f - p1f) * frac);
            var mid = p1 + ((p2 - p1) * frac);
            RecursiveTrace(ref t, side == 0 ? node.Front : node.Back, p1f, midf, p1, mid);

            p1f += (p2f - p1f) * frac2;
            p1 += (p2 - p1) * frac2;
            num = side == 0 ? node.Back : node.Front;
        }
    }

    private void TraceLeaf(ref TraceState t, int leafIndex)
    {
        if (leafIndex >= _leafs.Length)
        {
            return;
        }

        var leaf = _leafs[leafIndex];
        if ((leaf.Contents & t.Mask) == 0)
        {
            return;
        }

        for (int k = 0; k < leaf.NumLeafBrushes; k++)
        {
            int bi = leaf.FirstLeafBrush + k;
            if (bi >= _leafBrushes.Length)
            {
                break;
            }

            int b = _leafBrushes[bi];
            if (b >= _brushes.Length || _brushChecked[b] == _checkCount)
            {
                continue;
            }

            _brushChecked[b] = _checkCount;
            var brush = _brushes[b];
            if ((brush.Contents & t.Mask) != 0)
            {
                ClipToBrush(ref t, brush);
                if (t.Fraction == 0)
                {
                    return;
                }
            }
        }
    }

    // Intersects the ray with one convex brush: the latest plane it enters through, if before it leaves any plane, is the hit.
    private void ClipToBrush(ref TraceState t, Brush brush)
    {
        float enter = -1;
        float leave = 1;
        int clipSide = -1;
        bool startOut = false;
        bool getOut = false;
        for (int i = 0; i < brush.NumSides; i++)
        {
            int si = brush.FirstSide + i;
            if (si >= _sides.Length)
            {
                return;
            }

            var plane = _planes[_sides[si].Plane];
            float d1 = Vector3.Dot(plane.Normal, t.Start) - plane.Dist;
            float d2 = Vector3.Dot(plane.Normal, t.End) - plane.Dist;
            if (d2 > 0)
            {
                getOut = true;
            }

            if (d1 > 0)
            {
                startOut = true;
            }

            if (d1 > 0 && d2 >= d1)
            {
                return;
            }

            if (d1 <= 0 && d2 <= 0)
            {
                continue;
            }

            if (d1 > d2)
            {
                float f = (d1 - DistEpsilon) / (d1 - d2);
                if (f > enter)
                {
                    enter = f;
                    clipSide = si;
                }
            }
            else
            {
                float f = (d1 + DistEpsilon) / (d1 - d2);
                if (f < leave)
                {
                    leave = f;
                }
            }
        }

        if (!startOut)
        {
            t.StartSolid = true;
            if (!getOut)
            {
                t.AllSolid = true;
                t.Fraction = 0;
            }

            return;
        }

        if (enter < leave && enter > -1 && enter < t.Fraction)
        {
            t.Fraction = Math.Max(0, enter);
            t.Side = clipSide;
        }
    }

    private static float F(ReadOnlySpan<byte> s) => BinaryPrimitives.ReadSingleLittleEndian(s);

    private static int I(ReadOnlySpan<byte> s) => BinaryPrimitives.ReadInt32LittleEndian(s);

    private struct TraceState
    {
        public Vector3 Start;
        public Vector3 End;
        public int Mask;
        public float Fraction;
        public bool StartSolid;
        public bool AllSolid;
        public int Side;
    }

    private readonly record struct Plane(Vector3 Normal, float Dist);

    private readonly record struct Node(int Plane, int Front, int Back);

    private readonly record struct Leaf(int Contents, ushort FirstLeafBrush, ushort NumLeafBrushes);

    private readonly record struct Brush(int FirstSide, int NumSides, int Contents);

    private readonly record struct Side(ushort Plane, short Texinfo);
}
