using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using SoundscapeTool.App.ViewModels;
using SoundscapeTool.KeyValues;

namespace SoundscapeTool.App.Controls;

/// <summary>
/// Draws one lane per rule of the playing soundscape: bars for sounds that played in the last seconds (height follows
/// the engine volume), and diamonds for the next scheduled <c>playrandom</c> shots.
/// </summary>
public sealed class TimelineControl : Control
{
    public static readonly StyledProperty<TimelineModel?> ModelProperty =
        AvaloniaProperty.Register<TimelineControl, TimelineModel?>(nameof(Model));

    private const double LabelWidth = 190;
    private const double LaneHeight = 22;
    private const double AxisHeight = 18;
    private const double FutureSeconds = 10;

    private static readonly IBrush BackgroundBrush = new SolidColorBrush(Color.Parse("#141619"));
    private static readonly IBrush LaneAlt = new SolidColorBrush(Color.Parse("#191C20"));
    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.Parse("#2A2F35")), 1);
    private static readonly IPen NowPen = new Pen(new SolidColorBrush(Color.Parse("#E6A23C")), 1.5);
    private static readonly IBrush TextBrush = new SolidColorBrush(Color.Parse("#AEB5BF"));
    private static readonly Typeface Face = new(FontFamily.Default);

    static TimelineControl()
    {
        AffectsRender<TimelineControl>(ModelProperty);
        AffectsMeasure<TimelineControl>(ModelProperty);
    }

    public TimelineModel? Model
    {
        get => GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        int lanes = Math.Max(1, Model?.Lanes.Count ?? 1);
        return new Size(double.IsInfinity(availableSize.Width) ? 600 : availableSize.Width, AxisHeight + lanes * LaneHeight + 4);
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(BackgroundBrush, bounds);
        var model = Model;
        if (model is null || model.Lanes.Count == 0)
        {
            DrawLabel(context, "The timeline shows the sounds of the playing soundscape.", new Point(10, 8), 12);
            return;
        }

        double plotLeft = LabelWidth;
        double plotWidth = Math.Max(10, bounds.Width - plotLeft - 8);
        double start = model.Now - model.Window;
        double span = model.Window + FutureSeconds;
        double X(double t) => plotLeft + (t - start) / span * plotWidth;

        var laneIndex = new Dictionary<KvNode, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < model.Lanes.Count; i++)
        {
            var (lane, label, brush) = model.Lanes[i];
            laneIndex[lane] = i;
            double y = AxisHeight + i * LaneHeight;
            if (i % 2 == 1)
            {
                context.FillRectangle(LaneAlt, new Rect(0, y, bounds.Width, LaneHeight));
            }

            context.FillRectangle(brush, new Rect(6, y + 7, 8, 8), 2);
            using (context.PushClip(new Rect(18, y, LabelWidth - 22, LaneHeight)))
            {
                DrawLabel(context, label, new Point(20, y + 4), 11);
            }
        }

        // Grid: one line every 5 seconds.
        double firstTick = Math.Ceiling(start / 5) * 5;
        for (double t = firstTick; t <= start + span; t += 5)
        {
            if (t < 0)
            {
                continue;
            }

            double x = X(t);
            context.DrawLine(GridPen, new Point(x, AxisHeight - 4), new Point(x, bounds.Height));
            DrawLabel(context, TimeSpan.FromSeconds(t).ToString(@"m\:ss", CultureInfo.InvariantCulture), new Point(x + 3, 2), 10);
        }

        using (context.PushClip(new Rect(plotLeft, 0, plotWidth, bounds.Height)))
        {
            foreach (var seg in model.Segments)
            {
                if (!laneIndex.TryGetValue(seg.Lane, out int i))
                {
                    continue;
                }

                double y = AxisHeight + i * LaneHeight;
                double x0 = X(Math.Max(seg.Start, start));
                double x1 = Math.Max(x0 + 2, X(seg.End));
                double h = Math.Max(3, (LaneHeight - 6) * Math.Clamp(seg.Volume, 0, 1));
                context.FillRectangle(seg.Brush, new Rect(x0, y + LaneHeight - 3 - h, x1 - x0, h), 2);
            }

            foreach (var m in model.Upcoming)
            {
                if (!laneIndex.TryGetValue(m.Lane, out int i) || m.Time > start + span)
                {
                    continue;
                }

                double x = X(m.Time);
                double cy = AxisHeight + i * LaneHeight + LaneHeight / 2;
                var geometry = new StreamGeometry();
                using (var g = geometry.Open())
                {
                    g.BeginFigure(new Point(x, cy - 5), true);
                    g.LineTo(new Point(x + 5, cy));
                    g.LineTo(new Point(x, cy + 5));
                    g.LineTo(new Point(x - 5, cy));
                    g.EndFigure(true);
                }

                context.DrawGeometry(null, new Pen(m.Brush, 1.5), geometry);
            }
        }

        double nowX = X(model.Now);
        context.DrawLine(NowPen, new Point(nowX, 0), new Point(nowX, bounds.Height));
    }

    private static void DrawLabel(DrawingContext context, string text, Point at, double size)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, size, TextBrush);
        context.DrawText(formatted, at);
    }
}
