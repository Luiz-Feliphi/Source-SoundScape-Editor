namespace SoundscapeTool.Audio.Dsp;

/// <summary>What the automatic room detector measured around the listener (<c>das_room_t</c>, sizes in game units).</summary>
/// <param name="SurfaceReflectivity">Left, right, front, back, ceiling, floor; 0 for an open side (sky or no hit).</param>
public sealed record RoomShape(bool SkyAbove, int Width, int Length, int Height, double Diffusion, double Reflectivity, IReadOnlyList<double> SurfaceReflectivity);

/// <summary>
/// <c>DSP_ConstructPreset</c> (snd_dsp.cpp): classifies a measured room (room, duct, hall, tunnel, street, alley, courtyard, open
/// space…) and builds a preset by interpolating, parameter by parameter, between the shape's min and max templates of
/// <c>dsp_presets.txt</c> (ids from the <c>adsp_*_min</c> console variables, 102–133). The result replaces template
/// 60 + <c>node</c>, as in the engine.
/// </summary>
public static class DspAutoPreset
{
    public const int AutoBase = 60;
    public const int AutoCount = 40;

    // Shapes.
    private const int Room = 0, Duct = 1, Hall = 2, Tunnel = 3, Street = 4, Alley = 5, Courtyard = 6, OpenSpace = 7, OpenWall = 8, OpenStreet = 9, OpenCourtyard = 10;

    private const int SizeMax = 5, LengthMax = 5, WidthMax = 5, HeightMax = 5, ReflectivityMax = 4;
    private const int SizeMedium = 1, Sparse = 1;

    public static string ShapeName(int shape) => shape switch
    {
        Room => "room", Duct => "duct", Hall => "hall", Tunnel => "tunnel", Street => "street", Alley => "alley", Courtyard => "courtyard",
        OpenSpace => "open space", OpenWall => "open wall", OpenStreet => "open street", OpenCourtyard => "open courtyard", _ => "?",
    };

    /// <summary>The first template of each shape (<c>adsp_room_min</c> … <c>adsp_opencourtyard_min</c>).</summary>
    public static int MinTemplate(int shape) => shape switch
    {
        Duct => 106, Hall => 110, Tunnel => 114, Street => 118, Alley => 122, Courtyard => 126,
        OpenSpace => 130, OpenWall => 130, OpenStreet => 118, OpenCourtyard => 126, _ => 102,
    };

    /// <summary>
    /// Builds the preset for <paramref name="room"/> into slot 60 + <paramref name="node"/> of <paramref name="library"/> and
    /// returns its id (0 when the node is out of range or the shape's templates are missing).
    /// </summary>
    /// <param name="detailed">
    /// Beyond the engine: sizes are interpolated without the engine's five steps, and the surfaces' reflectivity also sets how long
    /// and how loud the reverb is (the engine only moves its cutoff).
    /// </param>
    public static int Construct(DspPresetFile library, RoomShape room, int node, out int shape, bool detailed = false)
    {
        shape = Room;
        if (node < 0 || node >= AutoCount)
        {
            return 0;
        }

        var p = new Params
        {
            Detailed = detailed,
            SkyAbove = room.SkyAbove,
            Width = room.Width,
            Length = room.Length,
            Height = room.Height,
            FDiffusion = room.Diffusion,
            FReflectivity = room.Reflectivity,
            Surface = Enumerable.Range(0, 6).Select(i => i < room.SurfaceReflectivity.Count ? room.SurfaceReflectivity[i] : 0).ToArray(),
        };

        if (p.SkyAbove)
        {
            p.Surface[4] = 0;
        }

        GetAutoShape(p);
        shape = p.Shape;
        int min = MinTemplate(p.Shape);
        if (p.Diffusion > Sparse)
        {
            min += 2;
        }

        var pmin = library.Find(min);
        var pmax = library.Find(min + 1);
        if (pmin is null || pmax is null)
        {
            return 0;
        }

        var built = Interpolate(pmin, pmax, p);
        if (detailed)
        {
            built = built with { Processors = built.Processors.Select(x => Absorb(x, room.SurfaceReflectivity)).ToArray() };
        }

        int id = AutoBase + node;
        library.Set(built with { Id = id });
        return id;
    }

