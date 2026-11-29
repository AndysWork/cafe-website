using System.Reflection;
using Cafe.Api.Models;
using Cafe.Api.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Cafe.Api.Tests;

public sealed class EmailTemplateTests
{
    [Fact]
    public void OrderConfirmationShowsTheActualTotalWithoutCallingDiscountsTax()
    {
        var service = new EmailService(new ConfigurationBuilder().Build(), NullLogger<EmailService>.Instance, null!);
        var template = typeof(EmailService).GetMethod("GetOrderConfirmationTemplate", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var html = (string)template.Invoke(service, new object[]
        {
            "Customer <Test>", "order-123", 280.80m,
            new List<OrderItem>
            {
                new() { Name = "Chicken & salad", Quantity = 1, Price = 129, Total = 129 },
                new() { Name = "Loaded fries", Quantity = 1, Price = 199, Total = 199 }
            }
        })!;

        Assert.Contains("Customer &lt;Test&gt;", html);
        Assert.Contains("Chicken &amp; salad", html);
        Assert.Contains($"₹{328m:N2}", html);
        Assert.Contains($"₹{280.80m:N2}", html);
        Assert.Contains("applicable charges and savings", html);
        Assert.DoesNotContain("Tax:", html);
    }

    [Fact]
    public void SentHtmlIncludesMobileStylesAndKeepsExistingContent()
    {
        var method = typeof(EmailService).GetMethod("AddResponsiveStyles", BindingFlags.Static | BindingFlags.NonPublic)!;
        var html = (string)method.Invoke(null, new object[] { "<html><head></head><body>Message</body></html>" })!;

        Assert.Contains("@media screen and (max-width: 480px)", html);
        Assert.Contains("Message", html);
        Assert.True(html.IndexOf("@media", StringComparison.Ordinal) < html.IndexOf("</head>", StringComparison.Ordinal));
        var fragment = (string)method.Invoke(null, new object[] { "<p>Message</p>" })!;
        Assert.Contains("@media screen and (max-width: 480px)", fragment);
        Assert.Contains("<p>Message</p>", fragment);
    }
}
