using HockeyPickup.Api;
using HockeyPickup.Comms.Services;
using HockeyPickup.Comms.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;

namespace HockeyPickup.Comms.Tests;

public class CommsHandlerTests
{
    private static readonly DateTime SessionDate = new(2026, 1, 15, 19, 30, 0);
    private static readonly string SessionDateText = SessionDate.ToString("dddd, MM/dd/yyyy, HH:mm");
    private static readonly DateTime DrawDateTime = new(2026, 1, 13, 12, 0, 0);
    private const string SessionUrl = "https://example.test/session/1";

    private readonly Mock<IEmailService> _emailService = new();
    private readonly List<(string To, string Subject, EmailTemplate Template, Dictionary<string, string> Tokens)> _sent = [];
    private readonly CommsHandler _handler;

    public CommsHandlerTests()
    {
        _emailService
            .Setup(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<EmailTemplate>(), It.IsAny<Dictionary<string, string>>()))
            .Callback<string, string, EmailTemplate, Dictionary<string, string>>((to, subject, template, tokens) => _sent.Add((to, subject, template, tokens)))
            .Returns(Task.CompletedTask);
        _handler = new CommsHandler(NullLogger<CommsHandler>.Instance, _emailService.Object);
    }

    private void EmailServiceThrows()
    {
        _emailService
            .Setup(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<EmailTemplate>(), It.IsAny<Dictionary<string, string>>()))
            .ThrowsAsync(new InvalidOperationException("send failed"));
    }

    // A method that emails one user (gated by their NotificationPreference) and then everyone on the notification list.
    public record PreferenceCase(
        string Name,
        Func<CommsHandler, NotificationPreference, ICollection<string>, Task> Invoke,
        EmailTemplate UserTemplate,
        string UserSubject,
        EmailTemplate NotificationTemplate,
        string NotificationSubject)
    {
        public override string ToString() => Name;
    }

    public static TheoryData<PreferenceCase> PreferenceCases => new()
    {
        new("TeamAssignmentChange",
            (h, p, n) => h.SendTeamAssignmentChangeEmail("user@example.test", p, n, SessionDate, SessionUrl, "Jane", "Doe", "Light", "Dark"),
            EmailTemplate.TeamAssignmentChange, $"Team Assignment Change for Session {SessionDateText}",
            EmailTemplate.TeamAssignmentChangeNotification, $"Alert: Team Assignment Change for Session {SessionDateText}"),
        new("PlayingStatusChange",
            (h, p, n) => h.SendProcessPlayingStatusChangeEmail("user@example.test", p, n, SessionDate, SessionUrl, "Jane", "Doe", "playing", "not playing"),
            EmailTemplate.PlayingStatusChange, $"Playing Status Change for Session {SessionDateText}",
            EmailTemplate.PlayingStatusChangeNotification, $"Alert: Playing Status Change for Session {SessionDateText}"),
        new("AddedToBuyQueue",
            (h, p, n) => h.SendAddedToBuyQueueEmails("user@example.test", p, n, SessionDate, SessionUrl, "Jane", "Doe"),
            EmailTemplate.AddedToBuyQueue, $"Added to Buy Queue for {SessionDateText}",
            EmailTemplate.AddedToBuyQueueNotification, $"Alert: New Buyer in Queue for {SessionDateText}"),
        new("AddedToSellQueue",
            (h, p, n) => h.SendAddedToSellQueueEmails("user@example.test", p, n, SessionDate, SessionUrl, "Jane", "Doe"),
            EmailTemplate.AddedToSellQueue, $"Added to Sell Queue for {SessionDateText}",
            EmailTemplate.AddedToSellQueueNotification, $"Alert: New Spot Available for {SessionDateText}"),
        new("CancelledBuyQueue",
            (h, p, n) => h.SendCancelledBuyQueueEmails("user@example.test", p, n, SessionDate, SessionUrl, "Jane", "Doe"),
            EmailTemplate.CancelledBuyQueue, $"Buy Request Cancelled for {SessionDateText}",
            EmailTemplate.CancelledBuyQueueNotification, $"Alert: Buy Request Cancelled for {SessionDateText}"),
        new("CancelledSellQueue",
            (h, p, n) => h.SendCancelledSellQueueEmails("user@example.test", p, n, SessionDate, SessionUrl, "Jane", "Doe"),
            EmailTemplate.CancelledSellQueue, $"Sell Request Cancelled for {SessionDateText}",
            EmailTemplate.CancelledSellQueueNotification, $"Alert: Sell Request Cancelled for {SessionDateText}"),
        new("AddedToRoster",
            (h, p, n) => h.SendAddedToRosterEmails("user@example.test", p, n, SessionDate, SessionUrl, "Jane", "Doe"),
            EmailTemplate.AddedToRoster, $"Added to Roster for {SessionDateText}",
            EmailTemplate.AddedToRosterNotification, $"Alert: Roster Update for {SessionDateText}"),
        new("DeletedFromRoster",
            (h, p, n) => h.SendDeletedFromRosterEmails("user@example.test", p, n, SessionDate, SessionUrl, "Jane", "Doe"),
            EmailTemplate.DeletedFromRoster, $"Removed from Roster for {SessionDateText}",
            EmailTemplate.DeletedFromRosterNotification, $"Alert: Roster Update for {SessionDateText}"),
        new("LotteryEntered",
            (h, p, n) => h.SendLotteryEnteredEmails("user@example.test", p, n, SessionDate, SessionUrl, "Jane", "Doe", "Regular", DrawDateTime),
            EmailTemplate.LotteryEntered, $"Entered the Regular Lottery for {SessionDateText}",
            EmailTemplate.LotteryEnteredNotification, $"Alert: New Regular Lottery Entrant for {SessionDateText}"),
    };

    [Theory]
    [MemberData(nameof(PreferenceCases))]
    public async Task PreferenceMethod_SendsUserAndNotificationEmails_WhenUserOptedIn(PreferenceCase testCase)
    {
        // Arrange
        var notificationEmails = new List<string> { "a@example.test", "b@example.test" };

        // Act
        await testCase.Invoke(_handler, NotificationPreference.All, notificationEmails);

        // Assert
        _sent.Should().HaveCount(3);
        _sent[0].To.Should().Be("user@example.test");
        _sent[0].Subject.Should().Be(testCase.UserSubject);
        _sent[0].Template.Should().Be(testCase.UserTemplate);
        _sent[0].Tokens["EMAIL"].Should().Be("user@example.test");
        _sent[0].Tokens["SESSIONDATE"].Should().Be(SessionDateText);
        _sent.Skip(1).Select(s => s.To).Should().Equal("a@example.test", "b@example.test");
        _sent.Skip(1).Should().AllSatisfy(s =>
        {
            s.Subject.Should().Be(testCase.NotificationSubject);
            s.Template.Should().Be(testCase.NotificationTemplate);
            s.Tokens["EMAIL"].Should().Be(s.To);
        });
    }

    [Theory]
    [MemberData(nameof(PreferenceCases))]
    public async Task PreferenceMethod_SkipsUserEmail_WhenPreferenceIsNone(PreferenceCase testCase)
    {
        // Arrange
        var notificationEmails = new List<string>();

        // Act
        await testCase.Invoke(_handler, NotificationPreference.None, notificationEmails);

        // Assert
        _sent.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(PreferenceCases))]
    public async Task PreferenceMethod_Rethrows_WhenEmailServiceFails(PreferenceCase testCase)
    {
        // Arrange
        EmailServiceThrows();

        // Act
        var act = () => testCase.Invoke(_handler, NotificationPreference.All, ["a@example.test"]);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("send failed");
    }

    [Fact]
    public async Task SendLotteryEnteredEmails_IncludesLotteryTokens()
    {
        // Act
        await _handler.SendLotteryEnteredEmails("user@example.test", NotificationPreference.All, ["a@example.test"], SessionDate, SessionUrl, "Jane", "Doe", "Regular", DrawDateTime);

        // Assert
        _sent[0].Tokens["LOTTERYCLASS"].Should().Be("Regular");
        _sent[0].Tokens["DRAWDATETIME"].Should().Be(DrawDateTime.ToString("dddd, MM/dd/yyyy, HH:mm"));
        _sent[1].Tokens["LASTNAME"].Should().Be("Doe");
    }

    [Fact]
    public async Task SendBuyerSellerMatchedEmails_SendsBuyerSellerAndNotificationEmails()
    {
        // Act
        await _handler.SendBuyerSellerMatchedEmails("buyer@example.test", NotificationPreference.All, "seller@example.test", NotificationPreference.OnlyMyBuySell,
            ["a@example.test"], SessionDate, SessionUrl, "Bea", "Buyer", "Sam", "Seller", "Dark");

        // Assert
        _sent.Select(s => (s.To, s.Template)).Should().Equal(
            ("buyer@example.test", EmailTemplate.BoughtSpotBuyer),
            ("seller@example.test", EmailTemplate.BoughtSpotSeller),
            ("a@example.test", EmailTemplate.BoughtSpotNotification));
        _sent.Select(s => s.Subject).Should().Equal($"Spot Bought for {SessionDateText}", $"Spot Sold for {SessionDateText}", $"Alert: Spot Sold for {SessionDateText}");
        _sent.Should().AllSatisfy(s => s.Tokens["TEAMASSIGNMENT"].Should().Be("Dark"));
    }

    [Fact]
    public async Task SendBuyerSellerMatchedEmails_SkipsBuyerAndSeller_WhenPreferencesAreNone()
    {
        // Act
        await _handler.SendBuyerSellerMatchedEmails("buyer@example.test", NotificationPreference.None, "seller@example.test", NotificationPreference.None,
            [], SessionDate, SessionUrl, "Bea", "Buyer", "Sam", "Seller", "Dark");

        // Assert
        _sent.Should().BeEmpty();
    }

    [Fact]
    public async Task SendBuyerSellerMatchedEmails_Rethrows_WhenEmailServiceFails()
    {
        // Arrange
        EmailServiceThrows();

        // Act
        var act = () => _handler.SendBuyerSellerMatchedEmails("buyer@example.test", NotificationPreference.All, "seller@example.test", NotificationPreference.All,
            [], SessionDate, SessionUrl, "Bea", "Buyer", "Sam", "Seller", "Dark");

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task SendRawContentEmail_SendsToAlertEmail()
    {
        // Arrange
        using var env = new EnvironmentScope(("SignInAlertEmail", "alert@example.test"));

        // Act
        await _handler.SendRawContentEmail("Subject", "<b>content</b>");

        // Assert
        _sent.Should().ContainSingle();
        _sent[0].To.Should().Be("alert@example.test");
        _sent[0].Subject.Should().Be("Subject");
        _sent[0].Template.Should().Be(EmailTemplate.RawContent);
        _sent[0].Tokens.Should().Equal(new Dictionary<string, string> { { "RAWCONTENT", "<b>content</b>" } });
    }

    [Fact]
    public async Task SendRawContentEmail_Rethrows_WhenEmailServiceFails()
    {
        // Arrange
        EmailServiceThrows();

        // Act
        var act = () => _handler.SendRawContentEmail("Subject", "content");

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task SendForgotPasswordEmail_SendsResetEmail()
    {
        // Act
        await _handler.SendForgotPasswordEmail("user@example.test", "user-1", "Jane", "Doe", "https://example.test/reset");

        // Assert
        _sent.Should().ContainSingle();
        _sent[0].Subject.Should().Be("Reset Password Request");
        _sent[0].Template.Should().Be(EmailTemplate.ForgotPassword);
        _sent[0].Tokens.Should().Equal(new Dictionary<string, string> { { "EMAIL", "user@example.test" }, { "FIRSTNAME", "Jane" }, { "LASTNAME", "Doe" }, { "RESET_URL", "https://example.test/reset" } });
    }

    [Fact]
    public async Task SendForgotPasswordEmail_Rethrows_WhenEmailServiceFails()
    {
        // Arrange
        EmailServiceThrows();

        // Act
        var act = () => _handler.SendForgotPasswordEmail("user@example.test", "user-1", "Jane", "Doe", "url");

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task SendRegistrationConfirmationEmail_SendsConfirmationEmail()
    {
        // Act
        await _handler.SendRegistrationConfirmationEmail("user@example.test", "user-1", "Jane", "Doe", "https://example.test/confirm");

        // Assert
        _sent.Should().ContainSingle();
        _sent[0].Subject.Should().Be("Registration Confirmation");
        _sent[0].Template.Should().Be(EmailTemplate.Register);
        _sent[0].Tokens.Should().Equal(new Dictionary<string, string> { { "EMAIL", "user@example.test" }, { "FIRSTNAME", "Jane" }, { "LASTNAME", "Doe" }, { "CONFIRMATION_URL", "https://example.test/confirm" } });
    }

    [Fact]
    public async Task SendRegistrationConfirmationEmail_Rethrows_WhenEmailServiceFails()
    {
        // Arrange
        EmailServiceThrows();

        // Act
        var act = () => _handler.SendRegistrationConfirmationEmail("user@example.test", "user-1", "Jane", "Doe", "url");

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task SendCreateSessionEmails_SendsOneEmailPerRecipient()
    {
        // Act
        await _handler.SendCreateSessionEmails(["a@example.test", "b@example.test"], SessionDate, SessionUrl, "Bring both jerseys", "Admin User");

        // Assert
        _sent.Select(s => s.To).Should().Equal("a@example.test", "b@example.test");
        _sent.Should().AllSatisfy(s =>
        {
            s.Subject.Should().Be($"Session {SessionDateText} Created");
            s.Template.Should().Be(EmailTemplate.CreateSessionNotification);
            s.Tokens["NOTE"].Should().Be("Bring both jerseys");
            s.Tokens["CREATEDBYNAME"].Should().Be("Admin User");
            s.Tokens["SESSION_URL"].Should().Be(SessionUrl);
        });
    }

    [Fact]
    public async Task SendCreateSessionEmails_Rethrows_WhenEmailServiceFails()
    {
        // Arrange
        EmailServiceThrows();

        // Act
        var act = () => _handler.SendCreateSessionEmails(["a@example.test"], SessionDate, SessionUrl, "note", "Admin User");

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task SendLotteryDrawCompletedEmails_SendsDrawOrderToEachEntrant()
    {
        // Act
        await _handler.SendLotteryDrawCompletedEmails(["a@example.test", "b@example.test"], SessionDate, SessionUrl, "Regular", ["Jane Doe", "John Roe"]);

        // Assert
        _sent.Select(s => s.To).Should().Equal("a@example.test", "b@example.test");
        _sent.Should().AllSatisfy(s =>
        {
            s.Subject.Should().Be($"Lottery Results for Session {SessionDateText} — Regular");
            s.Template.Should().Be(EmailTemplate.LotteryDrawCompleted);
            s.Tokens["DRAWORDER"].Should().Be("<li>Jane Doe</li><li>John Roe</li>");
            s.Tokens["LOTTERYCLASS"].Should().Be("Regular");
        });
    }

    [Fact]
    public async Task SendLotteryDrawCompletedEmails_Rethrows_WhenEmailServiceFails()
    {
        // Arrange
        EmailServiceThrows();

        // Act
        var act = () => _handler.SendLotteryDrawCompletedEmails(["a@example.test"], SessionDate, SessionUrl, "Regular", ["Jane Doe"]);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
    }
}
