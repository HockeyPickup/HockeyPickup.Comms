using HockeyPickup.Api;
using HockeyPickup.Comms.Services;
using HockeyPickup.Comms.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;

namespace HockeyPickup.Comms.Tests;

public class MessageProcessorTests : IDisposable
{
    private static readonly DateTime SessionDate = new(2026, 1, 15, 19, 30, 0);
    private static readonly string SessionDateText = SessionDate.ToString("dddd, MM/dd/yyyy, HH:mm");
    private static readonly DateTime DrawDateTime = new(2026, 1, 13, 12, 0, 0);
    private const string SessionUrl = "https://example.test/session/1";

    private readonly EnvironmentScope _env;
    private readonly Mock<ICommsHandler> _commsHandler = new();
    private readonly Mock<TelegramBot> _telegramBot = new();
    private readonly List<string> _channelMessages = [];

    public MessageProcessorTests()
    {
        _env = new EnvironmentScope(("ServiceBusCommsQueueName", "comms"), ("SignInAlertEmail", "alert@example.test"));
        _telegramBot.Setup(t => t.SendChannelMessageAsync(It.IsAny<string>(), It.IsAny<bool>()))
            .Callback<string, bool>((text, _) => _channelMessages.Add(text))
            .ReturnsAsync((Telegram.Bot.Types.Message) null!);
    }

    public void Dispose()
    {
        _env.Dispose();
    }

    private MessageProcessor CreateProcessor()
    {
        return new MessageProcessor(_commsHandler.Object, NullLogger<MessageProcessor>.Instance, _telegramBot.Object);
    }

    // Carries every key any message type reads, so each test only removes what it needs missing.
    private static ServiceBusCommsMessage CreateMessage(string type)
    {
        return new ServiceBusCommsMessage
        {
            Metadata = new Dictionary<string, string> { { "Type", type }, { "CommunicationEventId", "event-1" } },
            CommunicationMethod = new Dictionary<string, string>
            {
                { "Email", "user@example.test" }, { "NotificationPreference", "All" },
                { "EntrantEmail", "entrant@example.test" }, { "EntrantNotificationPreference", "OnlyMyBuySell" },
                { "BuyerEmail", "buyer@example.test" }, { "BuyerNotificationPreference", "All" },
                { "SellerEmail", "seller@example.test" }, { "SellerNotificationPreference", "None" },
            },
            RelatedEntities = new Dictionary<string, string>
            {
                { "UserId", "user-1" }, { "FirstName", "Jane" }, { "LastName", "Doe" },
                { "EntrantFirstName", "Eve" }, { "EntrantLastName", "Entrant" }, { "LotteryClass", "Regular" },
                { "BuyerFirstName", "Bea" }, { "BuyerLastName", "Buyer" },
                { "SellerFirstName", "Sam" }, { "SellerLastName", "Seller" }, { "TeamAssignment", "Dark" },
            },
            MessageData = new Dictionary<string, string>
            {
                { "SessionDate", SessionDate.ToString("O") }, { "SessionUrl", SessionUrl },
                { "DrawDateTime", DrawDateTime.ToString("O") }, { "DrawOrderNames", "Jane Doe\n  John Roe \n\n" },
                { "PreviousPlayingStatus", "true" }, { "UpdatedPlayingStatus", "false" }, { "Note", "" },
                { "FormerTeamAssignment", "Light" }, { "NewTeamAssignment", "Dark" },
                { "PaymentMethodType", "Venmo" }, { "CreatedByName", "Admin User" },
                { "ConfirmationUrl", "https://example.test/confirm" }, { "ResetUrl", "https://example.test/reset" },
            },
            NotificationEmails = new List<string> { "a@example.test" },
        };
    }

    #region dispatch and dev queue

    [Theory]
    [InlineData("comms", 2, 2)]
    [InlineData("comms-dev", 1, 1)]
    public async Task ProcessMessageAsync_KeepsNotificationEmails_WhenNotDevOrSingleRecipient(string queueName, int recipients, int expected)
    {
        // Arrange
        using var env = new EnvironmentScope(("ServiceBusCommsQueueName", queueName));
        var message = CreateMessage("Unknown");
        message.NotificationEmails = Enumerable.Range(0, recipients).Select(i => $"user{i}@example.test").ToList();

        // Act
        await CreateProcessor().ProcessMessageAsync(message);

        // Assert
        message.NotificationEmails.Should().HaveCount(expected);
        message.NotificationEmails.Should().NotContain("alert@example.test");
    }

