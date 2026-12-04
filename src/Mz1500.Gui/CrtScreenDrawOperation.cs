using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace Mz1500.Gui;

/// <summary>
/// Custom draw operation that hands the Avalonia render pass over to Skia, so
/// the CRT Royale shader of the renderer can draw onto the compositor canvas.
/// The leased SkCanvas already carries the DPI scale transform of the render
/// session (it works in DIP coordinates), so the DIP bounds are passed as-is:
/// multiplying them by the render scaling here would scale the image twice.
/// </summary>
internal sealed class CrtScreenDrawOperation(Rect bounds, CrtScreenRenderer renderer) : ICustomDrawOperation
{
    public Rect Bounds { get; } = bounds;

    public bool HitTest(Point p) => true;

    // every operation is a one-shot instance per render pass: no equality
    // comparison, and the owned resources live in the renderer
    public bool Equals(ICustomDrawOperation? other) => false;

    public void Dispose()
    {
    }

    public void Render(ImmediateDrawingContext context)
    {
        if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature leaseFeature)
        {
            return;
        }

        using var lease = leaseFeature.Lease();
        var rect = new SKRect((float)Bounds.X, (float)Bounds.Y, (float)Bounds.Right, (float)Bounds.Bottom);
        renderer.Draw(lease.SkCanvas, rect);
    }
}
