using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using SoundscapeTool.Audio;
using SoundscapeTool.Audio.Editing;

namespace SoundscapeTool.App.Controls;

/// <summary>
/// A small, non-interactive waveform thumbnail for one segment's frame range, drawn from the editor's shared
/// <see cref="WaveformPeaks"/>: the track-lane look of Audacity's stacked clips, without a second interactive view.
/// </summary>
public sealed class SegmentWaveformControl : Control
{
    // Named "Sound", not "Clip": Avalonia's Visual already declares a Clip property (a render clip geometry).
    public static readonly StyledProperty<AudioClip?> SoundProperty = AvaloniaProperty.Register<SegmentWaveformControl, AudioClip?>(nameof(Sound));
    public static readonly StyledProperty<WaveformPeaks?> PeaksProperty = AvaloniaProperty.Register<SegmentWaveformControl, WaveformPeaks?>(nameof(Peaks));
    public static readonly StyledProperty<int> StartProperty = AvaloniaProperty.Register<SegmentWaveformControl, int>(nameof(Start));
    public static readonly StyledProperty<int> EndProperty = AvaloniaProperty.Register<SegmentWaveformControl, int>(nameof(End));
    public static readonly StyledProperty<int> LoopStartProperty = AvaloniaProperty.Register<SegmentWaveformControl, int>(nameof(LoopStart), -1);

    private static readonly IBrush WaveBrush = new SolidColorBrush(Color.Parse("#5FB3C4"));
    private static readonly Pen CenterPen = new(new SolidColorBrush(Color.Parse("#2E333B")), 1);
    private static readonly Pen LoopPen = new(new SolidColorBrush(Color.Parse("#58AE5C")), 1.5, new DashStyle(new[] { 3.0, 2.0 }, 0));

    static SegmentWaveformControl()
    {
        AffectsRender<SegmentWaveformControl>(SoundProperty, PeaksProperty, StartProperty, EndProperty, LoopStartProperty);
    }

    public SegmentWaveformControl() => ClipToBounds = true;

    public AudioClip? Sound
    {
        get => GetValue(SoundProperty);
        set => SetValue(SoundProperty, value);
    }

    public WaveformPeaks? Peaks
    {
        get => GetValue(PeaksProperty);
        set => SetValue(PeaksProperty, value);
    }

    public int Start
    {
        get => GetValue(StartProperty);
        set => SetValue(StartProperty, value);
    }

    public int End
    {
        get => GetValue(EndProperty);
        set => SetValue(EndProperty, value);
    }

    /// <summary>Where the loop starts, relative to <see cref="Start"/>; -1 draws no loop marker.</summary>
    public int LoopStart
    {
        get => GetValue(LoopStartProperty);
        set => SetValue(LoopStartProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        double w = Bounds.Width;
        double h = Bounds.Height;
        if (Sound is not { } clip || Peaks is not { } peaks || End <= Start || w < 1)
        {
            return;
        }

        int channels = clip.Channels;
        double laneHeight = h / channels;
        int columns = Math.Max(1, (int)Math.Ceiling(w));
        double framesPerColumn = Math.Max(1.0 / 16, (End - Start) / (double)columns);
        var min = new float[columns];
        var max = new float[columns];
        for (int c = 0; c < channels; c++)
        {
            double mid = laneHeight * (c + 0.5);
            double half = laneHeight * 0.46;
            context.DrawLine(CenterPen, new Point(0, mid), new Point(w, mid));
            peaks.Fill(c, Start, framesPerColumn, min, max, columns);
            for (int x = 0; x < columns; x++)
            {
                double y1 = mid - (Math.Clamp(max[x], -1, 1) * half);
                double y2 = mid - (Math.Clamp(min[x], -1, 1) * half);
                if (y2 - y1 < 1)
                {
                    y2 = y1 + 1;
                }

                context.FillRectangle(WaveBrush, new Rect(x, y1, 1, y2 - y1));
            }
        }

        if (LoopStart >= 0)
        {
            double x = (LoopStart / (double)(End - Start)) * w;
            context.DrawLine(LoopPen, new Point(x, 0), new Point(x, h));
        }
    }
}
