#pragma warning disable CS8601 // Possible null reference assignment.
#pragma warning disable CS8603 // Possible null reference return.
#pragma warning disable CS8604 // Possible null reference argument.
#pragma warning disable CS8602 // Dereference of a possibly null reference.
#pragma warning disable CS4014 // Because this call is not awaited, execution of the current method continues before the call is completed
#pragma warning disable IDE0058 // Expression value is never used
#pragma warning disable CS0618 // Type or member is obsolete

using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Polling;
using System.Text.Json;

// TODO Localize this service, since it returns English messages to Telegram
// See local.settings.json for local settings and Azure Portal for production settings
namespace HockeyPickup.Comms.Services;

public class TelegramBot
{
    private static readonly string HelpText = "🏒 HockeyPickup API Bot enables you execute some commands on the API. Simply use / in this chat to see a list of commands. To view broadcast messages, be sure and join the HockeyPickup API Runtime Channel: https://t.me/{0}";

    // Seams: production passes null (the Telegram library's own HttpClient), the insecure handler factory, and a
    // wait handle that is never signalled, which keeps the bot receiving for the life of the process.
    private readonly HttpClient? _telegramHttpClient;
    private readonly Func<HttpMessageHandler> _apiHandlerFactory;
    private readonly WaitHandle _keepAlive;

    private HttpMessageHandler? httpClientHandler;
    private TelegramBotClient? botClient = null; // To connect to bot: https://t.me/HockeyPickupAPI_bot
    private string TelegramRuntimeChannel = string.Empty;
    private string BaseApiUrl = string.Empty;

    public TelegramBot() : this(null, InsecureHttpClientHandler.Create, new ManualResetEvent(false))
    {
        Init();
    }

    internal TelegramBot(HttpClient? telegramHttpClient, Func<HttpMessageHandler> apiHandlerFactory, WaitHandle keepAlive)
    {
        _telegramHttpClient = telegramHttpClient;
        _apiHandlerFactory = apiHandlerFactory;
        _keepAlive = keepAlive;
    }

    private static void LogInformation(string s)
    {
        // Would have preferred to use a _logger.LogInformation pattern here but had trouble getting Init() below
        // to not detach the _logger variable after the first await call. So for now using Console.WriteLine(), which is crude, but works
        Console.WriteLine(s);
    }

    public async Task Init()
    {
        if (botClient != null) // In case the function is called again, if it's initialized, don't do it again
            return;

        LogInformation("TelegramBot.Init()");

        using var cts = new CancellationTokenSource();

        // List of BotCommands
        var commands = new List<BotCommand>() {
            new() { Command = "help", Description = "📖 View summary of what the bot can do" },
            new() { Command = "health", Description = "🧑‍⚕️ Check the API health" },
        };

        // Get the Bot settings
        var botKey = Environment.GetEnvironmentVariable("TelegramBotKey");
        if (string.IsNullOrEmpty(botKey))
        {
            LogInformation("Error retrieving Telegram BotKey");
            return;
        }

        TelegramRuntimeChannel = Environment.GetEnvironmentVariable("TelegramRuntimeChannel");
        if (string.IsNullOrEmpty(TelegramRuntimeChannel))
        {
            LogInformation("Error retrieving TelegramRuntimeChannel");
            return;
        }

        BaseApiUrl = Environment.GetEnvironmentVariable("BaseApiUrl");
        if (string.IsNullOrEmpty(BaseApiUrl))
        {
            LogInformation("Error retrieving BaseApiUrl");
            return;
        }

        // Setup HttpClient requests to ignore Certificate errors
        httpClientHandler = _apiHandlerFactory();

        try
        {
            botClient = new TelegramBotClient(botKey, _telegramHttpClient);
        }
        catch (Exception e)
        {
            LogInformation($"Error creating Telegram BotClient: {e.Message}");
            return;
        }

        var testKey = await botClient.TestApi();
        if (!testKey)
        {
            LogInformation($"Error with Telegram Api Key - Failure to connect");
            return;
        }

        // StartReceiving does not block the caller thread. Receiving is done on the ThreadPool.
        var receiverOptions = new ReceiverOptions
        {
            AllowedUpdates = { } // receive all update types
        };

        try
        {
            // Inject the bot with these command options
            var commandStatus = botClient.SetMyCommands(commands, null, null, cts.Token);

            botClient.StartReceiving(HandleUpdateAsync, HandleErrorAsync, receiverOptions, cancellationToken: cts.Token);

            var me = await botClient.GetMe();

            LogInformation($"Start listening for @{me.Username}");

            // Disabling notification doesn't seem to work. Too many of these messages.
            //await SendChannelMessageAsync($"HockeyPickup API Bot Started: @{me.Username}", true);

            // This keeps it running
            _keepAlive.WaitOne();

            // Send cancellation request to stop bot
            cts.Cancel();
        }
        catch (Exception e)
        {
            LogInformation($"Error handling Telegram Bot Message: {e.Message}");
            return;
        }
    }