    [Fact]
    public async Task ProcessMessageAsync_ReplacesNotificationEmailsWithAlertEmail_OnDevQueue()
    {
        // Arrange
        using var env = new EnvironmentScope(("ServiceBusCommsQueueName", "comms-dev"));
        var message = CreateMessage("Unknown");
        message.NotificationEmails = ["one@example.test", "two@example.test"];

        // Act
        await CreateProcessor().ProcessMessageAsync(message);

        // Assert
        message.NotificationEmails.Should().Equal("alert@example.test");
    }

    [Fact]
    public async Task ProcessMessageAsync_HandlesNullNotificationEmails_OnDevQueue()
    {
        // Arrange
        using var env = new EnvironmentScope(("ServiceBusCommsQueueName", "comms-dev"));
        var message = CreateMessage("Unknown");
        message.NotificationEmails = null!;

        // Act
        await CreateProcessor().ProcessMessageAsync(message);

        // Assert
        message.NotificationEmails.Should().BeNull();
    }

    [Fact]
    public async Task ProcessMessageAsync_PostsGenericMessageToTelegram_ForUnknownType()
    {
        // Arrange
        var message = CreateMessage("SomethingNew");

        // Act
        await CreateProcessor().ProcessMessageAsync(message);

        // Assert
        _channelMessages.Should().ContainSingle();
        _channelMessages[0].Should().StartWith("SomethingNew Received\r\n\r\nCommunicationMethod:\r\n{");
        _channelMessages[0].Should().Contain("MessageData:\r\n").And.Contain("RelatedEntities:\r\n").And.Contain("\"PaymentMethodType\": \"Venmo\"");
        _commsHandler.Invocations.Should().BeEmpty();
    }

    #endregion

    #region telegram-only user messages

    [Theory]
    [InlineData("AddedPaymentMethod", "Jane Doe Added Payment Method Type Venmo")]
    [InlineData("SaveUser", "Jane Doe Saved User Preferences")]
    [InlineData("PhotoUploaded", "Jane Doe Uploaded Photo")]
    [InlineData("SignedIn", "Jane Doe Signed In")]
    public async Task ProcessMessageAsync_PostsTelegramMessage_ForUserEvents(string type, string expected)
    {
        // Act
        await CreateProcessor().ProcessMessageAsync(CreateMessage(type));

        // Assert
        _channelMessages.Should().Equal(expected);
        _commsHandler.Invocations.Should().BeEmpty();
    }

    #endregion

    #region messages that email

    [Fact]
    public async Task ProcessMessageAsync_ForgotPassword_PostsTelegramAndSendsEmail()
    {
        // Act
        await CreateProcessor().ProcessMessageAsync(CreateMessage("ForgotPassword"));

        // Assert
        _channelMessages.Should().Equal("Jane Doe Invoked Forgot Password");
        _commsHandler.Verify(h => h.SendForgotPasswordEmail("user@example.test", "user-1", "Jane", "Doe", "https://example.test/reset"), Times.Once);
    }

    [Fact]
    public async Task ProcessMessageAsync_RegisterConfirmation_PostsTelegramAndSendsEmail()
    {
        // Act
        await CreateProcessor().ProcessMessageAsync(CreateMessage("RegisterConfirmation"));

        // Assert
        _channelMessages.Should().Equal("Jane Doe Registered");
        _commsHandler.Verify(h => h.SendRegistrationConfirmationEmail("user@example.test", "user-1", "Jane", "Doe", "https://example.test/confirm"), Times.Once);
    }

    [Fact]
    public async Task ProcessMessageAsync_CreateSession_SendsEmailsWithoutTelegram()
    {
        // Arrange
        var message = CreateMessage("CreateSession");

        // Act
        await CreateProcessor().ProcessMessageAsync(message);

        // Assert
        _channelMessages.Should().BeEmpty();
        _commsHandler.Verify(h => h.SendCreateSessionEmails(message.NotificationEmails, SessionDate, SessionUrl, "", "Admin User"), Times.Once);
    }

