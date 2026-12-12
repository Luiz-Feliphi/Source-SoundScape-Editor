using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using SoundscapeTool.App.ViewModels;

namespace SoundscapeTool.App.Controls;

/// <summary>
/// Top-down map of the Spatial Preview (Source axes: +X right, +Y up; yaw 0 faces +X). Drag the listener or an emitter, W/A/S/D walk
/// (Shift runs), Q/E or Ctrl+wheel turn, the wheel zooms, the right or middle button pans (which turns Follow off).
/// With the Wall or Room tool a drag draws; otherwise walls can be dragged by the middle or an end, and Delete removes the selected one.
/// The rings around the selected emitter are where the engine's distance gain reaches −6, −20, −40 (snd_gain_min) and −60 dB.
/// </summary>
public sealed class SpatialMapControl : Control
{
    public static readonly StyledProperty<SpatialPreviewViewModel?> MapProperty = AvaloniaProperty.Register<SpatialMapControl, SpatialPreviewViewModel?>(nameof(Map));

    private static readonly IBrush Back = new SolidColorBrush(Color.Parse("#111316"));
    private static readonly Pen GridMinor = new(new SolidColorBrush(Color.Parse("#1B1E22")), 1);
    private static readonly Pen GridMajor = new(new SolidColorBrush(Color.Parse("#262A30")), 1);
    private static readonly Pen AxisX = new(new SolidColorBrush(Color.Parse("#884DB6C2")), 1.5);
    private static readonly Pen AxisY = new(new SolidColorBrush(Color.Parse("#889D84E3")), 1.5);
    private static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#E6A23C"));
    private static readonly IBrush Text = new SolidColorBrush(Color.Parse("#B8BEC8"));
    private static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#6F7782"));
    private static readonly IBrush ListenerBody = new SolidColorBrush(Color.Parse("#DCE0E6"));
    private static readonly IBrush Cone = new SolidColorBrush(Color.Parse("#22E6A23C"));
    private static readonly Pen LinkPen = new(new SolidColorBrush(Color.Parse("#AAE6A23C")), 1, new DashStyle(new[] { 4.0, 3.0 }, 0));
    private static readonly Pen BlockedPen = new(new SolidColorBrush(Color.Parse("#CCE5534B")), 1.5, new DashStyle(new[] { 4.0, 3.0 }, 0));
    private static readonly IBrush WallBrush = new SolidColorBrush(Color.Parse("#8A93A0"));
    private static readonly IBrush RoofFill = new SolidColorBrush(Color.Parse("#225C9DDB"));
    private static readonly Pen RoofPen = new(new SolidColorBrush(Color.Parse("#665C9DDB")), 1, new DashStyle(new[] { 5.0, 4.0 }, 0));
    private static readonly Typeface Face = new("Segoe UI");

    private static readonly (double Db, Color Color, string Label)[] Rings =
    {
        (-6, Color.Parse("#58AE5C"), "−6 dB near"),
        (-20, Color.Parse("#D6A42E"), "−20 dB"),
        (-40, Color.Parse("#E5534B"), "−40 dB snd_gain_min"),
        (-60, Color.Parse("#6F7782"), "−60 dB engine floor"),
    };

    private SpatialPreviewViewModel? _map;
    private object? _dragging; // "listener", "pan", "draw", a SpatialEmitter or a SpatialWall
    private bool _wallMoved;
    private int _wallEnd; // the end of the dragged wall that moves: 1, 2, or 0 for all of it
    private (double X, double Y) _grab; // where a draw started, or the point of the wall that was grabbed
    private (double X, double Y) _drawTo;
    private Point _panFrom;
    private double _viewX, _viewY;

    static SpatialMapControl() => AffectsRender<SpatialMapControl>(MapProperty);

    public SpatialMapControl()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    public SpatialPreviewViewModel? Map
    {
        get => GetValue(MapProperty);
        set => SetValue(MapProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MapProperty)
        {
            if (_map is not null)
            {
                _map.Changed -= InvalidateVisual;
            }

            _map = change.GetNewValue<SpatialPreviewViewModel?>();
            if (_map is not null)
            {
                _map.Changed += InvalidateVisual;
            }
        }
    }

    // ---------------------------------------------------------------- coordinates