    /// <summary>
    /// Scales a reverb's feedback and gain by how much the solid surfaces reflect, relative to <c>surfaceproperties.txt</c>'s default
    /// (0.66, which leaves the template as it is). An approximation, not engine behaviour.
    /// </summary>
    private static DspProcessorSpec Absorb(DspProcessorSpec spec, IReadOnlyList<double> surfaces)
    {
        var solid = surfaces.Where(r => r > 0).ToArray(); // 0 is an open side
        if (solid.Length == 0 || spec.Type is not ("RVA" or "DLY"))
        {
            return spec;
        }

        double factor = Math.Pow(Math.Clamp(solid.Average(), 0.03, 1) / 0.66, 0.13); // 0.67 for carpet, 1.05 for tile
        var values = spec.Params.ToArray();

        // Never above the limit, unless the template already is: feedback near 1 would not die away.
        void Scale(int index, double limit)
        {
            double max = Math.Max(Math.Abs(values[index]), limit);
            values[index] = Math.Clamp(values[index] * factor, -max, max);
        }

        bool rva = spec.Type == "RVA";
        Scale(rva ? 3 : 2, 0.96); // feedback
        Scale(rva ? 4 : 3, 10); // gain
        for (int i = 12; rva && i <= 14; i++)
        {
            Scale(i, 0.96); // feedback by width, depth and height
        }

        return spec with { Params = values };
    }

    private sealed class Params
    {
        public bool Detailed;
        public bool SkyAbove;
        public int Width;
        public int Length;
        public int Height;
        public double FDiffusion;
        public double FReflectivity;
        public double[] Surface = new double[6];
        public int Shape;
        public double Size;
        public double Len;
        public double Wid;
        public double Ht;
        public double Reflectivity;
        public int Diffusion;
    }

    private static bool Between(double a, double b, double c) => a > b && a <= c;

    private static void GetSize(Params p)
    {
        double l = p.Length;
        double w = p.Width;
        double h = p.Height;
        p.Size = l <= 120 ? 0 : Between(l, 120, 240) ? 1 : Between(l, 240, 480) ? 2 : Between(l, 480, 1200) ? 3 : 4;
        p.Len = l <= 144 ? 0 : Between(l, 144, 288) ? 1 : Between(l, 288, 576) ? 2 : Between(l, 576, 1152) ? 3 : 4;
        p.Wid = w <= 72 ? 0 : Between(w, 72, 144) ? 1 : Between(w, 144, 288) ? 2 : Between(w, 288, 576) ? 3 : 4;
        p.Ht = h <= 48 ? 0 : Between(h, 48, 128) ? 1 : Between(h, 128, 216) ? 2 : Between(h, 216, 384) ? 3 : 4;
        double r = p.FReflectivity;
        p.Reflectivity = r <= 0.04 ? 0 : Between(r, 0.04, 0.5) ? 1 : Between(r, 0.5, 0.8) ? 2 : 3;
        double d = p.FDiffusion;
        p.Diffusion = d <= 0.01 ? 0 : Between(d, 0.01, 0.1) ? 1 : Between(d, 0.1, 0.3) ? 2 : 3;

        if (p.Detailed)
        {
            p.Size = Glide(l, 120, 240, 480, 1200);
            p.Len = Glide(l, 144, 288, 576, 1152);
            p.Wid = Glide(w, 72, 144, 288, 576);
            p.Ht = Glide(h, 48, 128, 216, 384);
            p.Reflectivity = Glide(r, 0.04, 0.5, 0.8);
        }

        if (p.Shape != Courtyard && p.Shape != OpenCourtyard)
        {
            double mean = (p.Len + p.Wid) / 2;
            p.Size = p.Shape is Street or Alley ? p.Wid : p.Detailed ? Math.Max(0, mean - 0.25) : Math.Floor(mean); // the engine divides whole numbers, losing 0 or 0.5
        }
    }

    /// <summary>The engine's size class, which it gives in the middle of each class, gliding from one to the next instead of jumping.</summary>
    private static double Glide(double value, params double[] thresholds)
    {
        double Middle(int i) => i == 0 ? thresholds[0] / 2 : i == thresholds.Length ? thresholds[^1] * 1.25 : (thresholds[i - 1] + thresholds[i]) / 2;
        for (int i = 0; i < thresholds.Length; i++)
        {
            if (value < Middle(i + 1))
            {
                return i + Math.Max(0, (value - Middle(i)) / (Middle(i + 1) - Middle(i)));
            }
        }

        return thresholds.Length;
    }