    [Fact]
    public async Task ProcessMessageAsync_AddedToRoster_PostsTelegramAndSendsEmails()
    {
        // Arrange
        var message = CreateMessage("AddedToRoster");

        // Act
        await CreateProcessor().ProcessMessageAsync(message);

        // Assert
        _channelMessages.Should().Equal($"Session: {SessionDateText}. Jane Doe Added to Roster");
        _commsHandler.Verify(h => h.SendAddedToRosterEmails("user@example.test", NotificationPreference.All, message.NotificationEmails, SessionDate, SessionUrl, "Jane", "Doe"), Times.Once);
    }

    [Fact]
    public async Task ProcessMessageAsync_DeletedFromRoster_PostsTelegramAndSendsEmails()
    {
        // Arrange
        var message = CreateMessage("DeletedFromRoster");

        // Act
        await CreateProcessor().ProcessMessageAsync(message);

        // Assert
        _channelMessages.Should().Equal($"Session: {SessionDateText}. Jane Doe Removed from Roster.");
        _commsHandler.Verify(h => h.SendDeletedFromRosterEmails("user@example.test", NotificationPreference.All, message.NotificationEmails, SessionDate, SessionUrl, "Jane", "Doe"), Times.Once);
    }

    [Fact]
    public async Task ProcessMessageAsync_TeamAssignmentChange_PostsTelegramAndSendsEmails()
    {
        // Arrange
        var message = CreateMessage("TeamAssignmentChange");

        // Act
        await CreateProcessor().ProcessMessageAsync(message);

        // Assert
        _channelMessages.Should().Equal($"Session: {SessionDateText}. Jane Doe - Team Assignment Change from Light to Dark.");
        _commsHandler.Verify(h => h.SendTeamAssignmentChangeEmail("user@example.test", NotificationPreference.All, message.NotificationEmails, SessionDate, SessionUrl, "Jane", "Doe", "Light", "Dark"), Times.Once);
    }

    [Fact]
    public async Task ProcessMessageAsync_AddedToBuyQueue_PostsTelegramAndSendsEmails()
    {
        // Arrange
        var message = CreateMessage("AddedToBuyQueue");

        // Act
        await CreateProcessor().ProcessMessageAsync(message);

        // Assert
        _channelMessages.Should().Equal($"Session: {SessionDateText}. Bea Buyer Added to Buy Queue.");
        _commsHandler.Verify(h => h.SendAddedToBuyQueueEmails("buyer@example.test", NotificationPreference.All, message.NotificationEmails, SessionDate, SessionUrl, "Bea", "Buyer"), Times.Once);
    }

    [Fact]
    public async Task ProcessMessageAsync_AddedToSellQueue_PostsTelegramAndSendsEmails()
    {
        // Arrange
        var message = CreateMessage("AddedToSellQueue");

        // Act
        await CreateProcessor().ProcessMessageAsync(message);

        // Assert
        _channelMessages.Should().Equal($"Session: {SessionDateText}. Sam Seller Added to Sell Queue.");
        _commsHandler.Verify(h => h.SendAddedToSellQueueEmails("seller@example.test", NotificationPreference.None, message.NotificationEmails, SessionDate, SessionUrl, "Sam", "Seller"), Times.Once);
    }

    [Fact]
    public async Task ProcessMessageAsync_BoughtSpotFromSeller_PostsTelegramAndSendsEmails()
    {
        // Arrange
        var message = CreateMessage("BoughtSpotFromSeller");

        // Act
        await CreateProcessor().ProcessMessageAsync(message);

        // Assert
        _channelMessages.Should().Equal($"Session: {SessionDateText}. Bea Buyer BOUGHT Spot from Sam Seller. Team Assignment: Dark.");
        _commsHandler.Verify(h => h.SendBuyerSellerMatchedEmails("buyer@example.test", NotificationPreference.All, "seller@example.test", NotificationPreference.None,
            message.NotificationEmails, SessionDate, SessionUrl, "Bea", "Buyer", "Sam", "Seller", "Dark"), Times.Once);
    }

    [Fact]
    public async Task ProcessMessageAsync_SoldSpotToBuyer_PostsTelegramAndSendsEmails()
    {
        // Arrange
        var message = CreateMessage("SoldSpotToBuyer");

        // Act
        await CreateProcessor().ProcessMessageAsync(message);

        // Assert
        _channelMessages.Should().Equal($"Session: {SessionDateText}. Sam Seller SOLD Spot to Bea Buyer.");
        _commsHandler.Verify(h => h.SendBuyerSellerMatchedEmails("buyer@example.test", NotificationPreference.All, "seller@example.test", NotificationPreference.None,
            message.NotificationEmails, SessionDate, SessionUrl, "Bea", "Buyer", "Sam", "Seller", "Dark"), Times.Once);
    }

