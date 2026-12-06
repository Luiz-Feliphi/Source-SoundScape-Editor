using SoundscapeTool.App.Controls;

namespace SoundscapeTool.App.Tests;

public class WaveformViewportTests
{
    private static WaveformViewport Make(int frames = 1_000_000, double width = 1000)
    {
        var v = new WaveformViewport();
        v.Resize(width);
        v.SetTotal(frames);
        return v;
    }

    [Fact]
    public void A_new_sound_is_shown_whole()
    {
        var v = Make();
        Assert.Equal(1000, v.FramesPerPixel);
        Assert.Equal(0, v.StartFrame);
        Assert.Equal(1_000_000, v.EndFrame);
    }

    [Fact]
    public void Zooming_keeps_the_frame_under_the_pointer_in_place()
    {
        var v = Make();
        double before = v.FrameAt(250);
        v.ZoomAt(250, 0.5);
        Assert.Equal(500, v.FramesPerPixel);
        Assert.Equal(before, v.FrameAt(250), 6);

        v.ZoomAt(250, 0.1);
        Assert.Equal(before, v.FrameAt(250), 6);
    }

    [Fact]
    public void Zoom_is_limited_to_the_whole_sound_and_to_sixteen_pixels_per_sample()
    {
        var v = Make();
        v.ZoomAt(500, 10);
        Assert.Equal(1000, v.FramesPerPixel);
        for (int i = 0; i < 40; i++)
        {
            v.ZoomAt(500, 0.5);
        }

        Assert.Equal(WaveformViewport.MinFramesPerPixel, v.FramesPerPixel);
    }

    [Fact]
    public void Scrolling_moves_by_pixels_and_stops_at_both_ends()
    {
        var v = Make();
        v.ZoomAt(0, 0.1); // 100 frames per pixel, 100 000 visible
        v.ScrollPixels(300);
        Assert.Equal(30_000, v.StartFrame);
        v.ScrollPixels(-10_000);
        Assert.Equal(0, v.StartFrame);
        v.ScrollPixels(1_000_000);
        Assert.Equal(900_000, v.StartFrame);
        Assert.Equal(1_000_000, v.EndFrame);
    }

    [Fact]
    public void Showing_a_range_fits_it_with_a_margin()
    {
        var v = Make();
        v.Show(400_000, 500_000);
        Assert.True(v.StartFrame < 400_000 && v.EndFrame > 500_000);
        Assert.InRange(v.VisibleFrames, 100_000, 120_000);
        Assert.InRange(v.XOf(400_000), 10, 100);
    }

    [Fact]
    public void Resizing_a_fitted_view_keeps_it_fitted_and_a_zoomed_one_zoomed()
    {
        var v = Make();
        v.Resize(2000);
        Assert.Equal(500, v.FramesPerPixel);
        Assert.Equal(1_000_000, v.EndFrame);

        v.ZoomAt(0, 0.1);
        double fpp = v.FramesPerPixel;
        v.Resize(1000);
        Assert.Equal(fpp, v.FramesPerPixel);
    }

    [Fact]
    public void Revealing_a_frame_scrolls_only_when_it_is_out_of_view()
    {
        var v = Make();
        v.ZoomAt(0, 0.1);
        Assert.False(v.Reveal(50_000));
        Assert.Equal(0, v.StartFrame);
        Assert.True(v.Reveal(500_000));
        Assert.True(v.StartFrame <= 500_000 && v.EndFrame >= 500_000);
    }

    [Fact]
    public void A_short_sound_in_a_wide_view_is_not_stretched_past_its_end()
    {
        var v = Make(frames: 10, width: 1000);
        Assert.Equal(WaveformViewport.MinFramesPerPixel, v.FramesPerPixel);
        Assert.Equal(0, v.StartFrame);
    }
}
