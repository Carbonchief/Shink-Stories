using SkiaSharp;

namespace Shink.Services;

internal static class AdminImageCodec
{
    // Validate the encoded header before allocating pixels. Decode only the first frame
    // and reject truncated input even when the decoder could provide a partial bitmap.
    public static SKBitmap Decode(MemoryStream input, long maxPixels,
        out SKEncodedImageFormat format, out SKEncodedOrigin origin, int thumbnailSize = 0)
    {
        // SKCodec owns its stream. Keep the original upload available to its caller.
        using var data = new MemoryStream(input.GetBuffer(), 0, checked((int)input.Length), writable: false);
        using var codec = SKCodec.Create(data) ?? throw new InvalidOperationException("unsupported_image_format");
        format = codec.EncodedFormat;
        if (format is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png or SKEncodedImageFormat.Webp))
        {
            throw new InvalidOperationException("unsupported_image_format");
        }

        origin = codec.EncodedOrigin;
        var info = codec.Info;
        var width = info.Width;
        var height = info.Height;
        if (thumbnailSize > 0 && Math.Max(width, height) > thumbnailSize)
        {
            // Let the native decoder downsample large covers when the format supports it.
            var size = codec.GetScaledDimensions((float)thumbnailSize / Math.Max(width, height));
            width = size.Width;
            height = size.Height;
        }

        if (width <= 0 || height <= 0 || (long)width * height > maxPixels)
        {
            throw new InvalidOperationException("image_dimensions_invalid");
        }

        var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        try
        {
            if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success)
            {
                throw new InvalidOperationException("image_decode_failed");
            }
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    public static MemoryStream CreateThumbnail(MemoryStream input, int maxDimension, int quality, bool webp)
    {
        using var bitmap = Decode(input, 40_000_000, out _, out var origin, maxDimension);
        var scale = (double)maxDimension / Math.Max(bitmap.Width, bitmap.Height);
        var width = Math.Max(1, (int)Math.Round(bitmap.Width * scale));
        var height = Math.Max(1, (int)Math.Round(bitmap.Height * scale));
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;

        // Draw into a fresh raster so EXIF orientation is applied without copying metadata.
        using var target = new SKBitmap(swap ? height : width, swap ? width : height);
        using (var canvas = new SKCanvas(target))
        using (var source = SKImage.FromBitmap(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Translate(target.Width / 2f, target.Height / 2f);
            switch (origin)
            {
                case SKEncodedOrigin.TopRight: canvas.Scale(-1, 1); break;
                case SKEncodedOrigin.BottomRight: canvas.RotateDegrees(180); break;
                case SKEncodedOrigin.BottomLeft: canvas.Scale(1, -1); break;
                case SKEncodedOrigin.LeftTop: canvas.RotateDegrees(90); canvas.Scale(1, -1); break;
                case SKEncodedOrigin.RightTop: canvas.RotateDegrees(90); break;
                case SKEncodedOrigin.RightBottom: canvas.RotateDegrees(90); canvas.Scale(-1, 1); break;
                case SKEncodedOrigin.LeftBottom: canvas.RotateDegrees(-90); break;
            }
            var bounds = SKRect.Create(-width / 2f, -height / 2f, width, height);
            canvas.DrawImage(source, bounds, new SKSamplingOptions(SKCubicResampler.Mitchell));
        }

        using var thumbnail = SKImage.FromBitmap(target);
        var format = webp ? SKEncodedImageFormat.Webp : SKEncodedImageFormat.Jpeg;
        using var encoded = thumbnail.Encode(format, quality) ?? throw new InvalidOperationException("image_encode_failed");
        return new MemoryStream(encoded.ToArray(), writable: false);
    }
}