    [Fact]
    public async Task ProcessMessageAsync_CancelledBuyQueuePosition_PostsTelegramAndSendsEmails()
    {
        // Arrange
        var message = CreateMessage("CancelledBuyQueuePosition");

        // Act
        await CreateProcessor().ProcessMessageAsync(message);

        // Assert
        _channelMessages.Should().Equal($"Session: {SessionDateText}. Bea Buyer Cancelled Buy Request.");
        _commsHandler.Verify(h => h.SendCancelledBuyQueueEmails("buyer@example.test", NotificationPreference.All, message.NotificationEmails, SessionDate, SessionUrl, "Bea", "Buyer"), Times.Once);
    }

    [Fact]
    public async Task ProcessMessageAsync_CancelledSellQueuePosition_PostsTelegramAndSendsEmails()
    {
        // Arrange
        var message = CreateMessage("CancelledSellQueuePosition");

        // Act
        await CreateProcessor().ProcessMessageAsync(message);

        // Assert
        _channelMessages.Should().Equal($"Session: {SessionDateText}. Sam Seller Cancelled Sell Request.");
        _commsHandler.Verify(h => h.SendCancelledSellQueueEmails("seller@example.test", NotificationPreference.None, message.NotificationEmails, SessionDate, SessionUrl, "Sam", "Seller"), Times.Once);
    }

    [Theory]
    [InlineData("true", "false", "", "playing", "not playing", "")]
    [InlineData("false", "true", "Injured", "not playing", "playing", " - Injured")]
    public async Task ProcessMessageAsync_PlayingStatusChange_PostsTelegramAndSendsEmails(string previous, string updated, string note, string previousText, string updatedText, string noteSuffix)
    {
        // Arrange
        var message = CreateMessage("PlayingStatusChange");
        message.MessageData["PreviousPlayingStatus"] = previous;
        message.MessageData["UpdatedPlayingStatus"] = updated;
        message.MessageData["Note"] = note;

        // Act
        await CreateProcessor().ProcessMessageAsync(message);

        // Assert
        _channelMessages.Should().Equal($"Session: {SessionDateText}. Jane Doe - Playing Status Changed from {previousText} to {updatedText}.{noteSuffix}");
        _commsHandler.Verify(h => h.SendProcessPlayingStatusChangeEmail("user@example.test", NotificationPreference.All, message.NotificationEmails, SessionDate, SessionUrl, "Jane", "Doe", previousText, updatedText), Times.Once);
    }

    [Fact]
    public async Task ProcessMessageAsync_LotteryEntered_PostsTelegramAndSendsEmails()
    {
        // Arrange
        var message = CreateMessage("LotteryEntered");

        // Act
        await CreateProcessor().ProcessMessageAsync(message);

        // Assert
        _channelMessages.Should().Equal($"Session: {SessionDateText}. Eve Entrant entered the Regular lottery. Draw at {DrawDateTime.ToString("dddd, MM/dd/yyyy, HH:mm")}.");
        _commsHandler.Verify(h => h.SendLotteryEnteredEmails("entrant@example.test", NotificationPreference.OnlyMyBuySell, message.NotificationEmails, SessionDate, SessionUrl, "Eve", "Entrant", "Regular", DrawDateTime), Times.Once);
    }

    [Fact]
    public async Task ProcessMessageAsync_LotteryDrawCompleted_PostsTelegramAndSendsTrimmedDrawOrder()
    {
        // Arrange
        var message = CreateMessage("LotteryDrawCompleted");
        ICollection<string>? drawnNames = null;
        _commsHandler.Setup(h => h.SendLotteryDrawCompletedEmails(It.IsAny<ICollection<string>>(), It.IsAny<DateTime>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<ICollection<string>>()))
            .Callback<ICollection<string>, DateTime, string, string, ICollection<string>>((_, _, _, _, names) => drawnNames = names)
            .Returns(Task.CompletedTask);

        // Act
        await CreateProcessor().ProcessMessageAsync(message);

        // Assert
        _channelMessages.Should().Equal($"Session: {SessionDateText}. Regular lottery draw completed. Order: Jane Doe, John Roe.");
        _commsHandler.Verify(h => h.SendLotteryDrawCompletedEmails(message.NotificationEmails, SessionDate, SessionUrl, "Regular", It.IsAny<ICollection<string>>()), Times.Once);
        drawnNames.Should().Equal("Jane Doe", "John Roe");
    }

