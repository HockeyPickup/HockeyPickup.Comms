using HockeyPickup.Comms.Services;
using HockeyPickup.Comms.Tests.Helpers;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;

namespace HockeyPickup.Comms.Tests;

public class ExecuteDueLotteriesFunctionTests : IDisposable
{
    private const string ExceptionSubject = "Hockey Pickup - Execute Due Lotteries Exception";

    private readonly EnvironmentScope _env = new(("BaseApiUrl", "https://api.example.test"), ("LotteryServiceApiKey", "service-key"));
    private readonly Mock<ICommsHandler> _commsHandler = new();

    public void Dispose()
    {
        _env.Dispose();
    }

    private ExecuteDueLotteriesFunction CreateFunction(FakeHttpMessageHandler handler)
    {
        return new ExecuteDueLotteriesFunction(NullLoggerFactory.Instance, _commsHandler.Object, () => handler);
    }

    public static TheoryData<TimerInfo?> TimerInfos => new()
    {
        null,
        new TimerInfo(),
        new TimerInfo { ScheduleStatus = new ScheduleStatus { Last = DateTime.UtcNow.AddDays(-1), Next = DateTime.UtcNow.AddDays(1) } },
    };

    [Theory]
    [MemberData(nameof(TimerInfos))]
    public async Task RunAsync_PostsToExecuteDueWithServiceKey(TimerInfo? timerInfo)
    {
        // Arrange
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK, "{\"executed\":2}");

        // Act
        await CreateFunction(handler).RunAsync(timerInfo!);

        // Assert
        var request = handler.Requests.Should().ContainSingle().Subject;
        request.Method.Should().Be(HttpMethod.Post);
        request.RequestUri.Should().Be(new Uri("https://api.example.test/lottery/execute-due"));
        request.Headers.GetValues("X-Service-Key").Should().Equal("service-key");
        _commsHandler.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task RunAsync_SendsExceptionEmail_WhenApiReturnsFailure()
    {
        // Arrange
        var handler = new FakeHttpMessageHandler(HttpStatusCode.Unauthorized, "bad key");

        // Act
        await CreateFunction(handler).RunAsync(new TimerInfo());

        // Assert
        _commsHandler.Verify(h => h.SendRawContentEmail(ExceptionSubject, "execute-due returned 401 Unauthorized: bad key"), Times.Once);
    }

    [Fact]
    public async Task RunAsync_SendsExceptionEmail_WhenRequestThrows()
    {
        // Arrange
        var handler = new FakeHttpMessageHandler(_ => throw new HttpRequestException("connection refused"));

        // Act
        await CreateFunction(handler).RunAsync(new TimerInfo());

        // Assert
        _commsHandler.Verify(h => h.SendRawContentEmail(ExceptionSubject, "connection refused"), Times.Once);
    }

    [Fact]
    public async Task RunHttpAsync_ReturnsOkWithCapturedLog()
    {
        // Arrange
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK, "done");
        var request = new FakeHttpRequestData();

        // Act
        var response = (FakeHttpResponseData) await CreateFunction(handler).RunHttpAsync(request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("Content-Type").Should().Equal("text/plain; charset=utf-8");
        var body = response.ReadBody();
        body.Should().StartWith("Function executed successfully.\n\nLog:\n");
        body.Should().Contain("I: HTTP trigger function executed.").And.Contain("I: execute-due returned 200 OK: done");
    }

    [Fact]
    public void PublicConstructor_UsesInsecureHandler()
    {
        // Act
        var function = new ExecuteDueLotteriesFunction(NullLoggerFactory.Instance, _commsHandler.Object);

        // Assert
        function.Should().NotBeNull();
    }
}

public class InsecureHttpClientHandlerTests
{
    [Fact]
    public void Create_ReturnsHandlerThatAcceptsAnyCertificate()
    {
        // Act
        using var handler = (HttpClientHandler) InsecureHttpClientHandler.Create();

        // Assert
        handler.ClientCertificateOptions.Should().Be(ClientCertificateOption.Manual);
        handler.ServerCertificateCustomValidationCallback!(new HttpRequestMessage(), null, null, System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors).Should().BeTrue();
    }
}
