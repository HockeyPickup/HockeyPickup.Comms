using HockeyPickup.Comms.Services;
using HockeyPickup.Comms.Tests.Helpers;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Text;

namespace HockeyPickup.Comms.Tests;

public class CheckCalendarFunctionTests : IDisposable
{
    private const string UpdateSubject = "Hockey Pickup - Calendar Update Detected";
    private const string ExceptionSubject = "Hockey Pickup - Calendar Monitor Exception";
    private const string LocalIcsFile = "tspc.ics";
    private const string LocalStateFile = "calendar_state.txt";

    private readonly string _home = Path.Combine(Path.GetTempPath(), $"comms-tests-{Guid.NewGuid():N}");
    private readonly EnvironmentScope _env;
    private readonly Mock<ICommsHandler> _commsHandler = new();
    private readonly List<(string Subject, string Body)> _emails = [];

    public CheckCalendarFunctionTests()
    {
        Directory.CreateDirectory(_home);
        _env = new EnvironmentScope(("CalendarUrl", "https://calendar.example.test/tspc.ics"), ("HOME", _home));
        _commsHandler.Setup(h => h.SendRawContentEmail(It.IsAny<string>(), It.IsAny<string>()))
            .Callback<string, string>((subject, body) => _emails.Add((subject, body)))
            .Returns(Task.CompletedTask);
    }

    public void Dispose()
    {
        _env.Dispose();
        Directory.Delete(_home, recursive: true);
        File.Delete(LocalIcsFile);
        File.Delete(LocalStateFile);
    }

    private string StateFilePath => Path.Combine(_home, "site", "data", "calendar_state.txt");

    private CheckCalendarFunction CreateFunction(FakeHttpMessageHandler handler)
    {
        return new CheckCalendarFunction(NullLoggerFactory.Instance, _commsHandler.Object, () => handler);
    }

    private static FakeHttpMessageHandler Serving(string ics)
    {
        return new FakeHttpMessageHandler(HttpStatusCode.OK, ics);
    }

    private record Event(string Uid, string Summary, DateTime StartUtc, double Hours = 1.5, string Location = "Rink", string Description = "Pickup");

    private static string Ics(params Event[] events)
    {
        var sb = new StringBuilder("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//HockeyPickup//Tests//EN\r\n");
        foreach (var e in events)
        {
            sb.Append("BEGIN:VEVENT\r\n")
              .Append($"UID:{e.Uid}\r\n")
              .Append($"DTSTAMP:{DateTime.UtcNow:yyyyMMdd'T'HHmmss'Z'}\r\n")
              .Append($"DTSTART:{e.StartUtc:yyyyMMdd'T'HHmmss'Z'}\r\n")
              .Append($"DTEND:{e.StartUtc.AddHours(e.Hours):yyyyMMdd'T'HHmmss'Z'}\r\n")
              .Append($"SUMMARY:{e.Summary}\r\n")
              .Append($"LOCATION:{e.Location}\r\n")
              .Append($"DESCRIPTION:{e.Description}\r\n")
              .Append("END:VEVENT\r\n");
        }
        return sb.Append("END:VCALENDAR\r\n").ToString();
    }

    private static DateTime Future(int days)
    {
        var date = DateTime.UtcNow.Date.AddDays(days);
        return new DateTime(date.Year, date.Month, date.Day, 3, 0, 0, DateTimeKind.Utc);
    }

    private static int Occurrences(string text, string value)
    {
        return (text.Length - text.Replace(value, string.Empty).Length) / value.Length;
    }

    [Fact]
    public async Task RunAsync_RecordsInitialState_FromHttpCalendar()
    {
        // Arrange
        var handler = Serving(Ics(
            new Event("past", "John Bryan Pickup", DateTime.UtcNow.AddDays(-3)),
            new Event("other", "Figure Skating", Future(2)),
            new Event("keep", "John Bryan Pickup", Future(3))));

        // Act
        await CreateFunction(handler).RunAsync(null!);

        // Assert
        handler.Requests.Should().ContainSingle().Which.RequestUri.Should().Be(new Uri("https://calendar.example.test/tspc.ics"));
        _emails.Should().Equal((UpdateSubject, "Initial state loaded."));
        var state = await File.ReadAllTextAsync(StateFilePath);
        state.Should().Contain("UID:keep").And.NotContain("UID:past").And.NotContain("UID:other");
    }

    [Fact]
    public async Task RunAsync_SendsNoEmail_WhenCalendarUnchanged()
    {
        // Arrange
        var ics = Ics(new Event("keep", "John Bryan Pickup", Future(3)));
        await CreateFunction(Serving(ics)).RunAsync(new TimerInfo());
        _emails.Clear();

        // Act
        await CreateFunction(Serving(ics)).RunAsync(new TimerInfo { ScheduleStatus = new ScheduleStatus() });

        // Assert
        _emails.Should().BeEmpty();
    }

