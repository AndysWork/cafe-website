using Cafe.Api.Helpers;
using Xunit;

namespace Cafe.Api.Tests;

public sealed class InputSanitizerTests
{
    [Theory]
    [InlineData("  Tea & Coffee  ", "Tea & Coffee")]
    [InlineData("Chef's \"special\" & tea", "Chef's \"special\" & tea")]
    [InlineData("https://example.test/?a=1&b=2", "https://example.test/?a=1&b=2")]
    [InlineData("Literal &amp; text", "Literal &amp; text")]
    [InlineData("<script>alert(1)</script>Tea & <b>coffee</b>", "Tea & coffee")]
    public void SanitizeKeepsPlainTextWithoutHtmlEncoding(string input, string expected)
    {
        Assert.Equal(expected, InputSanitizer.Sanitize(input));
    }

    [Fact]
    public void ObjectSanitizationPreservesTextAndDoesNotDecodeIconEntities()
    {
        var model = new Sample { Name = "Tea & Coffee", Icon = "&lt;3", Nested = new Sample { Name = "A & B" } };

        ValidationHelper.SanitizeObjectStrings(model);

        Assert.Equal("Tea & Coffee", model.Name);
        Assert.Equal("&lt;3", model.Icon);
        Assert.Equal("A & B", model.Nested!.Name);
    }

    private sealed class Sample
    {
        public string Name { get; set; } = "";
        public string Icon { get; set; } = "";
        public Sample? Nested { get; set; }
    }
}
