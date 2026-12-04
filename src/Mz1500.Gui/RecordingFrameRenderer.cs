using System.Runtime.InteropServices;
using Mz1500.Core.Capture;
using Mz1500.Core.Machine;
using Mz1500.Core.Video;

namespace Mz1500.Gui;

/// <summary>
/// Renders the machine frame buffer into the BGRA frame streamed to ffmpeg.
/// With the CRT recording option the displayed screen style is applied — the
/// CRT Royale shader through an offscreen Skia render, or the Scale2x pass
/// for SmoothPixel — otherwise the plain palette frame is used. The result is
/// resampled to the configured recording resolution with nearest sampling.
/// Runs on the emulation thread; the CRT renderer is a dedicated instance
/// separate from the live display one, so the two never share GPU objects.
/// </summary>
public sealed class RecordingFrameRenderer : IDisposable
{
    private readonly int frameWidth;
    private readonly int frameHeight;
    private readonly bool useCrtFilter;
    private readonly ScreenFilterMode displayFilter;

    private readonly byte[] sourceBgra =
        new byte[HardwareConstants.ScreenWidth * HardwareConstants.ScreenHeight * 4];
    private readonly uint[] scale2xOutput = new uint[
        Scale2xFilter.GetOutputWidth(HardwareConstants.ScreenWidth) *
        Scale2xFilter.GetOutputHeight(HardwareConstants.ScreenHeight)];

    private CrtScreenRenderer? crtRenderer;
    private bool crtRendererUnavailable;

    /// <summary>
    /// Creates the renderer; <paramref name="useCrtFilter"/> enables capturing
    /// the displayed screen style, <paramref name="displayFilter"/> is the
    /// screen style selected at the moment the recording started.
    /// </summary>
    public RecordingFrameRenderer(bool useCrtFilter, ScreenFilterMode displayFilter, int frameWidth, int frameHeight)
    {
        this.useCrtFilter = useCrtFilter;
        this.displayFilter = displayFilter;
        this.frameWidth = frameWidth;
        this.frameHeight = frameHeight;
    }

    /// <summary>Width of the rendered recording frames in pixels.</summary>
    public int FrameWidth => frameWidth;

    /// <summary>Height of the rendered recording frames in pixels.</summary>
    public int FrameHeight => frameHeight;

    /// <summary>True when the CRT recording option is active and the display
    /// style is the CRT Royale shader (the recording renders it offscreen).</summary>
    public bool UsesCrtShader => useCrtFilter && displayFilter == ScreenFilterMode.CrtRoyale && EnsureCrtRenderer();

    /// <summary>Renders one frame into <paramref name="targetBgra"/>
    /// (recording resolution, BGRA, exactly <see cref="FrameWidth"/> ×
    /// <see cref="FrameHeight"/> × 4 bytes).</summary>
    public void Render(ReadOnlySpan<byte> colorNumbers, ReadOnlySpan<uint> palette, Span<byte> targetBgra)
    {
        if (useCrtFilter && displayFilter == ScreenFilterMode.CrtRoyale && EnsureCrtRenderer())
        {
            // the shader is rendered at the native 320x200 and upscaled: at
            // the recording resolution the CPU shader render costs up to
            // 60 ms/frame (400%), which would slow the whole emulation down
            // and desynchronize the recording
            crtRenderer!.UpdateFrame(colorNumbers, palette);
            if (crtRenderer.RenderInto(sourceBgra, 320, 200))
            {
                RecordingFrameConverter.NearestUpscale(
                    sourceBgra,
                    HardwareConstants.ScreenWidth, HardwareConstants.ScreenHeight,
                    targetBgra, frameWidth, frameHeight);
                return;
            }

            // the shader render failed (e.g. compile failure): fall through
            // to the plain frame so the recording keeps running
        }

        if (useCrtFilter && displayFilter == ScreenFilterMode.SmoothPixel)
        {
            // palette applied frame → Scale2x (640x400) → recording resolution
            RecordingFrameConverter.ConvertToBgra(colorNumbers, palette, sourceBgra);
            Scale2xFilter.Apply(
                MemoryMarshal.Cast<byte, uint>(sourceBgra), scale2xOutput,
                HardwareConstants.ScreenWidth, HardwareConstants.ScreenHeight);
            RecordingFrameConverter.NearestUpscale(
                MemoryMarshal.Cast<uint, byte>(scale2xOutput),
                Scale2xFilter.GetOutputWidth(HardwareConstants.ScreenWidth),
                Scale2xFilter.GetOutputHeight(HardwareConstants.ScreenHeight),
                targetBgra, frameWidth, frameHeight);
            return;
        }

        // plain frame (no filter or the CRT shader is unavailable)
        RecordingFrameConverter.ConvertToBgra(colorNumbers, palette, sourceBgra);
        RecordingFrameConverter.NearestUpscale(
            sourceBgra,
            HardwareConstants.ScreenWidth, HardwareConstants.ScreenHeight,
            targetBgra, frameWidth, frameHeight);
    }

    /// <summary>Creates the CRT shader renderer once; remembers a failure so a
    /// broken environment does not retry the shader compilation every frame.</summary>
    private bool EnsureCrtRenderer()
    {
        if (crtRenderer is not null)
        {
            return true;
        }

        if (crtRendererUnavailable)
        {
            return false;
        }

        try
        {
            crtRenderer = new CrtScreenRenderer();
            return true;
        }
        catch (Exception)
        {
            crtRendererUnavailable = true;
            return false;
        }
    }

    public void Dispose()
    {
        crtRenderer?.Dispose();
        crtRenderer = null;
    }
}