    private static void GetAutoShape(Params p)
    {
        bool shaft = false;
        if (!p.SkyAbove)
        {
            if (p.Height > 3.0 * p.Length)
            {
                shaft = true;
                (p.Height, p.Length) = (p.Length, p.Height);
            }

            if (p.Length > 4.0 * p.Width && p.Width <= 48)
            {
                p.Shape = Duct;
            }
            else if (p.Length > 2.5 * p.Width && Between(p.Width, 48, 96))
            {
                p.Shape = Hall;
            }
            else if (p.Length > 4.0 * p.Width && p.Width > 96)
            {
                p.Shape = Tunnel;
            }
            else
            {
                p.Shape = Room;
            }
        }
        else
        {
            int open = 0;
            for (int i = 0; i < 4; i++)
            {
                if (p.Surface[i] == 0.0)
                {
                    open++;
                }
            }

            if (open > 0)
            {
                p.Shape = OpenCourtyard - (open - 1);
            }
            else if (p.Length <= 2.5 * p.Width)
            {
                p.Shape = Courtyard;
            }
            else if (p.Width <= 144)
            {
                p.Shape = Alley;
            }
            else
            {
                p.Shape = Street;
            }
        }

        GetSize(p);
        if (shaft)
        {
            (p.Height, p.Length) = (p.Length, p.Height);
        }
    }

    // Number of parameters each processor type takes part in during interpolation (xxx_cparam).
    private static readonly (string Type, int Count)[] ParamCount =
    {
        ("MDY", 13), ("AMP", 8), ("FLT", 5), ("PTC", 3), ("CRS", 4), ("ENV", 9), ("EFO", 4), ("LFO", 4),
    };

