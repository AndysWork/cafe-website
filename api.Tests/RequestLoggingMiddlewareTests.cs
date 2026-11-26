using Cafe.Api.Helpers;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Cafe.Api.Tests;

public class RequestLoggingMiddlewareTests
{
    [Theory]
    [InlineData(true, true, LogLevel.Information)]
    [InlineData(false, true, LogLevel.Error)]
    [InlineData(true, false, LogLevel.Error)]
    public async Task DistinguishesInvocationCancellationFromUnexpectedFailures(
        bool invocationCancelled, bool cancellationException, LogLevel expectedLevel)
    {
        using var cancellation = new CancellationTokenSource();
        if (invocationCancelled) cancellation.Cancel();
        var definition = new Mock<FunctionDefinition>();
        definition.SetupGet(value => value.Name).Returns("GetDashboardRange");
        var context = new Mock<FunctionContext>();
        context.SetupGet(value => value.FunctionDefinition).Returns(definition.Object);
        context.SetupGet(value => value.InvocationId).Returns("test-invocation");
        context.SetupGet(value => value.CancellationToken).Returns(cancellation.Token);
        var requestFeature = new Mock<IHttpRequestDataFeature>();
        requestFeature.Setup(value => value.GetHttpRequestDataAsync(context.Object))
            .Returns(new ValueTask<HttpRequestData?>((HttpRequestData?)null));
        var features = new Mock<IInvocationFeatures>();
        features.Setup(value => value.Get<IHttpRequestDataFeature>()).Returns(requestFeature.Object);
        context.SetupGet(value => value.Features).Returns(features.Object);
        var logger = new Mock<ILogger<RequestLoggingMiddleware>>();
        var middleware = new RequestLoggingMiddleware(logger.Object);
        Exception failure = cancellationException
            ? new TaskCanceledException("Cancelled")
            : new InvalidOperationException("Database failure");

        var propagated = await Assert.ThrowsAnyAsync<Exception>(() =>
            middleware.Invoke(context.Object, _ => Task.FromException(failure)));

        Assert.Same(failure, propagated);
        var expectedMessage = expectedLevel == LogLevel.Information ? "Request cancelled" : "Request failed";
        logger.Verify(value => value.Log(
            expectedLevel, It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((state, _) => state.ToString()!.Contains(expectedMessage)),
            It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
        if (expectedLevel == LogLevel.Information)
        {
            logger.Verify(value => value.Log(
                LogLevel.Error, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Never);
        }
    }
}
