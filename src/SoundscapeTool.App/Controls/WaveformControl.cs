using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using SoundscapeTool.App.ViewModels;

namespace SoundscapeTool.App.Controls;

/// <summary>
/// The waveform of the sound being edited. The wheel scrolls through it, Ctrl+wheel zooms at the pointer, dragging selects
/// (the edges of a selection can be dragged), clicking the strip on top picks a sound, and the middle button pans.
/// </summary>
public sealed class WaveformControl : Control
{
    private const double RulerHeight = 18;
    private const double StripHeight = 16;
    private const double EdgeGrab = 6;

    private static readonly IBrush Back = new SolidColorBrush(Color.Parse("#14161A"));
    private static readonly IBrush Wave = new SolidColorBrush(Color.Parse("#5FB3C4"));
    private static readonly IBrush WaveSelected = new SolidColorBrush(Color.Parse("#FFE2A8"));
    private static readonly IBrush SelectionFill = new SolidColorBrush(Color.Parse("#40E6A23C"));
    private static readonly IBrush LoopFill = new SolidColorBrush(Color.Parse("#2658AE5C"));
    private static readonly IBrush SegmentFill = new SolidColorBrush(Color.Parse("#2A9D84E3"));
    private static readonly IBrush SegmentSelectedFill = new SolidColorBrush(Color.Parse("#559D84E3"));
    private static readonly IBrush Text = new SolidColorBrush(Color.Parse("#B8BEC8"));
    private static readonly Pen Center = new(new SolidColorBrush(Color.Parse("#2E333B")), 1);
    private static readonly Pen CursorPen = new(new SolidColorBrush(Color.Parse("#FFFFFF")), 1);
    private static readonly Pen PlayheadPen = new(new SolidColorBrush(Color.Parse("#58AE5C")), 1.5);
    private static readonly Pen LoopPen = new(new SolidColorBrush(Color.Parse("#58AE5C")), 1.5, new DashStyle(new[] { 3.0, 2.0 }, 0));
    private static readonly Pen EdgePen = new(new SolidColorBrush(Color.Parse("#E6A23C")), 1.5);
    private static readonly Typeface Face = new("Segoe UI");
    private static readonly Pen EnvelopePen = new(new SolidColorBrush(Color.Parse("#E6A23C")), 1.5);
    private static readonly IBrush EnvelopePoint = new SolidColorBrush(Color.Parse("#FFE2A8"));
    private const double PointGrab = 7;

    private AudioEditorViewModel? _editor;
    private DragMode _drag;
    private int _anchor;
    private double _panX;
    private int _envelopeIndex = -1;

    private enum DragMode
    {
        None,
        Select,
        EdgeStart,
        EdgeEnd,
        Pan,
        Envelope,
    }

