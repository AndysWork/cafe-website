using System.Reflection;
using Cafe.Api.Functions;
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
        var template = typeof(EmailService).GetMethod("BuildOrderConfirmationEmail", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var (subject, html, text) = ((string, string, string))template.Invoke(service, new object[]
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
        Assert.Contains("Order Received!", html);
        Assert.DoesNotContain("Order Confirmed!", html);
        Assert.DoesNotContain("getting it ready", html);
        Assert.Contains("Order Received", subject);
        Assert.Contains("We've received your order", text);
        Assert.DoesNotContain("confirmed", text);
    }

    [Theory]
    [InlineData("GetPasswordChangedTemplate")]
    [InlineData("GetProfileUpdatedTemplate")]
    [InlineData("GetWelcomeTemplate")]
    public void AccountEmailsEscapeCustomerNames(string templateName)
    {
        var service = new EmailService(new ConfigurationBuilder().Build(), NullLogger<EmailService>.Instance, null!);
        var template = typeof(EmailService).GetMethod(templateName, BindingFlags.Instance | BindingFlags.NonPublic)!;
        var html = (string)template.Invoke(service, new object[] { "Name <tag> & friends" })!;
        Assert.Contains("Name &lt;tag&gt; &amp; friends", html);
    }

    [Fact]
    public void PasswordResetEscapesTheNameAndLinkInHtml()
    {
        var service = new EmailService(new ConfigurationBuilder().Build(), NullLogger<EmailService>.Instance, null!);
        var template = typeof(EmailService).GetMethod("GetPasswordResetTemplate", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var html = (string)template.Invoke(service, new object[] { "<name>", "https://example.test/?a=1&b='2'" })!;
        Assert.Contains("&lt;name&gt;", html);
        Assert.Contains("href='https://example.test/?a=1&amp;b=&#39;2&#39;'", html);
    }

    [Fact]
    public void TransactionalMessagesEscapeTextAndKeepLineBreaksWithoutPromotionalCopy()
    {
        var method = typeof(EmailService).GetMethod("GetMessageTemplate", BindingFlags.Static | BindingFlags.NonPublic)!;
        var html = (string)method.Invoke(null, new object[] { "<customer>", "First & second\n<note>", false })!;
        Assert.Contains("&lt;customer&gt;", html);
        Assert.Contains("First &amp; second<br>&lt;note&gt;", html);
        Assert.Contains("Message from Maa Tara Cafe", html);
        Assert.DoesNotContain("Special Offer", html);
        Assert.DoesNotContain("unsubscribe", html);
    }

    [Fact]
    public void OrderStatusEmailEscapesItsDynamicFields()
    {
        var service = new EmailService(new ConfigurationBuilder().Build(), NullLogger<EmailService>.Instance, null!);
        var method = typeof(EmailService).GetMethod("GetOrderStatusUpdateTemplate", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var html = (string)method.Invoke(service, new object[] { "<customer>", "<order>", "<status>" })!;
        Assert.Contains("&lt;customer&gt;", html);
        Assert.Contains("&lt;order&gt;", html);
        Assert.Contains("&lt;STATUS&gt;", html);
    }

    [Fact]
    public void StaffEmailEscapesEmploymentFieldsAndBonusDescription()
    {
        var method = typeof(EmailService).GetMethod("GetStaffWelcomeTemplate", BindingFlags.Static | BindingFlags.NonPublic)!;
        var staff = new Staff { FirstName = "<name>", Position = "Chef & cook", Notes = "<note>" };
        var html = (string)method.Invoke(null, new object[] { staff, "<bonus>" })!;
        Assert.Contains("&lt;name&gt;", html);
        Assert.Contains("Chef &amp; cook", html);
        Assert.Contains("&lt;note&gt;", html);
        Assert.Contains("&lt;bonus&gt;", html);
    }

    [Fact]
    public void PriceAlertHasAccurateTextAndEscapedHtml()
    {
        var method = typeof(IngredientFunction).GetMethod("BuildPriceAlertContent", BindingFlags.Static | BindingFlags.NonPublic)!;
        var ingredient = new Ingredient
        {
            Name = "Oil & <spice>", Category = "food", Unit = "kg", PreviousPrice = 100, MarketPrice = 120
        };
        var (html, text) = ((string, string))method.Invoke(null, new object[]
            { ingredient, 20m, new DateTime(2026, 11, 29, 13, 30, 0) })!;
        Assert.Contains("Oil &amp; &lt;spice&gt;", html);
        Assert.Contains($"₹{100m:N2}", html);
        Assert.Contains($"₹{120m:N2}", html);
        Assert.Contains("2026-11-29 13:30 IST", html);
        Assert.Contains("Oil & <spice>", text);
        Assert.Contains($"{20m:F2}% increased", text);
        Assert.Contains("2026-11-29 13:30 IST", text);
        Assert.DoesNotContain("UTC", text);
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
