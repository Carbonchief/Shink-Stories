using Android.Graphics;
using Bitmap = Android.Graphics.Bitmap;
using Canvas = Android.Graphics.Canvas;
using Color = Android.Graphics.Color;
using Paint = Android.Graphics.Paint;

namespace Shink.Mobile.Platforms.Android;

/// <summary>Filtered artwork for Android canvases without RenderEffect.</summary>
internal sealed class AndroidBarBitmapBackdrop(int width, int height) : IDisposable
{
    private readonly Bitmap _samples = CreateBitmap(width * 4, height * 4);
    private readonly Bitmap _half = CreateBitmap(width * 2, height * 2);
    private readonly Bitmap _reduced = CreateBitmap(width, height);
    private readonly Bitmap _horizontal = CreateBitmap(width, height);
    // RenderThread may still be displaying a previous frame when the UI thread scrolls.
    private readonly Bitmap[] _frames = [CreateBitmap(width, height), CreateBitmap(width, height), CreateBitmap(width, height)];
    private readonly Canvas _canvas = new();
    private readonly Paint _filter = new(PaintFlags.FilterBitmap | PaintFlags.Dither);
    private readonly global::Android.Graphics.Rect _destination = new();
    private Paint[]? _blurTaps;
    private int _displayed = -1;

    public int Width => width;
    public int Height => height;

    public Canvas BeginCapture()
    {
        _canvas.SetBitmap(_samples);
        _samples.EraseColor(Color.Transparent);
        return _canvas;
    }

    public void FinishCapture(Paint tint, Paint fade)
    {
        Downsample(_samples, _half);
        Downsample(_half, _reduced);

        // At +/- 1.5 pixels, bilinear sampling gives four equal taps on
        // each axis. Clamp at the edges to keep the full width of the bar.
        _blurTaps ??=
        [
            CreateTap(_reduced, -1.5f, 0, 128, PorterDuff.Mode.Src!),
            CreateTap(_reduced, 1.5f, 0, 127, PorterDuff.Mode.Add!),
            CreateTap(_horizontal, 0, -1.5f, 128, PorterDuff.Mode.Src!),
            CreateTap(_horizontal, 0, 1.5f, 127, PorterDuff.Mode.Add!)
        ];
        _canvas.SetBitmap(_horizontal);
        _canvas.DrawPaint(_blurTaps[0]);
        _canvas.DrawPaint(_blurTaps[1]);
        var next = (_displayed + 1) % _frames.Length;
        _canvas.SetBitmap(_frames[next]);
        _canvas.DrawPaint(_blurTaps[2]);
        _canvas.DrawPaint(_blurTaps[3]);
        _canvas.DrawRect(0, 0, width, height, tint);
        _canvas.DrawRect(0, 0, width, height, fade);
        _displayed = next;
    }

    public void Draw(Canvas canvas, int viewWidth, int viewHeight)
    {
        if (_displayed < 0) return;
        _destination.Set(0, 0, viewWidth, viewHeight);
        canvas.DrawBitmap(_frames[_displayed], null, _destination, _filter);
    }

    private void Downsample(Bitmap input, Bitmap output)
    {
        _canvas.SetBitmap(output);
        output.EraseColor(Color.Transparent);
        _destination.Set(0, 0, output.Width, output.Height);
        _canvas.DrawBitmap(input, null, _destination, _filter);
    }

    private static Bitmap CreateBitmap(int w, int h) =>
        Bitmap.CreateBitmap(w, h, Bitmap.Config.Argb8888!)!;

    private static Paint CreateTap(Bitmap source, float dx, float dy, int weight, PorterDuff.Mode blend)
    {
        using var shader = new BitmapShader(source, Shader.TileMode.Clamp!, Shader.TileMode.Clamp!);
        using var offset = new global::Android.Graphics.Matrix();
        offset.SetTranslate(dx, dy);
        shader.SetLocalMatrix(offset);
        using var mode = new PorterDuffXfermode(blend);
        var paint = new Paint(PaintFlags.FilterBitmap) { Alpha = weight };
        paint.SetShader(shader);
        paint.SetXfermode(mode);
        return paint;
    }

    public void Dispose()
    {
        _canvas.Dispose();
        _filter.Dispose();
        _destination.Dispose();
        if (_blurTaps is not null)
            foreach (var tap in _blurTaps) tap.Dispose();
        _horizontal.Dispose();
        _reduced.Dispose();
        _samples.Dispose();
        _half.Dispose();
        foreach (var frame in _frames) frame.Dispose();
    }
}
