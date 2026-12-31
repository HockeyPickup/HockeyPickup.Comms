using HockeyPickup.Comms.Services;
using HockeyPickup.Comms.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;
using SendGrid;
using SendGrid.Helpers.Mail;
using System.Text;

namespace HockeyPickup.Comms.Tests;

public class EmailServiceTests : IDisposable
{
    private readonly EnvironmentScope _env;
    private readonly Mock<ISendGridClient> _sendGrid = new();
    private readonly List<SendGridMessage> _sent = [];
    private string? _apiKeyUsed;

    public EmailServiceTests()
    {
        _env = new EnvironmentScope(
            ("ServiceBusCommsQueueName", "comms"),
            ("SignInAlertEmail", "alert@example.test"),
            ("SendGridFromAddress", "from@example.test"),
            ("SendGridApiKey", "test-key"));
        _sendGrid.Setup(c => c.SendEmailAsync(It.IsAny<SendGridMessage>(), It.IsAny<CancellationToken>()))
            .Callback<SendGridMessage, CancellationToken>((m, _) => _sent.Add(m))
            .ReturnsAsync(new Response(System.Net.HttpStatusCode.Accepted, null, null));
    }

    public void Dispose()
    {
        _env.Dispose();
    }

    private EmailService CreateService(Func<string, Stream?>? templateLoader = null)
    {
        return new EmailService(NullLogger<EmailService>.Instance,
            apiKey => { _apiKeyUsed = apiKey; return _sendGrid.Object; },
            templateLoader ?? (name => typeof(EmailService).Assembly.GetManifestResourceStream(name)));
    }

    private static Stream Template(string body)
    {
        return new MemoryStream(Encoding.UTF8.GetBytes(body));
    }

    [Fact]
    public async Task SendEmailAsync_ReplacesTokensAndSendsThroughSendGrid()
    {
        // Arrange
        var service = CreateService(_ => Template("<p>Hello {{EMAIL}}, {{EMAIL}}!</p>"));

        // Act
        await service.SendEmailAsync("user@example.test", "Signed in", EmailTemplate.SignedIn, new Dictionary<string, string> { { "EMAIL", "user@example.test" } });

        // Assert
        _apiKeyUsed.Should().Be("test-key");
        _sent.Should().ContainSingle();
        var message = _sent[0];
        message.From.Email.Should().Be("from@example.test");
        message.Personalizations.Single().Tos.Single().Email.Should().Be("user@example.test");
        message.Personalizations.Single().Subject.Should().Be("Signed in");
        message.Contents.Single().Type.Should().Be(MimeType.Html);
        message.Contents.Single().Value.Should().Be("<p>Hello user@example.test, user@example.test!</p>");
    }

    [Fact]
    public async Task SendEmailAsync_RedirectsToAlertEmail_OnDevQueue()
    {
        // Arrange
        using var env = new EnvironmentScope(("ServiceBusCommsQueueName", "comms-dev"));
        var service = CreateService(_ => Template("body"));

        // Act
        await service.SendEmailAsync("real.user@example.test", "Signed in", EmailTemplate.SignedIn, new Dictionary<string, string> { { "EMAIL", "real.user@example.test" } });

        // Assert
        _sent.Single().Personalizations.Single().Tos.Single().Email.Should().Be("alert@example.test");
        _sent.Single().Personalizations.Single().Subject.Should().Be("Signed in (DEV ENVIRONMENT)");
    }

    [Fact]
    public async Task SendEmailAsync_Throws_WhenTemplateNotConfigured()
    {
        // Arrange
        var service = CreateService();

        // Act
        var act = () => service.SendEmailAsync("user@example.test", "Subject", (EmailTemplate) 999, []);

        // Assert
        await act.Should().ThrowAsync<ArgumentException>().WithMessage("Template not configured: 999");
        _sent.Should().BeEmpty();
    }

    [Fact]
    public async Task SendEmailAsync_Throws_WhenRequiredTokensMissing()
    {
        // Arrange
        var service = CreateService();

        // Act
        var act = () => service.SendEmailAsync("user@example.test", "Subject", EmailTemplate.ForgotPassword, new Dictionary<string, string> { { "EMAIL", "user@example.test" } });

        // Assert
        await act.Should().ThrowAsync<ArgumentException>().WithMessage("Missing required tokens: FIRSTNAME, RESET_URL");
        _sent.Should().BeEmpty();
    }

    [Fact]
    public async Task SendEmailAsync_Throws_WhenTemplateResourceMissing()
    {
        // Arrange
        var service = CreateService(_ => null);

        // Act
        var act = () => service.SendEmailAsync("user@example.test", "Subject", EmailTemplate.SignedIn, new Dictionary<string, string> { { "EMAIL", "user@example.test" } });

        // Assert
        await act.Should().ThrowAsync<ArgumentException>().WithMessage("Missing template: HockeyPickup.Comms.email_templates.signed_in.txt");
    }

    [Fact]
    public async Task SendEmailAsync_Rethrows_WhenSendGridFails()
    {
        // Arrange
        _sendGrid.Setup(c => c.SendEmailAsync(It.IsAny<SendGridMessage>(), It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException("down"));
        var service = CreateService(_ => Template("body"));

        // Act
        var act = () => service.SendEmailAsync("user@example.test", "Subject", EmailTemplate.SignedIn, new Dictionary<string, string> { { "EMAIL", "user@example.test" } });

        // Assert
        await act.Should().ThrowAsync<HttpRequestException>();
    }

    public static TheoryData<EmailTemplate> AllTemplates => new(Enum.GetValues<EmailTemplate>());

    // Guards the embedded resources: every template must be configured, embedded, and fully tokenised by its required tokens.
    [Theory]
    [MemberData(nameof(AllTemplates))]
    public async Task SendEmailAsync_SendsEveryEmbeddedTemplate(EmailTemplate template)
    {
        // Arrange
        var service = CreateService();
        var tokens = new[]
        {
            "EMAIL", "FIRSTNAME", "LASTNAME", "CONFIRMATION_URL", "RESET_URL", "RAWCONTENT", "SESSIONDATE", "SESSION_URL", "SESSIONURL",
            "NOTE", "CREATEDBYNAME", "FORMERTEAMASSIGNMENT", "NEWTEAMASSIGNMENT", "SELLERFIRSTNAME", "SELLERLASTNAME", "BUYERFIRSTNAME",
            "BUYERLASTNAME", "TEAMASSIGNMENT", "PREVIOUSPLAYINGSTATUSSTRING", "UPDATEDPLAYINGSTATUSSTRING", "LOTTERYCLASS", "DRAWDATETIME", "DRAWORDER",
        }.ToDictionary(t => t, t => $"value-{t}");

        // Act
        await service.SendEmailAsync("user@example.test", "Subject", template, tokens);

        // Assert
        _sent.Should().ContainSingle();
        _sent[0].Contents.Single().Value.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task PublicConstructor_LoadsEmbeddedTemplateAndCreatesSendGridClientFromApiKey()
    {
        // Arrange: no API key, so the real SendGrid client refuses to build before anything is sent
        using var env = new EnvironmentScope(("SendGridApiKey", null));
        var service = new EmailService(NullLogger<EmailService>.Instance);

        // Act
        var act = () => service.SendEmailAsync("user@example.test", "Subject", EmailTemplate.SignedIn, new Dictionary<string, string> { { "EMAIL", "user@example.test" } });

        // Assert
        await act.Should().ThrowAsync<ArgumentNullException>();
    }
}
