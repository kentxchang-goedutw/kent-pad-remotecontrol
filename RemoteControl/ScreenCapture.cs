using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace RemoteControl;

/// <summary>擷取主螢幕,只把有變動的橫向區段編成 JPEG。</summary>
sealed unsafe class ScreenCapture : IDisposable
{
    const long JpegQuality = 75;

    static readonly ImageCodecInfo JpegCodec =
        ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);

    readonly EncoderParameters _encoderParams = new(1);
    nint _dc, _dib, _oldObject;
    byte* _pixels;
    byte[] _previous = [];
    int _width, _height;
    bool _sendAll;

    public ScreenCapture() => _encoderParams.Param[0] = new EncoderParameter(Encoder.Quality, JpegQuality);

    /// <returns>false 表示目前無法擷取(例如鎖定畫面)。frame 為 null 表示畫面沒有變動。</returns>
    public bool TryGrab(out byte[]? frame)
    {
        frame = null;
        nint screen = GetDC(0);
        try
        {
            int width = GetSystemMetrics(0), height = GetSystemMetrics(1);
            if (width != _width || height != _height) Allocate(screen, width, height);
            if (!BitBlt(_dc, 0, 0, width, height, screen, 0, 0, SRCCOPY))
            {
                _sendAll = true;
                return false;
            }
        }
        finally { ReleaseDC(0, screen); }
        GdiFlush();

        int stride = _width * 4, top = 0, bottom = _height - 1;
        if (!_sendAll)
        {
            while (top < _height && RowUnchanged(top, stride)) top++;
            if (top == _height) return true;
            while (RowUnchanged(bottom, stride)) bottom--;
            top &= ~15; // 對齊 JPEG 區塊,避免接縫
        }
        _sendAll = false;

        int rows = bottom - top + 1;
        new Span<byte>(_pixels + (long)top * stride, rows * stride).CopyTo(_previous.AsSpan(top * stride));
        frame = Encode(top, rows, stride);
        return true;
    }

    bool RowUnchanged(int y, int stride) =>
        new Span<byte>(_pixels + (long)y * stride, stride).SequenceEqual(_previous.AsSpan(y * stride, stride));

    /// <summary>格式:螢幕寬、螢幕高、區段起始 Y(各 4 bytes),接著是 JPEG。</summary>
    byte[] Encode(int top, int rows, int stride)
    {
        using var bitmap = new Bitmap(_width, rows, stride, PixelFormat.Format32bppRgb, (nint)(_pixels + (long)top * stride));
        using var jpeg = new MemoryStream();
        bitmap.Save(jpeg, JpegCodec, _encoderParams);
        return
        [
            .. BitConverter.GetBytes(_width),
            .. BitConverter.GetBytes(_height),
            .. BitConverter.GetBytes(top),
            .. jpeg.GetBuffer().AsSpan(0, (int)jpeg.Length),
        ];
    }

    void Allocate(nint screen, int width, int height)
    {
        Free();
        var info = new BITMAPINFOHEADER
        {
            biSize = sizeof(BITMAPINFOHEADER),
            biWidth = width,
            biHeight = -height, // 負值代表由上往下
            biPlanes = 1,
            biBitCount = 32,
        };
        _dc = CreateCompatibleDC(screen);
        _dib = CreateDIBSection(screen, ref info, 0, out var bits, 0, 0);
        if (_dib == 0) throw new InvalidOperationException("無法建立螢幕擷取緩衝區");
        _oldObject = SelectObject(_dc, _dib);
        _pixels = (byte*)bits;
        _previous = new byte[width * height * 4];
        (_width, _height, _sendAll) = (width, height, true);
    }

    void Free()
    {
        if (_dc == 0) return;
        SelectObject(_dc, _oldObject);
        DeleteObject(_dib);
        DeleteDC(_dc);
        _dc = 0;
    }

    public void Dispose()
    {
        Free();
        _encoderParams.Dispose();
    }

    const int SRCCOPY = 0x00CC0020;

    struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [DllImport("user32.dll")] static extern nint GetDC(nint window);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint window, nint dc);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] static extern bool GdiFlush();
    [DllImport("gdi32.dll")] static extern bool BitBlt(nint dest, int x, int y, int w, int h, nint src, int sx, int sy, int op);
    [DllImport("gdi32.dll")] static extern nint CreateDIBSection(nint dc, ref BITMAPINFOHEADER info, uint usage, out nint bits, nint section, uint offset);
}
