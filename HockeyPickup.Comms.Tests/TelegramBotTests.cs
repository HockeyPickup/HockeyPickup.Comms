using HockeyPickup.Comms.Services;
using HockeyPickup.Comms.Tests.Helpers;
using System.Net;
using System.Text;
using System.Text.Json;

namespace HockeyPickup.Comms.Tests;

// Drives the real Telegram.Bot client against an in-process fake of the Telegram Bot API, so polling, update
// dispatch and error handling run exactly as in production without touching api.telegram.org.
public class TelegramBotTests : IDisposable
{
    private const string Token = "123456:TEST-TOKEN";
    private const string Channel = "hockeypickup_test";
    private const string BaseApiUrl = "https://api.example.test";

    private readonly EnvironmentScope _env = new(("TelegramBotKey", Token), ("TelegramRuntimeChannel", Channel), ("BaseApiUrl", BaseApiUrl));
    private readonly ManualResetEvent _keepAlive = new(false);

    public void Dispose()
    {
        _keepAlive.Set();
        _keepAlive.Dispose();
        _env.Dispose();
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK)
    {
        return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private static string Method(HttpRequestMessage request)
    {
        return request.RequestUri!.Segments.Last();
    }

    private static HttpResponseMessage GetMeOk()
    {
        return Json("""{"ok":true,"result":{"id":123456,"is_bot":true,"first_name":"Bot","username":"test_bot"}}""");
    }

    private static HttpResponseMessage ApiError(int code, string description)
    {
        return Json($$"""{"ok":false,"error_code":{{code}},"description":"{{description}}"}""", (HttpStatusCode) code);
    }

    private static string TextMessage(int updateId, long chatId, string text)
    {
        return $$$"""{"update_id":{{{updateId}}},"message":{"message_id":{{{updateId}}},"date":0,"chat":{"id":{{{chatId}}},"type":"private","username":"player{{{chatId}}}"},"text":"{{{text}}}"}}""";
    }

    private TelegramBot CreateBot(FakeHttpMessageHandler telegram, FakeHttpMessageHandler? api = null)
    {
        return new TelegramBot(new HttpClient(telegram), () => api ?? new FakeHttpMessageHandler(HttpStatusCode.OK, "{}"), _keepAlive);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Condition not met in time");
            }
            await Task.Delay(20);
        }
    }

    private static List<(string ChatId, string Text)> SentMessages(FakeHttpMessageHandler telegram)
    {
        lock (telegram.Requests)
        {
            return telegram.Requests
                .Select((r, i) => (Request: r, Body: telegram.RequestBodies[i]))
                .Where(x => Method(x.Request) == "sendMessage")
                .Select(x =>
                {
                    using var doc = JsonDocument.Parse(x.Body);
                    return (doc.RootElement.GetProperty("chat_id").ToString(), doc.RootElement.GetProperty("text").GetString()!);
                })
                .ToList();
        }
    }

    [Fact]
    public async Task Init_ReceivesUpdates_AnswersCommandsAndPostsToChannel()
    {
        // Arrange
        var getUpdatesCalls = 0;
        var telegram = new FakeHttpMessageHandler(async request =>
        {
            switch (Method(request))
            {
                case "getMe":
                    return GetMeOk();
                case "setMyCommands":
                    return Json("""{"ok":true,"result":true}""");
                case "sendMessage":
                    var body = await request.Content!.ReadAsStringAsync();
                    return body.Contains("\"chat_id\":99")
                        ? ApiError(400, "Bad Request: chat not found")
                        : Json("""{"ok":true,"result":{"message_id":500,"date":0,"chat":{"id":1,"type":"private"},"text":"ok"}}""");
                case "getUpdates":
                    switch (Interlocked.Increment(ref getUpdatesCalls))
                    {
                        case 1:
                            return ApiError(409, "Conflict: other getUpdates request");
                        case 2:
                            throw new HttpRequestException("network down");
                        case 3:
                            return Json("{\"ok\":true,\"result\":[" + string.Join(",",
                                """{"update_id":1,"edited_message":{"message_id":1,"date":0,"chat":{"id":10,"type":"private"},"text":"/help"}}""",
                                """{"update_id":2,"message":{"message_id":2,"date":0,"chat":{"id":10,"type":"private"},"photo":[{"file_id":"f","file_unique_id":"u","width":1,"height":1}]}}""",
                                TextMessage(3, 10, "/Help"),
                                TextMessage(4, 10, "/health now"),
                                TextMessage(5, 10, "/unknown"),
                                TextMessage(6, 99, "/help"),
                                TextMessage(7, 11, "/health")) + "]}");
                        default:
                            await Task.Delay(50);
                            return Json("""{"ok":true,"result":[]}""");
                    }
                default:
                    return ApiError(404, "Not Found");
            }
        });
        var healthCalls = 0;
        var api = new FakeHttpMessageHandler(request =>
        {
            request.RequestUri.Should().Be(new Uri($"{BaseApiUrl}/health"));
            return Task.FromResult(Interlocked.Increment(ref healthCalls) == 1
                ? Json("""{"status":"Healthy"}""")
                : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("<html>down</html>") });
        });
        var bot = CreateBot(telegram, api);

        // Act
        var init = Task.Run(bot.Init);
        await WaitUntil(() => SentMessages(telegram).Count(m => m.ChatId == $"@{Channel}") == 5);
        _keepAlive.Set();
        await init;

        // Assert
        var sent = SentMessages(telegram);
        sent.Where(m => m.ChatId != $"@{Channel}").Select(m => m.ChatId).Should().Equal("10", "10", "99", "11");
        sent.Should().Contain(("10", string.Format("🏒 HockeyPickup API Bot enables you execute some commands on the API. Simply use / in this chat to see a list of commands. To view broadcast messages, be sure and join the HockeyPickup API Runtime Channel: https://t.me/{0}", Channel)));
        sent.Should().Contain(("10", "{\n  \"status\": \"Healthy\"\n}".Replace("\n", Environment.NewLine)));
        sent.Should().Contain(m => m.ChatId == "11" && m.Text.StartsWith("Error: "));
        sent.Where(m => m.ChatId == $"@{Channel}").Select(m => m.Text).Should().Equal(
            "Bot received command: /help from user: @player10",
            "Bot received command: /health from user: @player10",
            "Bot received command: /unknown from user: @player10",
            "Bot received command: /help from user: @player99",
            "Bot received command: /health from user: @player11");
        lock (telegram.Requests)
        {
            telegram.Requests.Should().Contain(r => Method(r) == "setMyCommands");
        }
    }

    [Fact]
    public async Task Init_DoesNothing_WhenAlreadyInitialized()
    {
        // Arrange
        var telegram = new FakeHttpMessageHandler(request => Task.FromResult(Method(request) switch
        {
            "getMe" => GetMeOk(),
            "getUpdates" => Json("""{"ok":true,"result":[]}"""),
            _ => Json("""{"ok":true,"result":true}"""),
        }));
        var bot = CreateBot(telegram);
        _keepAlive.Set();
        await Task.Run(bot.Init);
        var requestsAfterFirstInit = telegram.Requests.Count;

        // Act
        await bot.Init();

        // Assert
        telegram.Requests.Where(r => Method(r) == "getMe").Should().HaveCount(2);
        telegram.Requests.Skip(requestsAfterFirstInit).Should().NotContain(r => Method(r) == "getMe");
    }

    [Fact]
    public async Task Init_Stops_WhenApiKeyRejected()
    {
        // Arrange
        var telegram = new FakeHttpMessageHandler(_ => Task.FromResult(ApiError(401, "Unauthorized")));
        var bot = CreateBot(telegram);

        // Act
        await bot.Init();

        // Assert
        telegram.Requests.Select(Method).Should().Equal("getMe");
    }

    [Fact]
    public async Task Init_Stops_WhenStartupFailsAfterReceivingBegins()
    {
        // Arrange: TestApi succeeds, the follow-up GetMe fails; polling is parked so nothing else runs
        var getMeCalls = 0;
        var telegram = new FakeHttpMessageHandler(async request =>
        {
            switch (Method(request))
            {
                case "getMe":
                    return Interlocked.Increment(ref getMeCalls) == 1 ? GetMeOk() : ApiError(500, "Internal Server Error");
                case "getUpdates":
                    await Task.Delay(Timeout.Infinite);
                    return Json("""{"ok":true,"result":[]}""");
                default:
                    return Json("""{"ok":true,"result":true}""");
            }
        });
        var bot = CreateBot(telegram);

        // Act
        await Task.Run(bot.Init);

        // Assert
        getMeCalls.Should().Be(2);
    }

    [Theory]
    [InlineData(null, Channel, BaseApiUrl)]
    [InlineData(Token, null, BaseApiUrl)]
    [InlineData(Token, Channel, null)]
    [InlineData("not-a-token", Channel, BaseApiUrl)]
    public async Task Init_Stops_WhenConfigurationInvalid(string? token, string? channel, string? baseApiUrl)
    {
        // Arrange
        using var env = new EnvironmentScope(("TelegramBotKey", token), ("TelegramRuntimeChannel", channel), ("BaseApiUrl", baseApiUrl));
        var telegram = new FakeHttpMessageHandler(HttpStatusCode.OK, "{}");
        var bot = CreateBot(telegram);

        // Act
        await bot.Init();

        // Assert
        telegram.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task SendChannelMessageAsync_ReturnsNull_WhenBotNotInitialized()
    {
        // Arrange
        var bot = CreateBot(new FakeHttpMessageHandler(HttpStatusCode.OK, "{}"));

        // Act
        var result = await bot.SendChannelMessageAsync("hello");

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public void PublicConstructor_StartsInitWithoutConfiguration()
    {
        // Arrange
        using var env = new EnvironmentScope(("TelegramBotKey", null));

        // Act
        var bot = new TelegramBot();

        // Assert
        bot.Should().NotBeNull();
    }

    [Fact]
    public void FormatJson_IndentsJson()
    {
        // Act
        var formatted = """{"a":1,"b":[true]}""".FormatJson();

        // Assert
        formatted.Should().Be("{\n  \"a\": 1,\n  \"b\": [\n    true\n  ]\n}".Replace("\n", Environment.NewLine));
    }
}