    [Fact]
    public async Task RunAsync_ReportsAddedChangedAndRemovedEvents()
    {
        // Arrange: previous state, including events the filter must ignore (past, and not John Bryan)
        Directory.CreateDirectory(Path.GetDirectoryName(StateFilePath)!);
        await File.WriteAllTextAsync(StateFilePath, Ics(
            new Event("past", "John Bryan Pickup", DateTime.UtcNow.AddDays(-3)),
            new Event("other", "Figure Skating", Future(2)),
            new Event("same", "John Bryan Same", Future(3)),
            new Event("weekly", "John Bryan Weekly", Future(4)),
            new Event("start", "John Bryan Start", Future(5)),
            new Event("end", "John Bryan End", Future(6)),
            new Event("location", "John Bryan Location", Future(7)),
            new Event("description", "John Bryan Description", Future(8)),
            new Event("removed", "John Bryan Removed", Future(9))));
        var handler = Serving(Ics(
            new Event("same", "John Bryan Same", Future(3)),
            new Event("weekly", "John Bryan Weekly", Future(4)),
            new Event("weekly-next", "John Bryan Weekly", Future(11)),
            new Event("start", "John Bryan Start", Future(5).AddHours(1)),
            new Event("end", "John Bryan End", Future(6), Hours: 2),
            new Event("location", "John Bryan Location", Future(7), Location: "Other Rink"),
            new Event("description", "John Bryan Description", Future(8), Description: "Moved"),
            new Event("added", "John Bryan Added", Future(10))));

        // Act
        await CreateFunction(handler).RunAsync(new TimerInfo());

        // Assert
        var (subject, body) = _emails.Should().ContainSingle().Subject;
        subject.Should().Be(UpdateSubject);
        body.Should().NotContain("\n");
        Occurrences(body, "Event Added:").Should().Be(2);
        Occurrences(body, "Event Changed:").Should().Be(4);
        Occurrences(body, "Event Removed:").Should().Be(1);
        body.Should().Contain("Summary: John Bryan Added").And.Contain("Summary: John Bryan Removed")
            .And.Contain("Location: Other Rink").And.Contain("Description: Moved")
            .And.NotContain("John Bryan Same").And.NotContain("Figure Skating");
    }

    [Fact]
    public async Task RunAsync_PrefersLocalIcsFile_OverHttp()
    {
        // Arrange
        await File.WriteAllTextAsync(LocalIcsFile, Ics(new Event("local", "John Bryan Local", Future(3))));
        var handler = Serving("unused");

        // Act
        await CreateFunction(handler).RunAsync(new TimerInfo());

        // Assert
        handler.Requests.Should().BeEmpty();
        (await File.ReadAllTextAsync(StateFilePath)).Should().Contain("UID:local");
    }

    [Fact]
    public async Task RunAsync_UsesLocalStateFile_WhenNotOnAzure()
    {
        // Arrange
        using var env = new EnvironmentScope(("HOME", null));

        // Act
        await CreateFunction(Serving(Ics(new Event("keep", "John Bryan Pickup", Future(3))))).RunAsync(new TimerInfo());

        // Assert
        File.Exists(LocalStateFile).Should().BeTrue();
        _emails.Should().Equal((UpdateSubject, "Initial state loaded."));
    }

    [Fact]
    public async Task RunAsync_SendsExceptionEmail_WhenDataDirectoryCannotBeCreated()
    {
        // Arrange: a file named "site" blocks both the data directory and the fallback path
        await File.WriteAllTextAsync(Path.Combine(_home, "site"), "not a directory");

        // Act
        await CreateFunction(Serving(Ics(new Event("keep", "John Bryan Pickup", Future(3))))).RunAsync(new TimerInfo());

        // Assert
        _emails.Should().ContainSingle().Which.Subject.Should().Be(ExceptionSubject);
    }

    [Fact]
    public async Task RunAsync_SendsExceptionEmail_WhenCalendarFetchFails()
    {
        // Arrange
        var handler = new FakeHttpMessageHandler(HttpStatusCode.InternalServerError, "error");

        // Act
        await CreateFunction(handler).RunAsync(new TimerInfo());

        // Assert
        _emails.Should().ContainSingle().Which.Subject.Should().Be(ExceptionSubject);
    }

    [Fact]
    public async Task RunHttpAsync_ReturnsOkWithCapturedLog()
    {
        // Arrange
        var handler = Serving(Ics(new Event("keep", "John Bryan Pickup", Future(3))));

        // Act
        var response = (FakeHttpResponseData) await CreateFunction(handler).RunHttpAsync(new FakeHttpRequestData());

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("Content-Type").Should().Equal("text/plain; charset=utf-8");
        var body = response.ReadBody();
        body.Should().StartWith("Function executed successfully.\n\nLog:\n");
        body.Should().Contain("I: HTTP trigger function executed.").And.Contain($"I: Created directory: {Path.Combine(_home, "site", "data")}");
    }

    [Fact]
    public void PublicConstructor_UsesDefaultHandler()
    {
        // Act
        var function = new CheckCalendarFunction(NullLoggerFactory.Instance, _commsHandler.Object);

        // Assert
        function.Should().NotBeNull();
    }
}