    private double Scale => 1 / Math.Max(0.05, _map?.UnitsPerPixel ?? 2);

    private (double X, double Y) Center => _map is { Follow: true } m ? (m.ListenerX, m.ListenerY) : (_viewX, _viewY);

    private Point ToScreen(double x, double y)
    {
        var (cx, cy) = Center;
        return new Point((Bounds.Width / 2) + ((x - cx) * Scale), (Bounds.Height / 2) - ((y - cy) * Scale));
    }

    private (double X, double Y) ToWorld(Point p)
    {
        var (cx, cy) = Center;
        return (cx + ((p.X - (Bounds.Width / 2)) / Scale), cy - ((p.Y - (Bounds.Height / 2)) / Scale));
    }

    // ---------------------------------------------------------------- input

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_map is not { } map)
        {
            return;
        }

        Focus();
        var point = e.GetCurrentPoint(this);
        var p = point.Position;
        if (point.Properties.IsRightButtonPressed || point.Properties.IsMiddleButtonPressed)
        {
            (_viewX, _viewY) = Center;
            map.Follow = false;
            _dragging = "pan";
            _panFrom = p;
        }
        else if (map.EraseWalls)
        {
            map.SelectedWall = HitWall(map, p);
            map.RemoveWallCommand.Execute(null);
            return;
        }
        else if (map.IsDrawing)
        {
            _dragging = "draw";
            _grab = _drawTo = Snap(ToWorld(p));
        }
        else if (Distance(p, ToScreen(map.ListenerX, map.ListenerY)) <= 14)
        {
            _dragging = "listener";
        }
        else if (map.Emitters.LastOrDefault(em => Distance(p, ToScreen(em.X, em.Y)) <= 12) is { } hit)
        {
            map.SelectedEmitter = hit;
            _dragging = hit;
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            var (wx, wy) = ToWorld(p);
            map.FaceTowards(wx, wy);
        }
        else
        {
            var wall = HitWall(map, p);

            // A roof fills its whole room: the first click only selects it, or a drag on the floor would carry the roof away.
            bool drag = wall is not null && (!wall.IsRoof || ReferenceEquals(wall, map.SelectedWall));
            map.SelectedWall = wall;
            if (!drag)
            {
                return;
            }

            _dragging = wall;
            _grab = ToWorld(p);
            _wallMoved = false;
        }

        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_map is not { } map || _dragging is null)
        {
            return;
        }

        var p = e.GetPosition(this);
        var (wx, wy) = ToWorld(p);
        switch (_dragging)
        {
            case "pan":
                _viewX -= (p.X - _panFrom.X) / Scale;
                _viewY += (p.Y - _panFrom.Y) / Scale;
                _panFrom = p;
                InvalidateVisual();
                break;
            case "listener":
                if (map.Follow)
                {
                    // Dragging a centred listener would move the map under the pointer; pin the view while dragging.
                    (_viewX, _viewY) = Center;
                    map.Follow = false;
                    (wx, wy) = ToWorld(p);
                }

                map.SetListener(wx, wy);
                break;
            case SpatialEmitter emitter:
                map.MoveEmitter(emitter, wx, wy);
                break;
            case "draw":
                _drawTo = Snap((wx, wy));
                InvalidateVisual();
                break;
            case SpatialWall wall:
                var before = (wall.X1, wall.Y1, wall.X2, wall.Y2);
                if (_wallEnd == 0)
                {
                    var (dx, dy) = Snap((wx - _grab.X, wy - _grab.Y));
                    (wall.X1, wall.Y1, wall.X2, wall.Y2) = (wall.X1 + dx, wall.Y1 + dy, wall.X2 + dx, wall.Y2 + dy);
                    _grab = (_grab.X + dx, _grab.Y + dy);
                }
                else if (_wallEnd == 1)
                {
                    (wall.X1, wall.Y1) = Snap((wx, wy));
                }
                else
                {
                    (wall.X2, wall.Y2) = Snap((wx, wy));
                }

                bool flat = wall.X1 == wall.X2 && wall.Y1 == wall.Y2;
                if (flat || (wall.IsRoof && (wall.X1 == wall.X2 || wall.Y1 == wall.Y2)))
                {
                    (wall.X1, wall.Y1, wall.X2, wall.Y2) = before; // not down to nothing
                }

                _wallMoved |= before != (wall.X1, wall.Y1, wall.X2, wall.Y2);
                InvalidateVisual();
                break;
        }
    }

    private static (double X, double Y) Snap((double X, double Y) p) =>
        (Math.Round(p.X / SpatialWall.Grid) * SpatialWall.Grid, Math.Round(p.Y / SpatialWall.Grid) * SpatialWall.Grid);

    /// <summary>The wall, else the roof, under the pointer; an end of the selected one wins and sets <see cref="_wallEnd"/>.</summary>
    private SpatialWall? HitWall(SpatialPreviewViewModel map, Point p)
    {
        _wallEnd = 0;
        if (map.SelectedWall is { } selected)
        {
            _wallEnd = Distance(p, ToScreen(selected.X1, selected.Y1)) <= 8 ? 1 : Distance(p, ToScreen(selected.X2, selected.Y2)) <= 8 ? 2 : 0;
            if (_wallEnd != 0)
            {
                return selected;
            }
        }

        return map.Walls.LastOrDefault(w => !w.IsRoof && SegmentDistance(p, ToScreen(w.X1, w.Y1), ToScreen(w.X2, w.Y2)) <= Math.Max(6, SpatialWall.Thickness / 2 * Scale))
            ?? map.Walls.LastOrDefault(w => w.IsRoof && RoofRect(w).Contains(p));
    }

    private Rect RoofRect(SpatialWall roof) => new Rect(ToScreen(roof.X1, roof.Y1), ToScreen(roof.X2, roof.Y2)).Normalize();

    private static double SegmentDistance(Point p, Point a, Point b)
    {
        var d = b - a;
        double length = (d.X * d.X) + (d.Y * d.Y);
        double t = length == 0 ? 0 : Math.Clamp((((p.X - a.X) * d.X) + ((p.Y - a.Y) * d.Y)) / length, 0, 1);
        return Distance(p, a + (d * t));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var ended = _dragging;
        _dragging = null;
        if (ended is "draw")
        {
            _map?.FinishDrawing(_grab.X, _grab.Y, _drawTo.X, _drawTo.Y);
        }
        else if (ended is SpatialWall && _wallMoved)
        {
            _map?.RebuildWalls();
        }

        e.Pointer.Capture(null);
    }

    /// <summary>Another window took the mouse in the middle of a drag: the button's release will not come here.</summary>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_dragging is SpatialWall && _wallMoved)
        {
            _map?.RebuildWalls();
        }

        _dragging = null;
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_map is not { } map)
        {
            return;
        }

        double delta = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            map.Turn(delta > 0 ? 10 : -10);
        }
        else if (delta > 0)
        {
            map.ZoomInCommand.Execute(null);
        }
        else
        {
            map.ZoomOutCommand.Execute(null);
        }

        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_map is not { } map)
        {
            return;
        }

        double step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 64 : 16; // units per key repeat; Shift runs
        switch (e.Key)
        {
            case Key.W or Key.Up:
                map.Walk(step, 0);
                break;
            case Key.S or Key.Down:
                map.Walk(-step, 0);
                break;
            case Key.A:
                map.Walk(0, -step);
                break;
            case Key.D:
                map.Walk(0, step);
                break;
            case Key.Q or Key.Left:
                map.Turn(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 45 : 5);
                break;
            case Key.E or Key.Right:
                map.Turn(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -45 : -5);
                break;
            case Key.Delete when map.SelectedWall is not null:
                map.RemoveWallCommand.Execute(null);
                break;
            case Key.Escape when map.IsDrawing || map.EraseWalls:
                _dragging = null;
                map.DrawWall = map.DrawRoom = map.EraseWalls = false;
                InvalidateVisual();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private static double Distance(Point a, Point b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));

    // ---------------------------------------------------------------- drawing

    public override void Render(DrawingContext ctx)
    {
        base.Render(ctx);
        var bounds = new Rect(Bounds.Size);
        ctx.FillRectangle(Back, bounds);
        if (_map is not { } map)
        {
            return;
        }

        DrawGrid(ctx, bounds);
        DrawWalls(ctx, map);
        if (map.SelectedEmitter is { } selected)
        {
            DrawRings(ctx, selected);
        }

        var listener = ToScreen(map.ListenerX, map.ListenerY);
        if (map.SelectedEmitter is { } sel)
        {
            var at = ToScreen(sel.X, sel.Y);
            bool blocked = sel.WallDb < -0.01;
            ctx.DrawLine(blocked ? BlockedPen : LinkPen, listener, at);
            Label(ctx, FormattableString.Invariant($"{sel.Distance:0} u · {sel.Distance / 39.37:0.#} m") + (blocked ? FormattableString.Invariant($" · walls {sel.WallDb:0.#} dB") : string.Empty), new Point((listener.X + at.X) / 2 + 6, (listener.Y + at.Y) / 2 - 8), Accent, 11);
        }

        foreach (var marker in map.WorldMarkers)
        {
            var p = ToScreen(marker.Point.X, marker.Point.Y);
            var diamond = new StreamGeometry();
            using (var g = diamond.Open())
            {
                g.BeginFigure(new Point(p.X, p.Y - 6), true);
                g.LineTo(new Point(p.X + 6, p.Y));
                g.LineTo(new Point(p.X, p.Y + 6));
                g.LineTo(new Point(p.X - 6, p.Y));
                g.EndFigure(true);
            }

            ctx.DrawGeometry(new SolidColorBrush(Color.Parse("#9D84E3")), null, diamond);
            Label(ctx, "origin · " + Path.GetFileName(marker.Wave), new Point(p.X + 8, p.Y - 7), Muted, 10);
        }

        foreach (var emitter in map.Emitters)
        {
            DrawEmitter(ctx, emitter, ReferenceEquals(emitter, map.SelectedEmitter));
        }

        DrawListener(ctx, listener, map.ListenerYaw);
        DrawScaleBar(ctx, bounds);
        Label(ctx, map.IsActive ? "● the preview listens from here" : "○ preview uses another listener setup — press Use in preview",
            new Point(10, 8), map.IsActive ? Accent : Muted, 11.5);
    }

    private void DrawGrid(DrawingContext ctx, Rect bounds)
    {
        // A major line every 1, 2 or 5 × 10^n units, at least ~80 px apart; four minor lines between.
        double unitsPerPixel = 1 / Scale;
        double major = 1;
        foreach (double m in new[] { 8.0, 16, 32, 64, 128, 256, 512, 1024, 2048, 4096, 8192, 16384 })
        {
            major = m;
            if (m / unitsPerPixel >= 80)
            {
                break;
            }
        }

        var (x0, y1) = ToWorld(new Point(0, 0));
        var (x1, y0) = ToWorld(new Point(bounds.Width, bounds.Height));
        double minor = major / 4;
        for (double x = Math.Floor(x0 / minor) * minor; x <= x1; x += minor)
        {
            double sx = ToScreen(x, 0).X;
            bool isMajor = Math.Abs(x / major - Math.Round(x / major)) < 1e-6;
            ctx.DrawLine(Math.Abs(x) < 1e-6 ? AxisY : isMajor ? GridMajor : GridMinor, new Point(sx, 0), new Point(sx, bounds.Height));
            if (isMajor)
            {
                Label(ctx, x.ToString("0", CultureInfo.InvariantCulture), new Point(sx + 3, bounds.Height - 16), Muted, 9.5);
            }
        }

        for (double y = Math.Floor(y0 / minor) * minor; y <= y1; y += minor)
        {
            double sy = ToScreen(0, y).Y;
            bool isMajor = Math.Abs(y / major - Math.Round(y / major)) < 1e-6;
            ctx.DrawLine(Math.Abs(y) < 1e-6 ? AxisX : isMajor ? GridMajor : GridMinor, new Point(0, sy), new Point(bounds.Width, sy));
            if (isMajor)
            {
                Label(ctx, y.ToString("0", CultureInfo.InvariantCulture), new Point(3, sy - 13), Muted, 9.5);
            }
        }

        var origin = ToScreen(0, 0);
        Label(ctx, "+X", new Point(Math.Min(bounds.Width - 24, Math.Max(4, origin.X + 60)), origin.Y + 2), new SolidColorBrush(Color.Parse("#4DB6C2")), 10);
        Label(ctx, "+Y", new Point(origin.X + 4, Math.Min(bounds.Height - 16, Math.Max(4, origin.Y - 72))), new SolidColorBrush(Color.Parse("#9D84E3")), 10);
    }

    private void DrawWalls(DrawingContext ctx, SpatialPreviewViewModel map)
    {
        foreach (var wall in map.Walls.OrderByDescending(w => w.IsRoof))
        {
            bool selected = ReferenceEquals(wall, map.SelectedWall);
            var a = ToScreen(wall.X1, wall.Y1);
            var b = ToScreen(wall.X2, wall.Y2);
            if (wall.IsRoof)
            {
                var rect = RoofRect(wall);
                ctx.DrawRectangle(RoofFill, selected ? new Pen(Accent, 2) : RoofPen, rect);
                Label(ctx, "roof", new Point(rect.X + 12, rect.Y + 12), Muted, 10);
            }
            else
            {
                ctx.DrawLine(new Pen(selected ? Accent : WallBrush, Math.Max(3, SpatialWall.Thickness * Scale)), a, b);
            }

            if (selected)
            {
                ctx.DrawEllipse(Back, new Pen(Accent, 2), a, 5, 5);
                ctx.DrawEllipse(Back, new Pen(Accent, 2), b, 5, 5);
            }
        }

        if (_dragging is "draw")
        {
            var a = ToScreen(_grab.X, _grab.Y);
            var b = ToScreen(_drawTo.X, _drawTo.Y);
            double w = Math.Abs(_drawTo.X - _grab.X);
            double h = Math.Abs(_drawTo.Y - _grab.Y);
            var pen = new Pen(Accent, 2);
            if (map.DrawRoom)
            {
                ctx.DrawRectangle(RoofFill, pen, new Rect(a, b).Normalize());
            }
            else
            {
                ctx.DrawLine(pen, a, b);
            }

            Label(ctx, map.DrawRoom ? $"{w:0} × {h:0} u" : $"{Math.Sqrt((w * w) + (h * h)):0} u", new Point(b.X + 10, b.Y + 6), Accent, 11);
        }
    }

    private void DrawRings(DrawingContext ctx, SpatialEmitter emitter)
    {
        var center = ToScreen(emitter.X, emitter.Y);
        if (emitter.Zone == AudibleZone.Everywhere)
        {
            Label(ctx, "sound level 0: heard at full level everywhere", new Point(center.X + 14, center.Y + 12), Muted, 10.5);
            return;
        }

        // Largest first so the inner fills sit on top.
        for (int i = Rings.Length - 1; i >= 0; i--)
        {
            var (db, color, label) = Rings[i];
            double radius = SpatialPreviewViewModel.RadiusFor(emitter.SoundLevel, db) * Scale;
            if (double.IsInfinity(radius) || radius > 100_000)
            {
                continue;
            }

            byte fillAlpha = (byte)(i == Rings.Length - 1 ? 0 : 18 + ((Rings.Length - i) * 6));
            ctx.DrawEllipse(new SolidColorBrush(Color.FromArgb(fillAlpha, color.R, color.G, color.B)),
                new Pen(new SolidColorBrush(Color.FromArgb(170, color.R, color.G, color.B)), 1, i == Rings.Length - 1 ? new DashStyle(new[] { 5.0, 4.0 }, 0) : null),
                center, radius, radius);
            if (radius > 30)
            {
                Label(ctx, $"{label} · {radius / Scale:0} u", new Point(center.X + (radius * 0.707) + 4, center.Y - (radius * 0.707) - 6), new SolidColorBrush(color), 10);
            }
        }
    }

    private void DrawEmitter(DrawingContext ctx, SpatialEmitter e, bool selected)
    {
        var p = ToScreen(e.X, e.Y);
        var color = !e.Enabled ? Color.Parse("#555B64") : e.Zone switch
        {
            AudibleZone.Near => Color.Parse("#58AE5C"),
            AudibleZone.Medium => Color.Parse("#D6A42E"),
            AudibleZone.Far => Color.Parse("#E5534B"),
            AudibleZone.Everywhere => Color.Parse("#5C9DDB"),
            _ => Color.Parse("#6F7782"),
        };
        var brush = new SolidColorBrush(color);
        if (e.Playing > 0 && e.Enabled)
        {
            // Sound waves leaving a playing emitter.
            double t = (DateTime.Now.Ticks / (double)TimeSpan.TicksPerSecond) % 1.2 / 1.2;
            for (int k = 0; k < 2; k++)
            {
                double phase = (t + (k * 0.5)) % 1;
                ctx.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)(200 * (1 - phase)), color.R, color.G, color.B)), 1.5), p, 11 + (phase * 22), 11 + (phase * 22));
            }
        }

        // A speaker: the box and the cone.
        var speaker = new StreamGeometry();
        using (var g = speaker.Open())
        {
            g.BeginFigure(new Point(p.X - 8, p.Y - 4), true);
            g.LineTo(new Point(p.X - 3, p.Y - 4));
            g.LineTo(new Point(p.X + 4, p.Y - 9));
            g.LineTo(new Point(p.X + 4, p.Y + 9));
            g.LineTo(new Point(p.X - 3, p.Y + 4));
            g.LineTo(new Point(p.X - 8, p.Y + 4));
            g.EndFigure(true);
        }

        ctx.DrawEllipse(new SolidColorBrush(Color.FromArgb(selected ? (byte)70 : (byte)35, color.R, color.G, color.B)), new Pen(brush, selected ? 2 : 1), p, 12, 12);
        ctx.DrawGeometry(e.Enabled ? brush : null, e.Enabled ? null : new Pen(brush, 1), speaker);
        Label(ctx, e.Index.ToString(CultureInfo.InvariantCulture), new Point(p.X + 9, p.Y + 5), selected ? Accent : Text, 11);
        if (selected || e.Rules.Count > 0)
        {
            string text = e.Enabled ? (e.Zone == AudibleZone.Everywhere ? "no attenuation" : FormattableString.Invariant($"{e.GainDb:0.#} dB")) : "unset";
            Label(ctx, text, new Point(p.X + 9, p.Y - 18), Muted, 10);
        }
    }

    private static void DrawListener(DrawingContext ctx, Point p, double yaw)
    {
        // Screen angle: yaw 0 faces +X (right), positive yaw turns towards +Y (up on screen).
        double a = -yaw * Math.PI / 180;
        Point At(double forward, double side) => new(p.X + (forward * Math.Cos(a)) - (side * Math.Sin(a)), p.Y + (forward * Math.Sin(a)) + (side * Math.Cos(a)));

        var cone = new StreamGeometry();
        using (var g = cone.Open())
        {
            g.BeginFigure(p, true);
            g.LineTo(At(70, -40));
            g.ArcTo(At(70, 40), new Size(80, 80), 0, false, SweepDirection.Clockwise);
            g.EndFigure(true);
        }

        ctx.DrawGeometry(Cone, null, cone);

        // Shoulders (an ellipse across the facing direction), then the head and the nose.
        var shoulders = new StreamGeometry();
        using (var g = shoulders.Open())
        {
            const int N = 24;
            for (int i = 0; i <= N; i++)
            {
                double t = 2 * Math.PI * i / N;
                var q = At(5 * Math.Cos(t), 11 * Math.Sin(t));
                if (i == 0)
                {
                    g.BeginFigure(q, true);
                }
                else
                {
                    g.LineTo(q);
                }
            }

            g.EndFigure(true);
        }

        ctx.DrawGeometry(new SolidColorBrush(Color.Parse("#3A4048")), new Pen(ListenerBody, 1.5), shoulders);
        ctx.DrawEllipse(ListenerBody, null, At(1, 0), 5.5, 5.5);
        ctx.DrawLine(new Pen(Accent, 2.5), At(5, 0), At(13, 0));
    }

    private void DrawScaleBar(DrawingContext ctx, Rect bounds)
    {
        double units = 1 / Scale * 100;
        double nice = new[] { 16.0, 32, 64, 128, 256, 512, 1024, 2048, 4096, 8192 }.LastOrDefault(u => u <= units, 16);
        double px = nice * Scale;
        var y = bounds.Height - 30;
        ctx.DrawLine(new Pen(Text, 2), new Point(bounds.Width - 20 - px, y), new Point(bounds.Width - 20, y));
        Label(ctx, FormattableString.Invariant($"{nice:0} u = {nice / 39.37:0.##} m"), new Point(bounds.Width - 20 - px, y - 16), Text, 10.5);
    }

    private static void Label(DrawingContext ctx, string text, Point at, IBrush brush, double size) =>
        ctx.DrawText(new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, size, brush), at);
}