    public WaveformControl()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Ibeam);
    }

    public WaveformViewport Viewport { get; } = new();

    /// <summary>The view moved or zoomed (the scroll bar follows).</summary>
    public event Action? ViewportChanged;

    public AudioEditorViewModel? Editor
    {
        get => _editor;
        set
        {
            if (_editor is not null)
            {
                _editor.ViewChanged -= OnViewChanged;
                _editor.ClipLoaded -= OnClipLoaded;
                _editor.ClipEdited -= OnClipEdited;
                _editor.RevealSelectionRequested -= ZoomToSelection;
            }

            _editor = value;
            if (_editor is not null)
            {
                _editor.ViewChanged += OnViewChanged;
                _editor.ClipLoaded += OnClipLoaded;
                _editor.ClipEdited += OnClipEdited;
                _editor.RevealSelectionRequested += ZoomToSelection;
            }
        }
    }

    /// <summary>Vertical (amplitude) zoom: 1 shows full scale; larger values magnify quiet audio. Shift + wheel changes it.</summary>
    public double AmplitudeZoom { get; private set; } = 1;

    public void ZoomIn() => Zoom(Bounds.Width / 2, 0.5);

    public void ZoomOut() => Zoom(Bounds.Width / 2, 2);

    public void ZoomFit()
    {
        Viewport.FitAll();
        AmplitudeZoom = 1;
        Changed();
    }

    public void ZoomToSelection()
    {
        if (_editor is { HasSelection: true } e)
        {
            Viewport.Show(e.SelectionStart, e.SelectionEnd);
            Changed();
        }
    }

    public void ScrollTo(double startFrame)
    {
        Viewport.ScrollTo(startFrame);
        InvalidateVisual();
    }

    private void Zoom(double pixel, double factor)
    {
        Viewport.ZoomAt(pixel, factor);
        Changed();
    }

    private void Changed()
    {
        ViewportChanged?.Invoke();
        InvalidateVisual();
    }

    private void OnClipLoaded()
    {
        Viewport.SetTotal(_editor?.Clip?.FrameCount ?? 0);
        AmplitudeZoom = 1;
        Changed();
    }

    /// <summary>An edit changed the sound's length: keep the zoom where possible.</summary>
    private void OnClipEdited()
    {
        Viewport.UpdateTotal(_editor?.Clip?.FrameCount ?? 0);
        Changed();
    }

    private void OnViewChanged()
    {
        if (_editor is { } e && _drag == DragMode.None)
        {
            // While playing, follow the playhead; otherwise follow the cursor (e.g. Skip to start/end).
            double target = e.Playhead >= 0 ? e.Playhead : e.Cursor;
            if (Viewport.Reveal(target))
            {
                ViewportChanged?.Invoke();
            }
        }

        InvalidateVisual();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Viewport.Resize(e.NewSize.Width);
        Changed();
    }

    // ---------------------------------------------------------------- input

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_editor?.Clip is null)
        {
            return;
        }

        double delta = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            Zoom(e.GetPosition(this).X, delta > 0 ? 0.75 : 1 / 0.75);
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            AmplitudeZoom = Math.Clamp(AmplitudeZoom * (delta > 0 ? 1.25 : 0.8), 1, 64);
            InvalidateVisual();
        }
        else
        {
            // Scroll a fifth of the view per notch: wheel up goes back in time.
            Viewport.ScrollPixels(-delta * Bounds.Width * 0.2);
            Changed();
        }

        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_editor?.Clip is not { } clip)
        {
            return;
        }

        Focus();
        var point = e.GetCurrentPoint(this);
        double x = point.Position.X;
        if (point.Properties.IsMiddleButtonPressed || point.Properties.IsRightButtonPressed)
        {
            _drag = DragMode.Pan;
            _panX = x;
            e.Pointer.Capture(this);
            return;
        }

        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        int frame = (int)Math.Clamp(Viewport.FrameAt(x), 0, clip.FrameCount);

        // Envelope tool: grab a point (Ctrl removes it) or add one where the pointer is.
        if (_editor.EnvelopeTool && point.Position.Y >= LanesTop)
        {
            int hit = EnvelopeHit(point.Position);
            if (hit >= 0 && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                _editor.RemoveEnvelopePoint(hit);
            }
            else
            {
                _envelopeIndex = hit >= 0 ? hit : _editor.SetEnvelopePoint(frame, GainAt(point.Position.Y));
                _drag = DragMode.Envelope;
                e.Pointer.Capture(this);
            }

            e.Handled = true;
            return;
        }

        // The strip under the ruler picks a sound.
        if (point.Position.Y > RulerHeight && point.Position.Y < RulerHeight + StripHeight)
        {
            var hit = _editor.Segments.FirstOrDefault(s => s.Start <= frame && frame < s.End);
            if (hit is not null)
            {
                _editor.SelectSegment(hit);
                e.Handled = true;
                return;
            }
        }

        if (_editor.HasSelection)
        {
            if (Math.Abs(Viewport.XOf(_editor.SelectionStart) - x) <= EdgeGrab)
            {
                _drag = DragMode.EdgeStart;
                _anchor = _editor.SelectionEnd;
            }
            else if (Math.Abs(Viewport.XOf(_editor.SelectionEnd) - x) <= EdgeGrab)
            {
                _drag = DragMode.EdgeEnd;
                _anchor = _editor.SelectionStart;
            }
        }

        if (_drag == DragMode.None)
        {
            _drag = DragMode.Select;
            _anchor = frame;
            _editor.Cursor = frame;
            _editor.ClearSelection();
        }

        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_editor?.Clip is not { } clip)
        {
            return;
        }

        double x = e.GetPosition(this).X;
        switch (_drag)
        {
            case DragMode.Envelope:
                _envelopeIndex = _editor.SetEnvelopePoint((int)Math.Clamp(Viewport.FrameAt(x), 0, clip.FrameCount), GainAt(e.GetPosition(this).Y), _envelopeIndex);
                break;
            case DragMode.Pan:
                Viewport.ScrollPixels(_panX - x);
                _panX = x;
                Changed();
                break;
            case DragMode.Select or DragMode.EdgeStart or DragMode.EdgeEnd:
            {
                int frame = (int)Math.Clamp(Viewport.FrameAt(x), 0, clip.FrameCount);

                // Dragging past an edge scrolls the view along.
                if (x < 0 || x > Bounds.Width)
                {
                    Viewport.ScrollPixels(x < 0 ? x * 0.3 : (x - Bounds.Width) * 0.3);
                    ViewportChanged?.Invoke();
                }

                _editor.SetSelection(_anchor, frame);
                break;
            }

            default:
                if (_editor.EnvelopeTool)
                {
                    Cursor = new Cursor(EnvelopeHit(e.GetPosition(this)) >= 0 ? StandardCursorType.Hand : StandardCursorType.Cross);
                    break;
                }

                Cursor = new Cursor(_editor.HasSelection && (Math.Abs(Viewport.XOf(_editor.SelectionStart) - x) <= EdgeGrab || Math.Abs(Viewport.XOf(_editor.SelectionEnd) - x) <= EdgeGrab)
                    ? StandardCursorType.SizeWestEast : StandardCursorType.Ibeam);
                break;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag != DragMode.None)
        {
            _drag = DragMode.None;
            e.Pointer.Capture(null);
        }
    }

    // ---------------------------------------------------------------- drawing

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        double w = Bounds.Width;
        double h = Bounds.Height;
        context.FillRectangle(Back, new Rect(0, 0, w, h));
        if (_editor?.Clip is not { } clip || _editor.Peaks is not { } peaks)
        {
            return;
        }

        var vp = Viewport;
        double top = RulerHeight + StripHeight;
        double lanesHeight = Math.Max(10, h - top);
        int channels = clip.Channels;
        double laneHeight = lanesHeight / channels;

        DrawSegments(context, vp, w, h, top);

        // Selection and loop shading go under the wave.
        if (_editor.HasSelection)
        {
            double a = vp.XOf(_editor.SelectionStart);
            double b = vp.XOf(_editor.SelectionEnd);
            context.FillRectangle(SelectionFill, new Rect(Math.Max(0, a), top, Math.Max(1, Math.Min(w, b) - Math.Max(0, a)), lanesHeight));
        }

        int columns = Math.Max(1, (int)Math.Ceiling(w));
        var min = new float[columns];
        var max = new float[columns];
        for (int c = 0; c < channels; c++)
        {
            double mid = top + (laneHeight * (c + 0.5));
            double half = laneHeight * 0.46 * AmplitudeZoom;
            context.DrawLine(Center, new Point(0, mid), new Point(w, mid));
            peaks.Fill(c, vp.StartFrame, vp.FramesPerPixel, min, max, columns);
            for (int x = 0; x < columns; x++)
            {
                if (vp.FrameAt(x) >= clip.FrameCount)
                {
                    break;
                }

                double limit = 1 / AmplitudeZoom; // magnified peaks stop at the lane edge instead of spilling into the next lane
                double y1 = mid - (Math.Clamp(max[x], -limit, limit) * half);
                double y2 = mid - (Math.Clamp(min[x], -limit, limit) * half);
                if (y2 - y1 < 1)
                {
                    y2 = y1 + 1;
                }

                bool inSelection = _editor.HasSelection && vp.FrameAt(x) >= _editor.SelectionStart && vp.FrameAt(x) < _editor.SelectionEnd;
                context.FillRectangle(inSelection ? WaveSelected : Wave, new Rect(x, y1, 1, y2 - y1));
            }
        }

        DrawRuler(context, vp, w, clip.SampleRate);

        if (_editor.HasSelection)
        {
            foreach (int edge in new[] { _editor.SelectionStart, _editor.SelectionEnd })
            {
                double x = vp.XOf(edge);
                context.DrawLine(EdgePen, new Point(x, top), new Point(x, h));
            }
        }
        else
        {
            double cx = vp.XOf(_editor.Cursor);
            context.DrawLine(CursorPen, new Point(cx, top), new Point(cx, h));
        }

        if (_editor.HasEnvelope || _editor.EnvelopeTool)
        {
            DrawEnvelope(context, vp, w);
        }

        if (_editor.Playhead >= 0)
        {
            double px = vp.XOf(_editor.Playhead);
            context.DrawLine(PlayheadPen, new Point(px, 0), new Point(px, h));
        }
    }

    // ---------------------------------------------------------------- envelope (gain 0 at the bottom, 1 in the middle, 2 at the top)

    private const double LanesTop = RulerHeight + StripHeight;

    private double YOfGain(double gain) => LanesTop + ((Bounds.Height - LanesTop) * (1 - (gain / AudioEditorViewModel.MaxEnvelopeGain)));

    private double GainAt(double y) => Math.Round(Math.Clamp((1 - ((y - LanesTop) / Math.Max(1, Bounds.Height - LanesTop))) * AudioEditorViewModel.MaxEnvelopeGain, 0, AudioEditorViewModel.MaxEnvelopeGain), 3);

    private int EnvelopeHit(Point p)
    {
        if (_editor is null)
        {
            return -1;
        }

        for (int i = 0; i < _editor.Envelope.Count; i++)
        {
            var point = _editor.Envelope[i];
            if (Math.Abs(Viewport.XOf(point.Frame) - p.X) <= PointGrab && Math.Abs(YOfGain(point.Gain) - p.Y) <= PointGrab)
            {
                return i;
            }
        }

        return -1;
    }

    private void DrawEnvelope(DrawingContext context, WaveformViewport vp, double w)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            for (double x = 0; x <= w; x += 3)
            {
                var p = new Point(x, YOfGain(_editor!.EnvelopeGainAt((int)vp.FrameAt(x))));
                if (x == 0)
                {
                    g.BeginFigure(p, false);
                }
                else
                {
                    g.LineTo(p);
                }
            }
        }

        context.DrawGeometry(null, EnvelopePen, geometry);
        foreach (var point in _editor!.Envelope)
        {
            double x = vp.XOf(point.Frame);
            if (x >= -PointGrab && x <= w + PointGrab)
            {
                context.DrawEllipse(EnvelopePoint, EnvelopePen, new Point(x, YOfGain(point.Gain)), 4, 4);
            }
        }

        var label = new FormattedText("envelope · 100 % at the middle line", System.Globalization.CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, Face, 10, Text);
        context.DrawText(label, new Point(w - label.Width - 6, YOfGain(1) - 14));
    }

    private void DrawSegments(DrawingContext context, WaveformViewport vp, double w, double h, double top)
    {
        foreach (var s in _editor!.Segments)
        {
            double a = vp.XOf(s.Start);
            double b = vp.XOf(s.End);
            if (b < 0 || a > w)
            {
                continue;
            }

            bool selected = ReferenceEquals(s, _editor.SelectedSegment);
            var rect = new Rect(Math.Max(0, a), RulerHeight, Math.Max(2, Math.Min(w, b) - Math.Max(0, a)), h - RulerHeight);
            context.FillRectangle(selected ? SegmentSelectedFill : SegmentFill, rect);
            context.FillRectangle(selected ? WaveSelected : Wave, new Rect(rect.X, RulerHeight, rect.Width, 2));
            if (s.IsLoop)
            {
                double ls = vp.XOf(s.LoopStartInSource);
                context.FillRectangle(LoopFill, new Rect(Math.Max(0, ls), top, Math.Max(1, Math.Min(w, b) - Math.Max(0, ls)), h - top));
                context.DrawLine(LoopPen, new Point(ls, RulerHeight), new Point(ls, h));
            }

            if (rect.Width > 24)
            {
                var label = new FormattedText((s.IsLoop ? "↻ " : string.Empty) + s.Name, System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, Face, 11, Text) { MaxTextWidth = Math.Max(1, rect.Width - 4), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
                context.DrawText(label, new Point(rect.X + 3, RulerHeight + 1));
            }
        }
    }

    private static void DrawRuler(DrawingContext context, WaveformViewport vp, double w, int rate)
    {
        context.FillRectangle(new SolidColorBrush(Color.Parse("#1C1F23")), new Rect(0, 0, w, RulerHeight));

        // A tick every 1, 2, 5, 10… units of time with at least ~70 pixels between labels.
        double secondsPerPixel = vp.FramesPerPixel / rate;
        double step = 0.001;
        foreach (double candidate in new[] { 0.001, 0.002, 0.005, 0.01, 0.02, 0.05, 0.1, 0.2, 0.5, 1, 2, 5, 10, 30, 60, 120, 300, 600, 1800, 3600 })
        {
            step = candidate;
            if (candidate / secondsPerPixel >= 70)
            {
                break;
            }
        }

        double first = Math.Floor((vp.StartFrame / rate) / step) * step;
        for (double t = first; t <= (vp.StartFrame + vp.VisibleFrames) / rate; t += step)
        {
            double x = vp.XOf(t * rate);
            if (x < 0)
            {
                continue;
            }

            context.DrawLine(Center, new Point(x, RulerHeight - 5), new Point(x, RulerHeight));
            string label = step >= 1 ? TimeSpan.FromSeconds(t).ToString(t >= 3600 ? @"h\:mm\:ss" : @"m\:ss") : $"{t:0.000}";
            var text = new FormattedText(label, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 10, Text);
            context.DrawText(text, new Point(x + 3, 2));
        }
    }
}
