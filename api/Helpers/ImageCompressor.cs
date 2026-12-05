using ImageMagick;

namespace Cafe.Api.Helpers;

/// <summary>
/// Compresses images before blob storage upload.
/// Resizes oversized images and applies format-specific quality optimization.
/// </summary>
public static class ImageCompressor
{
    private const int MaxDimension = 2048; // Max width or height in pixels
    private const int MenuThumbnailMaxDimension = 320;
    private const int ProfilePicMaxDimension = 512;
    private const int JpegQuality = 82;
    private const int WebpQuality = 80;

    /// <summary>
    /// Compresses an image stream. Returns a new MemoryStream with compressed data
    /// and the (possibly unchanged) content type.
    /// </summary>
    public static async Task<(MemoryStream CompressedStream, string ContentType)> CompressAsync(
        Stream inputStream, string contentType, bool isProfilePicture = false)
    {
        inputStream.Position = 0;

        // GIFs may be animated — skip processing to preserve animation
        if (contentType.Equals("image/gif", StringComparison.OrdinalIgnoreCase))
        {
            var passthrough = new MemoryStream();
            await inputStream.CopyToAsync(passthrough);
            passthrough.Position = 0;
            return (passthrough, contentType);
        }

        using var image = new MagickImage();
        await image.ReadAsync(inputStream);

        var maxDim = isProfilePicture ? ProfilePicMaxDimension : MaxDimension;

        // Resize if either dimension exceeds the limit (maintain aspect ratio)
        if (image.Width > maxDim || image.Height > maxDim)
        {
            image.Resize(new MagickGeometry((uint)maxDim, (uint)maxDim));
        }

        var output = new MemoryStream();

        if (contentType.Equals("image/png", StringComparison.OrdinalIgnoreCase))
        {
            image.Settings.SetDefine(MagickFormat.Png, "compression-level", "9");
            await image.WriteAsync(output, MagickFormat.Png32);
        }
        else if (contentType.Equals("image/webp", StringComparison.OrdinalIgnoreCase))
        {
            image.Quality = WebpQuality;
            image.Settings.SetDefine(MagickFormat.WebP, "lossless", "false");
            await image.WriteAsync(output, MagickFormat.WebP);
        }
        else
        {
            // Default to JPEG for image/jpeg and any other type
            image.Quality = JpegQuality;
            await image.WriteAsync(output, MagickFormat.Jpeg);
            contentType = "image/jpeg";
        }

        output.Position = 0;
        return (output, contentType);
    }

    /// <summary>
    /// Produces menu image variants optimized for web delivery.
    /// Always encodes to WebP and returns both full-size and thumbnail streams.
    /// </summary>
    public static async Task<(MemoryStream Full, MemoryStream Thumbnail, string ContentType)> CompressMenuVariantsAsync(Stream inputStream)
    {
        inputStream.Position = 0;

        using var image = new MagickImage();
        await image.ReadAsync(inputStream);

        // Resize full image if either dimension exceeds limit.
        if (image.Width > MaxDimension || image.Height > MaxDimension)
        {
            image.Resize(new MagickGeometry(MaxDimension, MaxDimension));
        }

        var full = new MemoryStream();
        image.Quality = WebpQuality;
        image.Settings.SetDefine(MagickFormat.WebP, "lossless", "false");
        await image.WriteAsync(full, MagickFormat.WebP);
        full.Position = 0;

        using var thumbnailImage = image.Clone();
        thumbnailImage.Resize(new MagickGeometry(MenuThumbnailMaxDimension, MenuThumbnailMaxDimension));

        var thumbnail = new MemoryStream();
        thumbnailImage.Quality = 75;
        await thumbnailImage.WriteAsync(thumbnail, MagickFormat.WebP);
        thumbnail.Position = 0;

        return (full, thumbnail, "image/webp");
    }
}
