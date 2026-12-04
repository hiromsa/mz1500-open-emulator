using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Mz1500.Core.Machine;
using Mz1500.Core.Video;

namespace Mz1500.Gui;

/// <summary>How the 320x200 screen is mapped onto the control area.</summary>
public enum ScreenAspectMode
{
    /// <summary>Square pixels (320:200 = 16:10), letterboxed inside the control.</summary>
    SquarePixels,

    /// <summary>Stretched to a 4:3 area like the real CRT (wider pixels).</summary>
    Crt43,

    /// <summary>Stretched to fill the control, ignoring the aspect ratio.</summary>
    Free,
}

/// <summary>
/// Displays the emulator screen: the 320x200 color-number frame buffer is
/// expanded with nearest-neighbor sampling into a WriteableBitmap sized in
/// device pixels, so the image stays pixel sharp ("dot by dot") at any scale,
/// aspect mode and DPI. The bitmap is drawn explicitly on every Render pass
/// because the compositor does not pick up WriteableBitmap changes reliably.
/// Depending on the filter mode the expansion runs through a Scale2x (EPX)
/// pass (SmoothPixel) or the frame is drawn with the CRT Royale GPU shader
/// (CrtRoyale) instead of the WriteableBitmap.
/// </summary>
public sealed class ScreenControl : Control
{
    private WriteableBitmap? bitmap;
    private byte[] pixelBuffer = [];
    private int[] xMap = [];
    private int[] yMap = [];
    private int renderWidth;
    private int renderHeight;
    private double renderScale = 1.0;
    private byte[]? lastFrame;
    private uint[]? lastPalette;
    private ScreenAspectMode aspectMode = ScreenAspectMode.SquarePixels;
    private bool snapToIntegerScale;

    // source composition: palette applied color buffer and its Scale2x copy
    private readonly uint[] composedSource = new uint[HardwareConstants.ScreenWidth * HardwareConstants.ScreenHeight];
    private readonly uint[] scaledSource = new uint[Scale2xFilter.GetOutputWidth(HardwareConstants.ScreenWidth) * Scale2xFilter.GetOutputHeight(HardwareConstants.ScreenHeight)];

    // source dimensions the nearest neighbor maps were built for (they differ
    // between None and SmoothPixel even when the bitmap size is unchanged)
    private int mapSourceWidth;
    private int mapSourceHeight;