    private static DspPreset Interpolate(DspPreset pmin, DspPreset pmax, Params p)
    {
        // ADSP_InterpolatePreset, for the first and second instance of each processor type: start from the max template for
        // large spaces, the min one otherwise.
        var baseline = Math.Round(p.Size, MidpointRounding.AwayFromZero) > SizeMedium ? pmax : pmin;
        var procs = baseline.Processors.Select(x => Pad(x.Params)).ToArray();
        var types = baseline.Processors.Select(x => x.Type).ToArray();
        var minTypes = pmin.Processors.Select(x => x.Type).ToArray();
        var maxTypes = pmax.Processors.Select(x => x.Type).ToArray();

        for (int skip = 0; skip < 2; skip++)
        {
            // ADSP_InterpParam: lo + (hi - lo) × (index / indexMax), squared when exp.
            void Interp(bool reversed, string type, int param, double index, int indexMax, bool exp)
            {
                var (lo, loTypes, hi, hiTypes) = reversed ? (pmax, maxTypes, pmin, minTypes) : (pmin, minTypes, pmax, maxTypes);
                int n = Find(types, type, skip);
                int a = Find(loTypes, type, skip);
                int b = Find(hiTypes, type, skip);
                if (n < 0 || a < 0 || b < 0)
                {
                    return;
                }

                float f = (float)index / indexMax;
                float vmin = (float)lo.Processors[a].Get(param);
                float vmax = (float)hi.Processors[b].Get(param);
                procs[n][param] = vmin + ((vmax - vmin) * (exp ? f * f : f));
            }

            // ADSP_SetParamIfNegative: a negative value in either template means "take it from the measured room".
            void SetIfNegative(string type, int param, double index, int indexMax, double value)
            {
                int n = Find(types, type, skip);
                int a = Find(minTypes, type, skip);
                int b = Find(maxTypes, type, skip);
                if (n < 0 || a < 0 || b < 0)
                {
                    return;
                }

                if (pmin.Processors[a].Get(param) < 0 || pmax.Processors[b].Get(param) < 0)
                {
                    procs[n][param] = (float)value;
                }
                else
                {
                    Interp(false, type, param, index, indexMax, true);
                }
            }

            for (int i = 0; i < 4; i++)
            {
                Interp(false, "DFR", i, p.Size, SizeMax, false);
            }

            const int rvaSizeMax = 0, rvaSizeMin = 1, rvaNumDelays = 2, rvaFeedback = 3, rvaGain = 4, rvaCutoff = 5, rvaModDly = 7, rvaModRate = 8;
            const int rvaWidth = 9, rvaDepth = 10, rvaHeight = 11, rvaFbWidth = 12, rvaFbDepth = 13, rvaFbHeight = 14;
            Interp(false, "RVA", rvaFeedback, p.Size, SizeMax, false);
            Interp(false, "RVA", rvaSizeMin, p.Size, SizeMax, true);
            Interp(false, "RVA", rvaSizeMax, p.Size, SizeMax, true);
            Interp(false, "RVA", rvaGain, p.Size, SizeMax, false);
            Interp(false, "RVA", rvaNumDelays, p.Size, SizeMax, false);
            Interp(false, "RVA", rvaModDly, p.Size, SizeMax, false);
            Interp(false, "RVA", rvaModRate, p.Size, SizeMax, false);

            double w = Math.Clamp(p.Width / 12.0, 6.0, 500.0);
            double l = Math.Clamp(p.Length / 12.0, 6.0, 500.0);
            double h = Math.Clamp(p.Height / 12.0, 6.0, 500.0);
            SetIfNegative("RVA", rvaWidth, p.Wid, WidthMax, w);
            SetIfNegative("RVA", rvaDepth, p.Len, LengthMax, l);
            SetIfNegative("RVA", rvaHeight, p.Ht, HeightMax, h);
            Interp(false, "RVA", rvaFbWidth, p.Wid, WidthMax, false);
            Interp(false, "RVA", rvaFbDepth, p.Len, LengthMax, false);
            Interp(false, "RVA", rvaFbHeight, p.Ht, HeightMax, false);

            // Cutoff runs from max to min: small rooms are bright, large ones dull.
            Interp(true, "RVA", rvaCutoff, p.Reflectivity, ReflectivityMax, false);

            const int dlyDelay = 1, dlyFeedback = 2, dlyGain = 3, dlyCutoff = 5, dlyQWidth = 6, dlyTap1 = 8, dlyTap2 = 9, dlyTap3 = 10;
            l = Math.Clamp(p.Length * 2.0 / 12.0, 14.0, 500.0);
            w = Math.Clamp(p.Width * 2.0 / 12.0, 14.0, 500.0);
            SetIfNegative("DLY", dlyDelay, p.Len, LengthMax, l);
            Interp(false, "DLY", dlyFeedback, p.Len, LengthMax, false);
            Interp(false, "DLY", dlyGain, p.Len, LengthMax, false);
            SetIfNegative("DLY", dlyTap1, p.Len, LengthMax, w);
            SetIfNegative("DLY", dlyTap2, p.Len, LengthMax, l);
            SetIfNegative("DLY", dlyTap3, p.Len, LengthMax, l);
            Interp(true, "DLY", dlyCutoff, p.Len, LengthMax, false);
            Interp(true, "DLY", dlyQWidth, p.Len, LengthMax, false);

            foreach (var (type, count) in ParamCount)
            {
                bool byLength = type == "MDY";
                for (int i = 0; i < count; i++)
                {
                    Interp(false, type, i, byLength ? p.Len : p.Size, byLength ? LengthMax : SizeMax, false);
                }
            }
        }

        var processors = types.Select((t, i) => new DspProcessorSpec(t, procs[i].Select(v => (double)v).ToArray())).ToArray();
        return baseline with { Processors = processors };
    }

    private static float[] Pad(IReadOnlyList<double> values)
    {
        var a = new float[16];
        for (int i = 0; i < Math.Min(16, values.Count); i++)
        {
            a[i] = (float)values[i];
        }

        return a;
    }

    /// <summary><c>ADSP_FindProc</c>: index of the (<paramref name="skip"/>+1)-th processor of a type, or -1.</summary>
    private static int Find(string[] types, string type, int skip)
    {
        for (int i = 0; i < types.Length; i++)
        {
            if (types[i] == type)
            {
                if (skip == 0)
                {
                    return i;
                }

                skip--;
            }
        }

        return -1;
    }
}
