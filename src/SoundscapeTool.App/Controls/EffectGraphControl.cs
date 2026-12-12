using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using SoundscapeTool.App.ViewModels;
using SoundscapeTool.Audio.Effects;

namespace SoundscapeTool.App.Controls;

/// <summary>Draws an <see cref="EffectGraph"/>: every curve is data measured from the effect's processing, never a decoration.</summary>
public sealed class EffectGraphControl : Control
{
    public static readonly StyledProperty<EffectGraph?> GraphProperty = AvaloniaProperty.Register<EffectGraphControl, EffectGraph?>(nameof(Graph));

    private static readonly IBrush Back = new SolidColorBrush(Color.Parse("#121417"));
    private static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#E6A23C"));
    private static readonly IBrush AccentFill = new SolidColorBrush(Color.Parse("#33E6A23C"));
    private static readonly IBrush AccentStrong = new SolidColorBrush(Color.Parse("#B0E6A23C"));
    private static readonly IBrush Cool = new SolidColorBrush(Color.Parse("#5FB3C4"));
    private static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#8B939E"));
    private static readonly IBrush Ghost = new SolidColorBrush(Color.Parse("#555B64"));
    private static readonly Pen GridPen = new(new SolidColorBrush(Color.Parse("#262A30")), 1);
    private static readonly Pen AxisPen = new(new SolidColorBrush(Color.Parse("#3A4048")), 1);
    private static readonly Pen RefPen = new(new SolidColorBrush(Color.Parse("#4A5058")), 1, new DashStyle(new[] { 4.0, 3.0 }, 0));
    private static readonly Pen CurvePen = new(Accent, 2);
    private static readonly Pen BeforePen = new(Ghost, 1.5);
    private static readonly Typeface Face = new("Segoe UI");

    static EffectGraphControl() => AffectsRender<EffectGraphControl>(GraphProperty);

    public EffectGraphControl() => ClipToBounds = true;

    public EffectGraph? Graph
    {
        get => GetValue(GraphProperty);
        set => SetValue(GraphProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Back, bounds);
        if (Graph is not { } g)
        {
            Label(context, "Measuring…", new Point(12, 10), Muted, 12);
            return;
        }

        var plot = new Rect(46, 12, Math.Max(10, bounds.Width - 58), Math.Max(10, bounds.Height - 44));
        switch (g.Visual)
        {
            case EffectVisual.FrequencyResponse:
                FrequencyAxes(context, plot, g.Rate, -36, 18);
                Curve(context, plot, g.Frequencies, g.Response, g.Rate, -36, 18, CurvePen, fill: true);
                break;
            case EffectVisual.Spectrum:
                FrequencyAxes(context, plot, g.Rate, -100, 0);
                Curve(context, plot, g.Frequencies, g.SpectrumBefore, g.Rate, -100, 0, BeforePen, fill: false);
                Curve(context, plot, g.Frequencies, g.Response, g.Rate, -100, 0, CurvePen, fill: false);
                break;
            case EffectVisual.Impulse:
                Impulse(context, plot, g);
                break;
            case EffectVisual.Room:
                Room(context, plot, g);
                break;
            case EffectVisual.Transfer:
                Transfer(context, plot, g);
                break;
            case EffectVisual.Shape:
                Shape(context, plot, g);
                break;
            case EffectVisual.Stereo:
                Stereo(context, plot, g);
                break;
            case EffectVisual.Waveform:
                Waveform(context, plot, g);
                break;
        }

        Label(context, g.Caption, new Point(10, bounds.Height - 20), Muted, 11, bounds.Width - 20);
    }

    // ---------------------------------------------------------------- frequency plots

    private static double FreqX(Rect plot, double f, int rate) =>
        plot.Left + (plot.Width * Math.Log(Math.Max(20, f) / 20) / Math.Log(rate / 2.0 / 20));

    private static double DbY(Rect plot, double db, double lo, double hi) => plot.Bottom - (plot.Height * (Math.Clamp(db, lo, hi) - lo) / (hi - lo));

