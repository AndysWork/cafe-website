using Cafe.Api.Helpers;
using ImageMagick;
using Xunit;

namespace Cafe.Api.Tests;

public class ImageCompressorTests
{
    [Fact]
    public async Task MenuVariants_AreWebpWithBoundedDimensionsAndAspectRatio()
    {
        using var source = new MagickImage(MagickColors.Red, 3000, 1500);
        using var input = new MemoryStream(source.ToByteArray(MagickFormat.Png));
        var (full, thumbnail, contentType) = await ImageCompressor.CompressMenuVariantsAsync(input);
        using (full)
        using (thumbnail)
        {
            Assert.Equal("image/webp", contentType);
            Assert.Equal(0, full.Position);
            Assert.Equal(0, thumbnail.Position);
            using var fullImage = new MagickImage(full);
            using var thumbnailImage = new MagickImage(thumbnail);
            Assert.Equal(MagickFormat.WebP, fullImage.Format);
            Assert.Equal(2048u, fullImage.Width);
            Assert.Equal(1024u, fullImage.Height);
            Assert.Equal(MagickFormat.WebP, thumbnailImage.Format);
            Assert.Equal(320u, thumbnailImage.Width);
            Assert.Equal(160u, thumbnailImage.Height);
        }
    }

    [Theory]
    [InlineData("image/png", MagickFormat.Png)]
    [InlineData("image/webp", MagickFormat.WebP)]
    [InlineData("image/jpeg", MagickFormat.Jpeg)]
    public async Task ProfileCompression_PreservesOutputFormatAndBounds(string contentType, MagickFormat format)
    {
        using var source = new MagickImage(MagickColors.Transparent, 1200, 600);
        using var input = new MemoryStream(source.ToByteArray(MagickFormat.Png));
        var (output, actualContentType) = await ImageCompressor.CompressAsync(input, contentType, true);
        using (output)
        {
            Assert.Equal(contentType, actualContentType);
            Assert.Equal(0, output.Position);
            using var image = new MagickImage(output);
            Assert.Equal(format, image.Format);
            Assert.Equal(512u, image.Width);
            Assert.Equal(256u, image.Height);
            if (format == MagickFormat.Png)
                Assert.True(image.HasAlpha);
        }
    }

    [Fact]
    public async Task GifCompression_PreservesAnimatedBytes()
    {
        using var frames = new MagickImageCollection();
        frames.Add(new MagickImage(MagickColors.Red, 20, 20));
        frames.Add(new MagickImage(MagickColors.Blue, 20, 20));
        var bytes = frames.ToByteArray(MagickFormat.Gif);
        using var input = new MemoryStream(bytes);
        var (output, contentType) = await ImageCompressor.CompressAsync(input, "image/gif");
        using (output)
        {
            Assert.Equal("image/gif", contentType);
            Assert.Equal(bytes, output.ToArray());
            Assert.Equal(0, output.Position);
        }
    }

    [Fact]
    public async Task Compression_RejectsInvalidImageBytes()
    {
        using var input = new MemoryStream([1, 2, 3, 4]);
        await Assert.ThrowsAnyAsync<MagickException>(() => ImageCompressor.CompressMenuVariantsAsync(input));
    }
}
