using System.Reflection;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shink.Components.Pages;
using Shink.Services;
using SkiaSharp;

namespace Shink.Tests;

[TestClass]
public class LandingPageImageUploadTests
{
    [TestMethod]
    public async Task ImageUpload_UsesDecodedFormatInsteadOfClaimedNameOrMimeType()
    {
        using var image = new SKBitmap(3, 2);
        await using var source = new MemoryStream();
        image.Encode(source, SKEncodedImageFormat.Png, 100);
        var result = await ValidateAsync(new TestBrowserFile(source.ToArray(), "pretend.jpg", "image/jpeg"));
        await using var content = (MemoryStream)Property(result, "Content");

        Assert.AreEqual("image/png", Property(result, "ContentType"));
        Assert.AreEqual(".png", Property(result, "Extension"));
        Assert.AreEqual(0L, content.Position);
        using var decoded = SKBitmap.Decode(content);
        Assert.AreEqual(3, decoded.Width);
        Assert.AreEqual(2, decoded.Height);
    }

    [TestMethod]
    public async Task ImageUpload_RejectsUnsupportedRasterFormat()
    {
        var gif = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw==");
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            ValidateAsync(new TestBrowserFile(gif, "pretend.png", "image/png")));
        Assert.AreEqual("unsupported_image_format", error.Message);
    }

    [TestMethod]
    public async Task ImageUpload_RejectsNonImageEvenWhenClaimedAsPng()
    {
        await Assert.ThrowsAsync<Exception>(() => ValidateAsync(new TestBrowserFile(
            System.Text.Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script></svg>"),
            "pretend.png", "image/png")));
    }

    [TestMethod]
    public async Task ImageUpload_RejectsHugeDimensionsBeforeDecodingPixels()
    {
        using var image = new SKBitmap(1, 1);
        await using var source = new MemoryStream();
        image.Encode(source, SKEncodedImageFormat.Png, 100);
        var bytes = source.ToArray();
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16, 4), 10_000);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20, 4), 10_000);
        uint crc = uint.MaxValue;
        for (var offset = 12; offset < 29; offset++)
        {
            crc ^= bytes[offset];
            for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
        }
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(29, 4), ~crc);

        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            ValidateAsync(new TestBrowserFile(bytes, "huge.png", "image/png")));
        Assert.AreEqual("image_dimensions_invalid", error.Message);
    }

    [TestMethod]
    public async Task ImageUpload_EnforcesTenMegabyteReadLimit()
    {
        var file = new TestBrowserFile([1, 2, 3], "big.png", "image/png", 10 * 1024 * 1024 + 1L);
        await Assert.ThrowsExactlyAsync<IOException>(() => ValidateAsync(file));
        Assert.AreEqual(10 * 1024 * 1024L, file.RequestedLimit);
    }

    [TestMethod]
    [DataRow(SKEncodedImageFormat.Jpeg, "image/jpeg", ".jpg")]
    [DataRow(SKEncodedImageFormat.Webp, "image/webp", ".webp")]
    public async Task ImageUpload_UsesRasterHeaderAndPreservesBytes(SKEncodedImageFormat format, string mime, string extension)
    {
        using var image = new SKBitmap(8, 4);
        image.Erase(SKColors.Blue);
        using var source = new MemoryStream();
        Assert.IsTrue(image.Encode(source, format, 90));
        var result = await ValidateAsync(new TestBrowserFile(source.ToArray(), "wrong.png", "image/png"));
        await using var content = (MemoryStream)Property(result, "Content");
        Assert.AreEqual(mime, Property(result, "ContentType"));
        Assert.AreEqual(extension, Property(result, "Extension"));
        CollectionAssert.AreEqual(source.ToArray(), content.ToArray());
    }

    [TestMethod]
    public async Task ImageUpload_RejectsTruncatedPng()
    {
        using var image = new SKBitmap(64, 64);
        image.Erase(SKColors.Blue);
        using var source = new MemoryStream();
        Assert.IsTrue(image.Encode(source, SKEncodedImageFormat.Png, 100));
        var bytes = source.ToArray();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            ValidateAsync(new TestBrowserFile(bytes[..(bytes.Length / 2)], "broken.png", "image/png")));
    }

    [TestMethod]
    public void Thumbnail_AppliesExifRotationAndStripsTheOrientationTag()
    {
        using var original = new SKBitmap(800, 400);
        original.Erase(SKColors.Blue);
        using (var canvas = new SKCanvas(original))
        using (var red = new SKPaint { Color = SKColors.Red })
        {
            canvas.DrawRect(0, 0, 400, 400, red);
        }

        using var encoded = new MemoryStream();
        Assert.IsTrue(original.Encode(encoded, SKEncodedImageFormat.Jpeg, 95));
        // JPEG APP1 EXIF with orientation 6 (rotate 90 degrees clockwise).
        var exif = Convert.FromHexString("FFE1002245786966000049492A0008000000010012010300010000000600000000000000");
        using var input = new MemoryStream();
        input.Write(encoded.GetBuffer(), 0, 2);
        input.Write(exif);
        input.Write(encoded.GetBuffer(), 2, checked((int)encoded.Length) - 2);
        using var output = AdminImageCodec.CreateThumbnail(input, 640, 78, webp: false);
        using var blob = SKData.CreateCopy(output.ToArray());
        using var codec = SKCodec.Create(blob);
        Assert.AreEqual(SKEncodedImageFormat.Jpeg, codec.EncodedFormat);
        Assert.AreEqual(SKEncodedOrigin.TopLeft, codec.EncodedOrigin);
        using var thumb = SKBitmap.Decode(output.ToArray());
        Assert.AreEqual(320, thumb.Width);
        Assert.AreEqual(640, thumb.Height);
        Assert.IsGreaterThan((byte)200, thumb.GetPixel(160, 80).Red);
        Assert.IsGreaterThan((byte)200, thumb.GetPixel(160, 560).Blue);
    }

    [TestMethod]
    public void Thumbnail_PreservesTransparencyAndAspectRatioInWebp()
    {
        using var image = new SKBitmap(960, 240);
        image.Erase(SKColors.Transparent);
        using var source = new MemoryStream();
        Assert.IsTrue(image.Encode(source, SKEncodedImageFormat.Png, 100));
        using var output = AdminImageCodec.CreateThumbnail(source, 640, 78, webp: true);
        using var blob = SKData.CreateCopy(output.ToArray());
        using var codec = SKCodec.Create(blob);
        Assert.AreEqual(SKEncodedImageFormat.Webp, codec.EncodedFormat);
        using var thumb = SKBitmap.Decode(output.ToArray());
        Assert.AreEqual(640, thumb.Width);
        Assert.AreEqual(160, thumb.Height);
        Assert.AreEqual((byte)0, thumb.GetPixel(100, 50).Alpha);
    }

    private static object Property(object target, string name) => target.GetType().GetProperty(name)!.GetValue(target)!;

    private static async Task<object> ValidateAsync(IBrowserFile file)
    {
        var method = typeof(AdminLandingPagesPanel).GetMethod("ValidateAndNormalizeImageAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var task = (Task)method.Invoke(null, [file, CancellationToken.None])!;
        await task;
        return task.GetType().GetProperty("Result")!.GetValue(task)!;
    }

    private sealed class TestBrowserFile(byte[] bytes, string name, string contentType, long? size = null) : IBrowserFile
    {
        public string Name => name;
        public DateTimeOffset LastModified => DateTimeOffset.UtcNow;
        public long Size => size ?? bytes.Length;
        public string ContentType => contentType;
        public long RequestedLimit { get; private set; }
        public Stream OpenReadStream(long maxAllowedSize = 512_000, CancellationToken cancellationToken = default)
        {
            RequestedLimit = maxAllowedSize;
            if (Size > maxAllowedSize) throw new IOException("File exceeds the allowed size.");
            return new MemoryStream(bytes, writable: false);
        }
    }
}