    private static void FrequencyAxes(DrawingContext ctx, Rect plot, int rate, double lo, double hi)
    {
        foreach (double f in new[] { 50.0, 100, 200, 500, 1000, 2000, 5000, 10000, 20000 }.Where(f => f < rate / 2))
        {
            double x = FreqX(plot, f, rate);
            ctx.DrawLine(GridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            Label(ctx, f >= 1000 ? $"{f / 1000:0.#}k" : $"{f:0}", new Point(x - 8, plot.Bottom + 2), Muted, 10);
        }

        double step = hi - lo > 60 ? 20 : 6;
        for (double db = Math.Ceiling(lo / step) * step; db <= hi; db += step)
        {
            double y = DbY(plot, db, lo, hi);
            ctx.DrawLine(db == 0 ? AxisPen : GridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            Label(ctx, $"{db:+0;-0;0} dB", new Point(2, y - 7), Muted, 10);
        }
    }

    private static void Curve(DrawingContext ctx, Rect plot, double[] freqs, double[] db, int rate, double lo, double hi, Pen pen, bool fill)
    {
        if (freqs.Length < 2 || db.Length != freqs.Length)
        {
            return;
        }

        var points = freqs.Select((f, i) => new Point(FreqX(plot, f, rate), DbY(plot, db[i], lo, hi))).ToList();
        if (fill)
        {
            var area = new StreamGeometry();
            using (var c = area.Open())
            {
                c.BeginFigure(new Point(points[0].X, plot.Bottom), true);
                foreach (var p in points)
                {
                    c.LineTo(p);
                }

                c.LineTo(new Point(points[^1].X, plot.Bottom));
                c.EndFigure(true);
            }

            ctx.DrawGeometry(AccentFill, null, area);
        }

        Polyline(ctx, points, pen);
    }

    // ---------------------------------------------------------------- time plots

    private static void Impulse(DrawingContext ctx, Rect plot, EffectGraph g)
    {
        double mid = plot.Top + (plot.Height / 2);
        ctx.DrawLine(AxisPen, new Point(plot.Left, mid), new Point(plot.Right, mid));
        TimeAxis(ctx, plot, g.ImpulseLeft.Length / (double)g.Rate);
        Bars(ctx, plot, g.ImpulseLeft, mid, -1, Accent);
        Bars(ctx, plot, g.ImpulseRight, mid, 1, Cool);
        Label(ctx, "L", new Point(plot.Left + 4, plot.Top + 2), Accent, 11);
        Label(ctx, "R", new Point(plot.Left + 4, plot.Bottom - 16), Cool, 11);
    }

    /// <summary>Peak per pixel column, drawn up (dir −1) or down (dir 1) from <paramref name="mid"/>; height in dB over 60 dB.</summary>
    private static void Bars(DrawingContext ctx, Rect plot, float[] data, double mid, int dir, IBrush brush)
    {
        int cols = (int)plot.Width;
        if (data.Length == 0 || cols <= 0)
        {
            return;
        }

        double per = data.Length / (double)cols;
        for (int x = 0; x < cols; x++)
        {
            int a = (int)(x * per), b = Math.Min(data.Length, (int)((x + 1) * per) + 1);
            float peak = 0;
            for (int i = a; i < b; i++)
            {
                peak = Math.Max(peak, Math.Abs(data[i]));
            }

            double db = DspMath.GainToDb(peak);
            if (db < -60)
            {
                continue;
            }

            double h = Math.Min(plot.Height / 2, (plot.Height / 2) * (db + 60) / 60);
            ctx.FillRectangle(brush, new Rect(plot.Left + x, dir < 0 ? mid - h : mid, 1, h));
        }
    }

    private static void TimeAxis(DrawingContext ctx, Rect plot, double seconds)
    {
        if (seconds <= 0)
        {
            return;
        }

        double step = seconds > 5 ? 1 : seconds > 2 ? 0.5 : seconds > 0.8 ? 0.2 : 0.1;
        for (double t = step; t < seconds; t += step)
        {
            double x = plot.Left + (plot.Width * t / seconds);
            ctx.DrawLine(GridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            Label(ctx, $"{t:0.#} s", new Point(x - 10, plot.Bottom + 2), Muted, 10);
        }
    }

    private static void Room(DrawingContext ctx, Rect plot, EffectGraph g)
    {
        // Left: the room from above, scaled by the size; the wall shade shows the damping (darker = more absorbent).
        double side = Math.Min(plot.Height, plot.Width * 0.38);
        var box = new Rect(plot.Left, plot.Top, side, side);
        double scale = 0.3 + (0.7 * g.RoomSize / 100);
        var room = new Rect(box.Center.X - (box.Width * scale / 2), box.Center.Y - (box.Height * scale * 0.75 / 2), box.Width * scale, box.Height * scale * 0.75);
        byte wall = (byte)Math.Clamp(220 - (g.Damping * 1.6), 40, 220);
        ctx.FillRectangle(new SolidColorBrush(Color.FromArgb(40, 230, 162, 60)), room);
        ctx.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromRgb(wall, (byte)(wall * 0.75), (byte)(wall * 0.4))), 3), room);
        var listener = room.Center;
        ctx.DrawEllipse(Accent, null, listener, 4, 4);
        for (int k = 1; k <= 4; k++)
        {
            // Rings fade faster when the decay is short.
            double r = Math.Min(room.Width, room.Height) / 2 * k / 4;
            byte alpha = (byte)Math.Clamp(160 * Math.Pow(0.5, k / Math.Max(0.2, g.Decay)), 10, 160);
            ctx.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(alpha, 230, 162, 60)), 1), listener, r, r);
        }

        Label(ctx, $"size {g.RoomSize:0} % · damping {g.Damping:0} %", new Point(box.Left, box.Bottom - 14), Muted, 10);

        // Right: the measured decay in dB, with the RT60 marked.
        var decay = new Rect(box.Right + 30, plot.Top, Math.Max(10, plot.Right - box.Right - 30), plot.Height);
        double seconds = g.ImpulseLeft.Length / (double)g.Rate;
        for (double db = 0; db >= -60; db -= 20)
        {
            double y = decay.Top + (decay.Height * -db / 60);
            ctx.DrawLine(GridPen, new Point(decay.Left, y), new Point(decay.Right, y));
            Label(ctx, $"{db:0}", new Point(decay.Left - 24, y - 7), Muted, 10);
        }

        int cols = Math.Max(1, (int)decay.Width);
        int n = Math.Min(g.ImpulseLeft.Length, g.ImpulseRight.Length);
        double per = n / (double)cols;
        float overall = 1e-9f;
        for (int i = 1; i < n; i++)
        {
            overall = Math.Max(overall, Math.Max(Math.Abs(g.ImpulseLeft[i]), Math.Abs(g.ImpulseRight[i])));
        }

        for (int x = 0; x < cols; x++)
        {
            int a = Math.Max(1, (int)(x * per)), b = Math.Min(n, (int)((x + 1) * per) + 1);
            float peak = 0;
            for (int i = a; i < b; i++)
            {
                peak = Math.Max(peak, Math.Max(Math.Abs(g.ImpulseLeft[i]), Math.Abs(g.ImpulseRight[i])));
            }

            double db = DspMath.GainToDb(peak / overall);
            if (db > -60)
            {
                double h = decay.Height * (db + 60) / 60;
                ctx.FillRectangle(Accent, new Rect(decay.Left + x, decay.Bottom - h, 1, h));
            }
        }

        if (g.Decay < seconds)
        {
            double x = decay.Left + (decay.Width * g.Decay / seconds);
            ctx.DrawLine(RefPen, new Point(x, decay.Top), new Point(x, decay.Bottom));
            Label(ctx, $"RT60 {g.Decay:0.##} s", new Point(x + 4, decay.Top), Muted, 10);
        }
    }

    private static void Transfer(DrawingContext ctx, Rect plot, EffectGraph g)
    {
        const double Lo = -60, Hi = 12;
        var square = SquareIn(plot);
        for (double db = Lo; db <= Hi; db += 12)
        {
            double x = square.Left + (square.Width * (db - Lo) / (Hi - Lo));
            double y = square.Bottom - (square.Height * (db - Lo) / (Hi - Lo));
            ctx.DrawLine(GridPen, new Point(x, square.Top), new Point(x, square.Bottom));
            ctx.DrawLine(GridPen, new Point(square.Left, y), new Point(square.Right, y));
            Label(ctx, $"{db:0}", new Point(x - 8, square.Bottom + 2), Muted, 10);
            Label(ctx, $"{db:0}", new Point(square.Left - 26, y - 7), Muted, 10);
        }

        ctx.DrawLine(RefPen, new Point(square.Left, square.Bottom), new Point(square.Right, square.Top));
        Polyline(ctx, g.TransferIn.Select((i, k) => new Point(
            square.Left + (square.Width * (i - Lo) / (Hi - Lo)),
            square.Bottom - (square.Height * (Math.Clamp(g.TransferOut[k], Lo, Hi) - Lo) / (Hi - Lo)))).ToList(), CurvePen);
        Label(ctx, "in dB →", new Point(square.Right - 40, square.Bottom - 16), Muted, 10);
        Label(ctx, "out dB", new Point(square.Left + 4, square.Top), Muted, 10);
    }

    private static void Shape(DrawingContext ctx, Rect plot, EffectGraph g)
    {
        var square = SquareIn(plot);
        var center = square.Center;
        ctx.DrawLine(AxisPen, new Point(square.Left, center.Y), new Point(square.Right, center.Y));
        ctx.DrawLine(AxisPen, new Point(center.X, square.Top), new Point(center.X, square.Bottom));
        ctx.DrawLine(RefPen, new Point(square.Left, center.Y + (square.Height / 2 / 1.2)), new Point(square.Right, center.Y - (square.Height / 2 / 1.2)));
        int n = g.Shape.Length;
        Polyline(ctx, g.Shape.Select((v, i) => new Point(
            square.Left + (square.Width * i / Math.Max(1, n - 1)),
            center.Y - (square.Height / 2 * Math.Clamp(v, -1.2f, 1.2f) / 1.2))).ToList(), CurvePen);
        Label(ctx, "in →", new Point(square.Right - 28, center.Y + 2), Muted, 10);
        Label(ctx, "out", new Point(center.X + 4, square.Top), Muted, 10);
    }

    private static void Stereo(DrawingContext ctx, Rect plot, EffectGraph g)
    {
        var square = SquareIn(plot);
        var c = square.Center;
        double r = square.Width / 2;
        ctx.DrawEllipse(null, AxisPen, c, r, r);
        ctx.DrawLine(AxisPen, new Point(c.X, square.Top), new Point(c.X, square.Bottom));
        ctx.DrawLine(GridPen, new Point(c.X - (r * 0.707), c.Y - (r * 0.707)), new Point(c.X + (r * 0.707), c.Y + (r * 0.707)));
        ctx.DrawLine(GridPen, new Point(c.X + (r * 0.707), c.Y - (r * 0.707)), new Point(c.X - (r * 0.707), c.Y + (r * 0.707)));
        Label(ctx, "L", new Point(c.X - (r * 0.75) - 10, c.Y - (r * 0.75) - 8), Muted, 11);
        Label(ctx, "R", new Point(c.X + (r * 0.75) + 2, c.Y - (r * 0.75) - 8), Muted, 11);
        if (g.Channels == 2)
        {
            Dots(ctx, g.Before, c, r, Ghost);
            Dots(ctx, g.After, c, r, Accent);
        }
    }

    /// <summary>A goniometer: the side signal (L−R) across, the mid (L+R) up; at most 4000 points.</summary>
    private static void Dots(DrawingContext ctx, float[] s, Point c, double r, IBrush brush)
    {
        int frames = s.Length / 2;
        if (frames == 0)
        {
            return;
        }

        int step = Math.Max(1, frames / 4000);
        float peak = Math.Max(1e-6f, s.Max(MathF.Abs));
        for (int f = 0; f < frames; f += step)
        {
            double l = s[f * 2] / peak, rr = s[(f * 2) + 1] / peak;
            double x = c.X + ((l - rr) * 0.707 * r * 0.7);
            double y = c.Y - ((l + rr) * 0.707 * r * 0.7);
            ctx.FillRectangle(brush, new Rect(x, y, 1.5, 1.5));
        }
    }

    private static void Waveform(DrawingContext ctx, Rect plot, EffectGraph g)
    {
        double mid = plot.Top + (plot.Height / 2);
        ctx.DrawLine(AxisPen, new Point(plot.Left, mid), new Point(plot.Right, mid));
        TimeAxis(ctx, plot, g.Before.Length / (double)Math.Max(1, g.Channels) / g.Rate);
        Envelope(ctx, plot, g.Before, g.Channels, mid, Ghost);
        Envelope(ctx, plot, g.After, g.Channels, mid, AccentStrong);
    }

    private static void Envelope(DrawingContext ctx, Rect plot, float[] s, int ch, double mid, IBrush brush)
    {
        int frames = s.Length / Math.Max(1, ch);
        int cols = (int)plot.Width;
        if (frames == 0 || cols <= 0)
        {
            return;
        }

        double per = frames / (double)cols;
        for (int x = 0; x < cols; x++)
        {
            int a = (int)(x * per), b = Math.Min(frames, (int)((x + 1) * per) + 1);
            float lo = 0, hi = 0;
            for (int f = a; f < b; f++)
            {
                for (int c = 0; c < ch; c++)
                {
                    float v = s[(f * ch) + c];
                    lo = Math.Min(lo, v);
                    hi = Math.Max(hi, v);
                }
            }

            double y1 = mid - (Math.Clamp(hi, -1, 1) * plot.Height / 2), y2 = mid - (Math.Clamp(lo, -1, 1) * plot.Height / 2);
            ctx.FillRectangle(brush, new Rect(plot.Left + x, y1, 1, Math.Max(1, y2 - y1)));
        }
    }

    // ---------------------------------------------------------------- helpers

    private static Rect SquareIn(Rect plot)
    {
        double side = Math.Min(plot.Width, plot.Height);
        return new Rect(plot.Left + ((plot.Width - side) / 2), plot.Top, side, side);
    }

    private static void Polyline(DrawingContext ctx, IReadOnlyList<Point> points, Pen pen)
    {
        if (points.Count < 2)
        {
            return;
        }

        var geometry = new StreamGeometry();
        using (var c = geometry.Open())
        {
            c.BeginFigure(points[0], false);
            foreach (var p in points.Skip(1))
            {
                c.LineTo(p);
            }
        }

        ctx.DrawGeometry(null, pen, geometry);
    }

    private static void Label(DrawingContext ctx, string text, Point at, IBrush brush, double size, double maxWidth = 0)
    {
        var t = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, size, brush);
        if (maxWidth > 0)
        {
            t.MaxTextWidth = maxWidth;
            t.MaxLineCount = 1;
            t.Trimming = TextTrimming.CharacterEllipsis;
        }

        ctx.DrawText(t, at);
    }
}
