using Azure.Messaging.ServiceBus;
using HockeyPickup.Api;
using HockeyPickup.Comms.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace HockeyPickup.Comms.Tests;

public class CommsFunctionTests
{
    private readonly Mock<IMessageProcessor> _processor = new();
    private readonly Mock<TelegramBot> _telegramBot = new();
    private readonly CommsFunction _function;

    public CommsFunctionTests()
    {
        _function = new CommsFunction(_processor.Object, NullLogger<CommsFunction>.Instance, _telegramBot.Object);
    }

    [Fact]
    public async Task Run_ForwardsBodyToTelegram_WhenMessageHasNoSubject()
    {
        // Arrange
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString("Api started"));

        // Act
        await _function.Run(message);

        // Assert
        _telegramBot.Verify(t => t.SendChannelMessageAsync("Api started", false), Times.Once);
        _processor.Verify(p => p.ProcessMessageAsync(It.IsAny<ServiceBusCommsMessage>()), Times.Never);
    }

    [Fact]
    public async Task Run_DeserializesAndProcessesCommsMessage_WhenMessageHasSubject()
    {
        // Arrange
        var body = BinaryData.FromString("""{"Metadata":{"Type":"SignedIn"},"MessageData":{"Key":"Value"}}""");
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(body: body, subject: "SignedIn");
        ServiceBusCommsMessage? processed = null;
        _processor.Setup(p => p.ProcessMessageAsync(It.IsAny<ServiceBusCommsMessage>())).Callback<ServiceBusCommsMessage>(m => processed = m).Returns(Task.CompletedTask);

        // Act
        await _function.Run(message);

        // Assert
        processed.Should().NotBeNull();
        processed!.Metadata["Type"].Should().Be("SignedIn");
        processed.MessageData["Key"].Should().Be("Value");
        _telegramBot.Verify(t => t.SendChannelMessageAsync(It.IsAny<string>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task Run_Rethrows_WhenProcessingFails()
    {
        // Arrange
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString("{}"), subject: "Anything");
        _processor.Setup(p => p.ProcessMessageAsync(It.IsAny<ServiceBusCommsMessage>())).ThrowsAsync(new ArgumentException("bad message"));

        // Act
        var act = () => _function.Run(message);

        // Assert
        await act.Should().ThrowAsync<ArgumentException>().WithMessage("bad message");
    }
}
