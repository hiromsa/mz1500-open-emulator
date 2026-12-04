using System.Runtime.InteropServices;
using SkiaSharp;

namespace Mz1500.Gui;

/// <summary>
/// Copies a BGRA32 image to the Windows clipboard in both PNG and CF_DIB
/// formats so browsers (e.g. X.com), Discord, Paint and other desktop apps can
/// paste it directly with Ctrl+V.
/// </summary>
public static class ClipboardImageHelper
{
    private const uint CfDib = 8;
    private const uint GmemMoveable = 0x0002;
    private const int BitmapInfoHeaderSize = 40;

    /// <summary>
    /// Places the given BGRA8888 pixel buffer on the system clipboard.
    /// Returns false if no frame is available or the clipboard could not be opened.
    /// </summary>
    public static bool TrySetImage(ReadOnlySpan<byte> bgraPixels, int width, int height)
    {
        if (width <= 0 || height <= 0 || bgraPixels.Length != width * height * 4)
        {
            return false;
        }

        var dib = BuildBottomUpDib(bgraPixels, width, height);
        var png = EncodePng(bgraPixels, width, height);

        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    if (!EmptyClipboard())
                    {
                        return false;
                    }

                    var dibOk = SetClipboardBytes(CfDib, dib);
                    var pngFormat = png is not null ? RegisterClipboardFormatW("PNG") : 0;
                    if (pngFormat != 0 && png is not null)
                    {
                        SetClipboardBytes(pngFormat, png);
                    }

                    return dibOk;
                }
                finally
                {
                    CloseClipboard();
                }
            }

            Thread.Sleep(10);
        }

        return false;
    }

    /// <summary>
    /// Builds a 32-bpp bottom-up Windows DIB (BITMAPINFOHEADER + pixels) so
    /// every Win32 consumer (including Paint and Chromium) reads it cleanly.
    /// </summary>
    public static byte[] BuildBottomUpDib(ReadOnlySpan<byte> bgraPixels, int width, int height)
    {
        var stride = width * 4;
        var imageSize = stride * height;
        var dib = new byte[BitmapInfoHeaderSize + imageSize];

        // BITMAPINFOHEADER (40 bytes, little-endian)
        BitConverter.TryWriteBytes(dib.AsSpan(0, 4), BitmapInfoHeaderSize); // biSize
        BitConverter.TryWriteBytes(dib.AsSpan(4, 4), width);                // biWidth
        BitConverter.TryWriteBytes(dib.AsSpan(8, 4), height);               // biHeight (>0 = bottom-up)
        BitConverter.TryWriteBytes(dib.AsSpan(12, 2), (ushort)1);           // biPlanes
        BitConverter.TryWriteBytes(dib.AsSpan(14, 2), (ushort)32);          // biBitCount
        BitConverter.TryWriteBytes(dib.AsSpan(16, 4), 0);                   // biCompression (BI_RGB)
        BitConverter.TryWriteBytes(dib.AsSpan(20, 4), imageSize);           // biSizeImage

        for (var y = 0; y < height; y++)
        {
            var srcRow = (height - 1 - y) * stride;
            var dstRow = BitmapInfoHeaderSize + y * stride;
            bgraPixels.Slice(srcRow, stride).CopyTo(dib.AsSpan(dstRow, stride));
        }

        return dib;
    }

    private static byte[]? EncodePng(ReadOnlySpan<byte> bgraPixels, int width, int height)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var image = SKImage.FromPixelCopy(info, bgraPixels);
        if (image is null)
        {
            return null;
        }

        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data?.ToArray();
    }

    private static bool SetClipboardBytes(uint format, byte[] data)
    {
        var hGlobal = GlobalAlloc(GmemMoveable, (UIntPtr)data.Length);
        if (hGlobal == IntPtr.Zero)
        {
            return false;
        }

        var locked = GlobalLock(hGlobal);
        if (locked == IntPtr.Zero)
        {
            GlobalFree(hGlobal);
            return false;
        }

        try
        {
            Marshal.Copy(data, 0, locked, data.Length);
        }
        finally
        {
            GlobalUnlock(hGlobal);
        }

        if (SetClipboardData(format, hGlobal) == IntPtr.Zero)
        {
            GlobalFree(hGlobal);
            return false;
        }

        // Clipboard now owns hGlobal; do not free it here.
        return true;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterClipboardFormatW(string lpszFormat);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);
}
