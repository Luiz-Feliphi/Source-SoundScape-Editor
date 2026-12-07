namespace SoundscapeTool.App.Controls;

/// <summary>
/// The part of a long sound a waveform view shows: where it starts, how many frames each pixel stands for, and how
/// that changes when the user scrolls or zooms. Kept apart from the control so it can be tested.
/// </summary>
public sealed class WaveformViewport
{
    /// <summary>Zooming in stops at 1/16 frame per pixel: sixteen pixels per sample.</summary>
    public const double MinFramesPerPixel = 1.0 / 16;

    public int TotalFrames { get; private set; }

    public double WidthPixels { get; private set; } = 1;

    public double StartFrame { get; private set; }

    public double FramesPerPixel { get; private set; } = 1;

    public double VisibleFrames => FramesPerPixel * WidthPixels;

    public double EndFrame => Math.Min(TotalFrames, StartFrame + VisibleFrames);

    public double MaxFramesPerPixel => Math.Max(MinFramesPerPixel, TotalFrames / Math.Max(1.0, WidthPixels));

    public double FrameAt(double x) => StartFrame + (x * FramesPerPixel);

    public double XOf(double frame) => (frame - StartFrame) / FramesPerPixel;

    /// <summary>A new sound is shown in full.</summary>
    public void SetTotal(int totalFrames)
    {
        TotalFrames = Math.Max(0, totalFrames);
        FitAll();
    }

    /// <summary>The sound changed length after an edit: keep the zoom and position where possible.</summary>
    public void UpdateTotal(int totalFrames)
    {
        bool wasFit = FramesPerPixel >= MaxFramesPerPixel - 1e-9;
        TotalFrames = Math.Max(0, totalFrames);
        if (wasFit)
        {
            FitAll();
        }
        else
        {
            Clamp();
        }
    }

    public void Resize(double widthPixels)
    {
        bool wasFit = FramesPerPixel >= MaxFramesPerPixel - 1e-9;
        WidthPixels = Math.Max(1, widthPixels);
        if (wasFit)
        {
            FitAll();
        }
        else
        {
            Clamp();
        }
    }

    public void FitAll()
    {
        FramesPerPixel = MaxFramesPerPixel;
        StartFrame = 0;
    }

    /// <summary>Zooms by <paramref name="factor"/> (below 1 zooms in) keeping the frame under <paramref name="pixel"/> where it is.</summary>
    public void ZoomAt(double pixel, double factor)
    {
        double anchor = FrameAt(pixel);
        FramesPerPixel *= factor;
        FramesPerPixel = Math.Clamp(FramesPerPixel, MinFramesPerPixel, MaxFramesPerPixel);
        StartFrame = anchor - (pixel * FramesPerPixel);
        Clamp();
    }

    public void ScrollPixels(double pixels)
    {
        StartFrame += pixels * FramesPerPixel;
        Clamp();
    }

    public void ScrollTo(double startFrame)
    {
        StartFrame = startFrame;
        Clamp();
    }

    /// <summary>Fits the range in the view with a margin on each side.</summary>
    public void Show(double startFrame, double endFrame)
    {
        double length = Math.Max(1, endFrame - startFrame);
        double margin = length * 0.05;
        FramesPerPixel = Math.Clamp((length + (2 * margin)) / WidthPixels, MinFramesPerPixel, MaxFramesPerPixel);
        StartFrame = startFrame - margin;
        Clamp();
    }

    /// <summary>Scrolls just enough to bring a frame into view (follows the playhead).</summary>
    public bool Reveal(double frame)
    {
        if (frame >= StartFrame && frame <= StartFrame + VisibleFrames)
        {
            return false;
        }

        ScrollTo(frame - (VisibleFrames * 0.1));
        return true;
    }

    private void Clamp()
    {
        FramesPerPixel = Math.Clamp(FramesPerPixel, MinFramesPerPixel, MaxFramesPerPixel);
        double maxStart = Math.Max(0, TotalFrames - VisibleFrames);
        StartFrame = Math.Clamp(StartFrame, 0, maxStart);
    }
}