    #endregion

    #region validation failures

    [Theory]
    [InlineData("AddedPaymentMethod", "MessageData", "PaymentMethodType")]
    [InlineData("SaveUser", "CommunicationMethod", "Email")]
    [InlineData("ForgotPassword", "MessageData", "ResetUrl")]
    [InlineData("PhotoUploaded", "CommunicationMethod", "Email")]
    [InlineData("RegisterConfirmation", "MessageData", "ConfirmationUrl")]
    [InlineData("SignedIn", "CommunicationMethod", "Email")]
    [InlineData("CreateSession", "MessageData", "CreatedByName")]
    [InlineData("AddedToRoster", "CommunicationMethod", "Email")]
    [InlineData("DeletedFromRoster", "CommunicationMethod", "Email")]
    [InlineData("TeamAssignmentChange", "MessageData", "NewTeamAssignment")]
    [InlineData("AddedToBuyQueue", "CommunicationMethod", "BuyerEmail")]
    [InlineData("AddedToSellQueue", "CommunicationMethod", "SellerEmail")]
    [InlineData("BoughtSpotFromSeller", "CommunicationMethod", "BuyerEmail")]
    [InlineData("SoldSpotToBuyer", "CommunicationMethod", "SellerEmail")]
    [InlineData("CancelledBuyQueuePosition", "CommunicationMethod", "BuyerEmail")]
    [InlineData("CancelledSellQueuePosition", "CommunicationMethod", "SellerEmail")]
    [InlineData("PlayingStatusChange", "MessageData", "Note")]
    [InlineData("LotteryEntered", "MessageData", "DrawDateTime")]
    [InlineData("LotteryDrawCompleted", "MessageData", "DrawOrderNames")]
    public async Task ProcessMessageAsync_Throws_WhenRequiredDataMissing(string type, string section, string key)
    {
        // Arrange
        var message = CreateMessage(type);
        var dictionary = section switch
        {
            "CommunicationMethod" => message.CommunicationMethod,
            "RelatedEntities" => message.RelatedEntities,
            _ => message.MessageData,
        };
        dictionary.Remove(key);

        // Act
        var act = () => CreateProcessor().ProcessMessageAsync(message);

        // Assert
        await act.Should().ThrowAsync<ArgumentException>().WithMessage("Required data missing for *");
        _channelMessages.Should().BeEmpty();
        _commsHandler.Invocations.Should().BeEmpty();
    }

    [Fact]
    public void ValidateBuyerMessage_DefaultsTeamAssignmentToTbd_WhenInvalid()
    {
        // Arrange
        var message = CreateMessage("AddedToBuyQueue");
        message.CommunicationMethod["BuyerNotificationPreference"] = "NotAPreference";

        // Act
        var valid = CreateProcessor().ValidateBuyerMessage(message, out _, out _, out _, out _, out var teamAssignment);

        // Assert
        valid.Should().BeFalse();
        teamAssignment.Should().Be(TeamAssignment.TBD.ToString());
    }

    [Fact]
    public void ValidateSellerMessage_DefaultsTeamAssignmentToTbd_WhenInvalid()
    {
        // Arrange
        var message = CreateMessage("AddedToSellQueue");
        message.RelatedEntities.Remove("TeamAssignment");

        // Act
        var valid = CreateProcessor().ValidateSellerMessage(message, out _, out _, out _, out _, out var teamAssignment);

        // Assert
        valid.Should().BeFalse();
        teamAssignment.Should().Be(TeamAssignment.TBD.ToString());
    }

    [Fact]
    public void ValidateLotteryEntered_ResetsOutputs_WhenInvalid()
    {
        // Arrange
        var message = CreateMessage("LotteryEntered");
        message.MessageData["DrawDateTime"] = "not a date";

        // Act
        var valid = CreateProcessor().ValidateLotteryEntered(message, out var email, out var preference, out var firstName, out _, out _, out var sessionDate, out _, out var drawDateTime);

        // Assert
        valid.Should().BeFalse();
        email.Should().BeEmpty();
        preference.Should().Be(NotificationPreference.None);
        firstName.Should().BeEmpty();
        sessionDate.Should().Be(DateTime.MinValue);
        drawDateTime.Should().Be(DateTime.MinValue);
    }

    #endregion
}
