using System.IO;
using System.Runtime.InteropServices;
using Mz1500.Core.Machine;
using Mz1500.Core.Video;
using SkiaSharp;

namespace Mz1500.Gui;

/// <summary>
/// GPU rendering of the CRT Royale screen style: the 320x200 frame is kept in
/// a Skia bitmap and composed with phosphor glow (a pre-blurred copy), 200
/// scanlines with a brightness dependent beam width, an aperture grille mask
/// and a vignette through an SkSL runtime effect shader. The shader is drawn
/// on the Avalonia Skia canvas obtained through the render lease.
/// </summary>
public sealed class CrtScreenRenderer : IDisposable
{
    private const int SourceWidth = HardwareConstants.ScreenWidth;
    private const int SourceHeight = HardwareConstants.ScreenHeight;

    private const float BlurRadius = 2.5f;

    /// <summary>
    /// SkSL fragment shader (Skia runtime effect) composing the CRT look:
    /// 1. additive phosphor glow from the blurred frame copy,
    /// 2. 200-line scanlines, bright pixels keep a thinner gap (beam width),
    /// 3. aperture grille RGB stripe mask over the device pixels,
    /// 4. vignette falloff without barrel distortion (flat screen),
    /// 5. overall brightness compensation.
    /// </summary>
    private const string ShaderSource = """
        uniform shader baseTexture; // 320x200 frame (nearest sampling)
        uniform shader blurTexture; // blurred copy of the frame for the glow
        uniform float2 rectOffset;  // top-left of the draw rectangle in canvas (DIP) coordinates
        uniform float2 rectSize;    // size of the draw rectangle in DIP
        uniform float2 sourceSize;  // source resolution (320, 200)

        half4 main(float2 fragCoord)
        {
            // fragCoord spans the whole canvas: shift it into the draw rectangle
            // before normalizing, otherwise the texture is sampled offset by the
            // letterbox margins (content shifted up-left, clamped at bottom-right)
            float2 uv = (fragCoord - rectOffset) / rectSize;
            float2 texCoord = uv * sourceSize;
            half4 baseColor = baseTexture.eval(texCoord);
            half4 glowColor = blurTexture.eval(texCoord);

            // phosphor glow: add 25% of the blurred image
            half3 color = baseColor.rgb + glowColor.rgb * 0.25;

            // scanlines: the brighter the pixel, the thinner the dark gap
            float lum = dot(baseColor.rgb, half3(0.299, 0.587, 0.114));
            float scanlineWave = sin(uv.y * sourceSize.y * 3.14159265 * 2.0);
            float scanlineIntensity = mix(0.25, 0.10, lum);
            float scanline = 1.0 - scanlineIntensity * (0.5 - 0.5 * scanlineWave);
            color *= scanline;

            // aperture grille: subtle RGB stripes with a 3 device pixel period
            float maskX = mod(fragCoord.x, 3.0);
            half3 mask = half3(1.0);
            if (maskX < 1.0)      mask = half3(1.12, 0.94, 0.94);
            else if (maskX < 2.0) mask = half3(0.94, 1.12, 0.94);
            else                  mask = half3(0.94, 0.94, 1.12);
            color *= mask;

            // vignette: slight falloff towards the edges, no distortion
            float2 vUv = uv * (1.0 - uv.yx);
            float vignette = pow(vUv.x * vUv.y * 15.0, 0.10);
            color *= clamp(vignette, 0.0, 1.0);

            // lift the brightness lost to scanlines and mask a bit again
            color *= 1.15;

            return half4(clamp(color, 0.0, 1.0), 1.0);
        }
        """;

    private readonly SKBitmap frameBitmap = new(new SKImageInfo(SourceWidth, SourceHeight, SKColorType.Bgra8888, SKAlphaType.Opaque));
    private readonly SKSurface blurSurface = SKSurface.Create(new SKImageInfo(SourceWidth, SourceHeight, SKColorType.Bgra8888, SKAlphaType.Opaque));
    private readonly SKPaint blurPaint = new() { ImageFilter = SKImageFilter.CreateBlur(BlurRadius, BlurRadius) };
    private readonly SKRuntimeEffect? effect;

    // fresh SKImage wrappers are created for every frame: reusing a wrapper
    // would let the GPU keep a texture of the old pixels, and the previous
    // frame images are released one frame later so in-flight GPU commands
    // cannot touch disposed memory
    private SKImage? baseImage;
    private SKImage? baseImageOld;
    private SKImage? blurImage;
    private SKImage? blurImageOld;

