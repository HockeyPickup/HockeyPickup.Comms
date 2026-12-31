using Microsoft.Extensions.Logging;

namespace HockeyPickup.Comms.Tests;

public class MemoryLoggerTests
{
    [Fact]
    public void InMemoryLoggerProvider_GetLogs_ReturnsEntriesFromEveryCategoryPrefixedWithLevel()
    {
        // Arrange
        var provider = new InMemoryLoggerProvider();
        var first = provider.CreateLogger("First");
        var second = provider.CreateLogger("Second");

        // Act
        first.LogInformation("hello");
        second.LogError("boom");
        provider.CreateLogger("First").LogWarning("again");

        // Assert
        provider.GetLogs().Split(Environment.NewLine).Should().BeEquivalentTo("I: hello", "W: again", "E: boom");
    }

    [Fact]
    public void InMemoryLoggerProvider_CreateLogger_ReusesLoggerPerCategory()
    {
        // Arrange
        var provider = new InMemoryLoggerProvider();

        // Act
        var a = provider.CreateLogger("Category");
        var b = provider.CreateLogger("Category");

        // Assert
        a.Should().BeSameAs(b);
    }

    [Fact]
    public void InMemoryLoggerProvider_Dispose_ClearsLogs()
    {
        // Arrange
        var provider = new InMemoryLoggerProvider();
        provider.CreateLogger("Category").LogInformation("hello");

        // Act
        provider.Dispose();

        // Assert
        provider.GetLogs().Should().BeEmpty();
    }

    [Fact]
    public void InMemoryLogger_IsAlwaysEnabledAndHasNoScope()
    {
        // Arrange
        var logger = new InMemoryLogger("Category");

        // Act
        var scope = logger.BeginScope("scope");

        // Assert
        scope.Should().BeNull();
        logger.IsEnabled(LogLevel.Trace).Should().BeTrue();
        logger.IsEnabled(LogLevel.Critical).Should().BeTrue();
    }

    [Fact]
    public void ForwardingLoggerProvider_CreateLogger_DelegatesToFactory()
    {
        // Arrange
        var expected = new Mock<ILogger>().Object;
        var factory = new Mock<ILoggerFactory>();
        factory.Setup(f => f.CreateLogger("Category")).Returns(expected);
        var provider = new ForwardingLoggerProvider(factory.Object);

        // Act
        var logger = provider.CreateLogger("Category");
        provider.Dispose();

        // Assert
        logger.Should().BeSameAs(expected);
    }
}