    private async Task HandleUpdateAsync(ITelegramBotClient botClient, Update update, CancellationToken cancellationToken)
    {
        // Only process Message updates: https://core.telegram.org/bots/api#message
        if (update.Type != UpdateType.Message)
            return;

        // Only process text messages
        if (update.Message!.Type != MessageType.Text)
            return;

        var chatId = update.Message.Chat.Id;

        var messageText = update.Message.Text;

        LogInformation($"Type: {update.Type} Received: '{messageText}' message in bot {chatId}.");

        var messageResponse = string.Empty;

        var command = messageText.ToLower().Split(' ').First();

        switch (command)
        {
            case "/help":
                {
                    messageResponse = string.Format(HelpText, TelegramRuntimeChannel);
                    break;
                }

            case "/health":
                {
                    messageResponse = await GetHealthAsync();
                    break;
                }

            default:
                {
                    break;
                }
        }

        if (messageResponse.Length > 0)
        {
            var _ = await SendMessageAsync(chatId: chatId, text: messageResponse, cancellationToken: cancellationToken);
            LogInformation($"Sent Message: {messageResponse}");
        }

        // Post command to global group channel
        await SendChannelMessageAsync($"Bot received command: {command} from user: @{update.Message.Chat.Username}");
    }

    private Task HandleErrorAsync(ITelegramBotClient botClient, Exception exception, CancellationToken cancellationToken)
    {
        var ErrorMessage = exception switch
        {
            ApiRequestException apiRequestException => $"Telegram API Error:\n[{apiRequestException.ErrorCode}]\n{apiRequestException.Message}",
            _ => exception.ToString()
        };

        LogInformation($"HandleErrorAsync() Error: {ErrorMessage}");

        return Task.CompletedTask;
    }

    private async Task<Message> SendMessageAsync(ChatId chatId, string text, CancellationToken cancellationToken, bool disableNotification = false)
    {
        try
        {
            return await botClient.SendMessage(chatId: chatId, text: text, parseMode: ParseMode.None, disableNotification: disableNotification, cancellationToken: cancellationToken);
        }
        catch (Exception e)
        {
            LogInformation($"Error sending Telegram Bot Message: {e.Message}");
            return null;
        }
    }

    public async virtual Task<Message> SendChannelMessageAsync(string text, bool disableNotification = false)
    {
        try
        {
            return await botClient.SendMessage(chatId: $"@{TelegramRuntimeChannel}", text: text, parseMode: ParseMode.None, disableNotification: disableNotification);
        }
        catch (Exception e)
        {
            LogInformation($"Error sending Telegram Channel Message: {e.Message}");
            return null;
        }
    }

    private async Task<string> GetHealthAsync()
    {
        try
        {
            var client = new HttpClient(httpClientHandler);

            var ret = await client.GetAsync($"{BaseApiUrl}/health");

            var result = await ret.Content.ReadAsStringAsync();

            var sresult = result.FormatJson();

            return sresult;
        }
        catch (Exception e)
        {
            return $"Error: {e.Message}";
        }
    }
}

public static class Extensions
{
    public static string FormatJson(this string json)
    {
        var options = new JsonSerializerOptions()
        {
            WriteIndented = true
        };

        var jsonElement = System.Text.Json.JsonSerializer.Deserialize<JsonElement>(json);

        return System.Text.Json.JsonSerializer.Serialize(jsonElement, options);
    }
}
#pragma warning restore CS8601 // Possible null reference assignment.
#pragma warning restore CS8603 // Possible null reference return.
#pragma warning restore CS8604 // Possible null reference argument.
#pragma warning restore CS8602 // Dereference of a possibly null reference.
#pragma warning restore CS4014 // Because this call is not awaited, execution of the current method continues before the call is completed
#pragma warning restore IDE0058 // Expression value is never used
#pragma warning restore CS0618 // Type or member is obsolete