    private ScreenFilterMode filterMode = ScreenFilterMode.None;
    private CrtScreenRenderer? crtRenderer;
    private CrtScreenRenderer? offscreenCrtRenderer;
    private bool crtRendererUnavailable;
    private TopLevel? attachedTopLevel;
    private static readonly IBrush crtClearBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Colors.Black);

    /// <summary>Aspect mapping of the screen onto the control area.</summary>
    public ScreenAspectMode AspectMode
    {
        get => aspectMode;
        set
        {
            aspectMode = value;
            Repaint();
        }
    }

    /// <summary>Snaps the scale to whole multiples in square pixel mode.</summary>
    public bool SnapToIntegerScale
    {
        get => snapToIntegerScale;
        set
        {
            snapToIntegerScale = value;
            Repaint();
        }
    }

    /// <summary>Screen rendering style; a CRT shader that cannot be compiled
    /// (unsupported GPU / software rendering) falls back to None.</summary>
    public ScreenFilterMode FilterMode
    {
        get => filterMode;
        set
        {
            var mode = value;
            if (mode == ScreenFilterMode.CrtRoyale && !EnsureCrtRenderer())
            {
                mode = ScreenFilterMode.None;
            }

            filterMode = mode;
            Repaint();
        }
    }

    /// <summary>True when the CRT Royale shader was requested but could not be
    /// created on this system (the filter silently fell back to None).</summary>
    public bool CrtRoyaleUnavailable => crtRendererUnavailable;

    /// <summary>Current vertical scale in percent (render height / 200).</summary>
    public double EffectiveScalePercent => renderHeight * 100.0 / HardwareConstants.ScreenHeight;

    public ScreenControl()
    {
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.None);
        SizeChanged += (_, _) => Repaint();
        AttachedToVisualTree += OnAttachedToVisualTree;
        DetachedFromVisualTree += OnDetachedFromVisualTree;
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (attachedTopLevel is not null)
        {
            attachedTopLevel.ScalingChanged -= OnTopLevelScalingChanged;
        }

        attachedTopLevel = TopLevel.GetTopLevel(this);
        if (attachedTopLevel is not null)
        {
            attachedTopLevel.ScalingChanged += OnTopLevelScalingChanged;
        }

        Repaint();
    }

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (attachedTopLevel is not null)
        {
            attachedTopLevel.ScalingChanged -= OnTopLevelScalingChanged;
            attachedTopLevel = null;
        }
    }

    private void OnTopLevelScalingChanged(object? sender, EventArgs e) => Repaint();

    /// <summary>
    /// Renders a frame: the color number buffer (320x200) is mapped through the
    /// 0xAARRGGBB palette into the bitmap at the current device pixel size.
    /// </summary>
    public void Present(byte[] frame, uint[] palette)
    {
        lastFrame = frame;
        lastPalette = palette;
        Repaint();
    }

    /// <summary>Saves the currently displayed frame as PNG. In CRT Royale mode
    /// this saves the raw frame image (without the CRT effects).</summary>
    public void SaveFrame(Stream stream)
    {
        if (filterMode == ScreenFilterMode.CrtRoyale && crtRenderer is not null)
        {
            crtRenderer.SaveFrame(stream);
            return;
        }

        bitmap?.Save(stream, PngBitmapEncoderOptions.Default);
    }

    /// <summary>
    /// Captures the currently displayed frame as a BGRA8888 pixel buffer at
    /// the current render size, including active screen effects (SmoothPixel
    /// or CRT Royale shader).
    /// </summary>
    public bool TryCaptureRenderedFrame(out byte[] bgraPixels, out int width, out int height)
    {
        width = renderWidth;
        height = renderHeight;
        if (lastFrame is null || lastPalette is null || width <= 0 || height <= 0)
        {
            bgraPixels = [];
            return false;
        }

        var byteCount = width * height * 4;
        if (filterMode == ScreenFilterMode.CrtRoyale)
        {
            bgraPixels = new byte[byteCount];
            offscreenCrtRenderer ??= new CrtScreenRenderer();
            offscreenCrtRenderer.UpdateFrame(lastFrame, lastPalette);
            if (offscreenCrtRenderer.RenderInto(bgraPixels, width, height))
            {
                return true;
            }

            // Fall back to unshaded composition if offscreen shader render fails
            bgraPixels = [];
            return false;
        }

        if (pixelBuffer.Length < byteCount)
        {
            bgraPixels = [];
            return false;
        }

        bgraPixels = pixelBuffer.AsSpan(0, byteCount).ToArray();
        return true;
    }

    /// <summary>Creates the CRT shader renderer once; remembers a failure so a
    /// broken GPU environment does not retry the shader compilation every frame.</summary>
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

    private void Repaint()
    {
        if (lastFrame is null || lastPalette is null || Bounds.Width < 1 || Bounds.Height < 1)
        {
            return;
        }

        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        if (!TryComputeRenderSize(scale, out var width, out var height))
        {
            return;
        }

        var scaleChanged = scale != renderScale;
        renderWidth = width;
        renderHeight = height;
        renderScale = scale;

        if (filterMode == ScreenFilterMode.CrtRoyale)
        {
            crtRenderer?.UpdateFrame(lastFrame, lastPalette);
            InvalidateVisual();
            return;
        }

        // compose the palette applied source, run through Scale2x for SmoothPixel
        var sourceWidth = HardwareConstants.ScreenWidth;
        var sourceHeight = HardwareConstants.ScreenHeight;
        ComposeSource();
        if (filterMode == ScreenFilterMode.SmoothPixel)
        {
            Scale2xFilter.Apply(composedSource, scaledSource, sourceWidth, sourceHeight);
            sourceWidth = Scale2xFilter.GetOutputWidth(sourceWidth);
            sourceHeight = Scale2xFilter.GetOutputHeight(sourceHeight);
        }

        if (bitmap is null || width != bitmap.PixelSize.Width || height != bitmap.PixelSize.Height
            || scaleChanged || sourceWidth != mapSourceWidth || sourceHeight != mapSourceHeight)
        {
            mapSourceWidth = sourceWidth;
            mapSourceHeight = sourceHeight;
            bitmap?.Dispose();
            bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96));
            pixelBuffer = new byte[width * height * 4];
            xMap = new int[width];
            yMap = new int[height];
            for (var dx = 0; dx < width; dx++)
            {
                xMap[dx] = (int)((uint)dx * sourceWidth / width);
            }

            for (var dy = 0; dy < height; dy++)
            {
                yMap[dy] = (int)((uint)dy * sourceHeight / height);
            }
        }

        ExpandFrame(sourceWidth);

        using (var locked = bitmap.Lock())
        {
            Marshal.Copy(pixelBuffer, 0, locked.Address, pixelBuffer.Length);
        }

        // writing the bitmap memory alone does not invalidate the visual:
        // explicitly request a redraw, otherwise the frame shown lags behind
        InvalidateVisual();
    }

    /// <summary>Applies the display palette to the 320x200 color number frame.</summary>
    private void ComposeSource()
    {
        var frame = lastFrame!;
        var palette = lastPalette!;
        for (var i = 0; i < composedSource.Length; i++)
        {
            composedSource[i] = palette[frame[i] & 7];
        }
    }

    /// <summary>Nearest-neighbor expansion of the composed source into the
    /// pixel buffer (the source is 640x400 in SmoothPixel mode).</summary>
    private void ExpandFrame(int sourceWidth)
    {
        // the 0xAARRGGBB palette entries match the little-endian Bgra8888
        // bitmap layout, so pixels copy as plain uint values
        var pixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(pixelBuffer);
        var source = filterMode == ScreenFilterMode.SmoothPixel ? scaledSource : composedSource;
        for (var dy = 0; dy < renderHeight; dy++)
        {
            var sourceRow = yMap[dy] * sourceWidth;
            var targetRow = dy * renderWidth;
            for (var dx = 0; dx < renderWidth; dx++)
            {
                pixels[targetRow + dx] = source[sourceRow + xMap[dx]];
            }
        }
    }

    /// <summary>
    /// Computes the bitmap size in device pixels for the current control size,
    /// aspect mode and snap setting.
    /// </summary>
    private bool TryComputeRenderSize(double scale, out int width, out int height)
    {
        var controlWidth = Bounds.Width * scale;
        var controlHeight = Bounds.Height * scale;
        double w;
        double h;
        switch (AspectMode)
        {
            case ScreenAspectMode.SquarePixels:
                var s = Math.Min(
                    controlWidth / HardwareConstants.ScreenWidth,
                    controlHeight / HardwareConstants.ScreenHeight);
                if (SnapToIntegerScale)
                {
                    s = Math.Max(1.0, Math.Floor(s));
                }

                w = HardwareConstants.ScreenWidth * s;
                h = HardwareConstants.ScreenHeight * s;
                break;

            case ScreenAspectMode.Crt43:
                // largest 4:3 box inside the control; 320x200 fills it completely
                if (controlWidth / controlHeight > 4.0 / 3.0)
                {
                    h = controlHeight;
                    w = h * 4.0 / 3.0;
                }
                else
                {
                    w = controlWidth;
                    h = w * 3.0 / 4.0;
                }

                break;

            default:
                w = controlWidth;
                h = controlHeight;
                break;
        }

        width = (int)Math.Round(w);
        height = (int)Math.Round(h);
        return width >= 1 && height >= 1;
    }

    public override void Render(Avalonia.Media.DrawingContext context)
    {
        if (filterMode == ScreenFilterMode.CrtRoyale)
        {
            // clear the whole control area first: after a window resize only
            // the new shader rectangle would be redrawn and stale frames could
            // remain outside it (the compositor repaints the custom operation
            // bounds only)
            context.FillRectangle(crtClearBrush, new Rect(0, 0, Bounds.Width, Bounds.Height));

            // the CRT shader draws directly on the compositor canvas
            if (crtRenderer is not null && renderWidth >= 1)
            {
                var w = renderWidth / renderScale;
                var h = renderHeight / renderScale;
                var x = Math.Floor((Bounds.Width * renderScale - renderWidth) / 2.0) / renderScale;
                var y = Math.Floor((Bounds.Height * renderScale - renderHeight) / 2.0) / renderScale;
                var bounds = new Rect(x, y, w, h);
                context.Custom(new CrtScreenDrawOperation(bounds, crtRenderer));
            }

            return;
        }

        if (bitmap is null)
        {
            return;
        }

        // draw at the exact device pixel size: the bitmap is stored at 96 DPI,
        // so its DIP size is the pixel size divided by the render scaling
        var bw = bitmap.PixelSize.Width / renderScale;
        var bh = bitmap.PixelSize.Height / renderScale;
        var bx = Math.Floor((Bounds.Width * renderScale - bitmap.PixelSize.Width) / 2.0) / renderScale;
        var by = Math.Floor((Bounds.Height * renderScale - bitmap.PixelSize.Height) / 2.0) / renderScale;
        context.DrawImage(bitmap, new Rect(bx, by, bw, bh));
    }
}