    // offscreen surface reused by the video recording render (RenderInto)
    private SKSurface? renderSurface;
    private int renderSurfaceWidth;
    private int renderSurfaceHeight;

    /// <exception cref="InvalidOperationException">The shader failed to compile;
    /// callers fall back to the unfiltered rendering.</exception>
    public CrtScreenRenderer()
    {
        effect = SKRuntimeEffect.CreateShader(ShaderSource, out var errors);
        if (effect is null)
        {
            throw new InvalidOperationException($"CRT shader compile failed: {errors}");
        }
    }

    /// <summary>Writes a new emulator frame (color numbers + display palette)
    /// into the frame and blur bitmaps.</summary>
    public void UpdateFrame(ReadOnlySpan<byte> frame, ReadOnlySpan<uint> palette)
    {
        var pixels = MemoryMarshal.Cast<byte, uint>(frameBitmap.PeekPixels().GetPixelSpan());
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = palette[frame[i] & 7];
        }

        baseImageOld?.Dispose();
        baseImageOld = baseImage;
        baseImage = SKImage.FromPixels(frameBitmap.Info, frameBitmap.GetPixels());

        blurImageOld?.Dispose();
        blurImageOld = blurImage;

        blurSurface.Canvas.Clear();
        blurSurface.Canvas.DrawImage(baseImage, 0, 0, blurPaint);
        blurImage = blurSurface.Snapshot();
    }

    /// <summary>Draws the shader composed screen into the given rectangle of
    /// the Skia canvas. The canvas works in DIP coordinates (the render session
    /// applies the DPI scale transform), so the rectangle is the DIP bounds and
    /// the aperture grille stripes run in DIP pixel periods.</summary>
    public void Draw(SKCanvas canvas, SKRect rect)
    {
        if (effect is null || baseImage is null || blurImage is null)
        {
            return;
        }

        var uniforms = new SKRuntimeEffectUniforms(effect)
        {
            ["rectOffset"] = new[] { rect.Left, rect.Top },
            ["rectSize"] = new[] { rect.Width, rect.Height },
            ["sourceSize"] = new[] { (float)SourceWidth, (float)SourceHeight },
        };
        var children = new SKRuntimeEffectChildren(effect)
        {
            ["baseTexture"] = SKShader.CreateImage(baseImage, SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, new SKSamplingOptions(SKFilterMode.Nearest)),
            ["blurTexture"] = SKShader.CreateImage(blurImage, SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, new SKSamplingOptions(SKFilterMode.Linear)),
        };

        using var shader = effect.ToShader(uniforms, children);
        using var paint = new SKPaint { Shader = shader };
        canvas.DrawRect(rect, paint);
    }

    /// <summary>Saves the currently displayed frame (the raw image, without
    /// the CRT effects) as PNG.</summary>
    public void SaveFrame(Stream stream)
    {
        using var image = SKImage.FromPixels(frameBitmap.Info, frameBitmap.GetPixels());
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        data.SaveTo(stream);
    }

    /// <summary>
    /// Renders the composed CRT screen (shader applied) into a BGRA pixel
    /// buffer of the given size, using an offscreen CPU rasterization. Used
    /// by the video recording to capture the displayed screen style; must
    /// not run on the same renderer instance as the live display. The
    /// surface is cached and reused between frames of the same size.
    /// </summary>
    /// <returns>False when the shader is not available (e.g. compile failure).</returns>
    public bool RenderInto(Span<byte> bgraTarget, int width, int height)
    {
        if (effect is null || baseImage is null || blurImage is null)
        {
            return false;
        }

        if (renderSurface is null || renderSurfaceWidth != width || renderSurfaceHeight != height)
        {
            renderSurface?.Dispose();
            renderSurface = SKSurface.Create(
                new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
            renderSurfaceWidth = width;
            renderSurfaceHeight = height;
        }

        if (renderSurface is null)
        {
            return false;
        }

        renderSurface.Canvas.Clear(SKColors.Black);
        Draw(renderSurface.Canvas, new SKRect(0, 0, width, height));
        renderSurface.Flush();

        var pixels = renderSurface.PeekPixels();
        if (pixels is null || pixels.Info.BytesSize != bgraTarget.Length)
        {
            return false;
        }

        pixels.GetPixelSpan().CopyTo(bgraTarget);
        return true;
    }

    public void Dispose()
    {
        baseImageOld?.Dispose();
        baseImage?.Dispose();
        blurImageOld?.Dispose();
        blurImage?.Dispose();
        renderSurface?.Dispose();
        blurPaint.Dispose();
        blurSurface.Dispose();
        frameBitmap.Dispose();
        effect?.Dispose();
    }
}

