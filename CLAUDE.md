# HockeyPickup.Comms — Repo Conventions

## Stack
.NET 11 Azure Functions, **isolated worker model**. Service Bus trigger (`ProcessCommsMessage`) + timer triggers. Email via `EmailService` with `.txt`/HTML templates; Telegram via `TelegramBot`.

## Patterns to follow
- **Message handling**: `MessageProcessor.ProcessMessageAsync` dispatches on `message.Metadata["Type"]` in a switch; unknown types fall through to `ProcessGenericMessage`, which posts the raw message to the Telegram channel. Each type has a handler that throws `ArgumentException` when validation fails, plus a `Validate<Type>` method that extracts required `MessageData` keys via `out` params and fails gracefully (see `ValidateAddedPaymentMethod`). New message types must follow this exact shape, including the Telegram channel notification convention used by other handlers.
- **Timer functions**: follow `CheckCalendarFunction` — `[TimerTrigger("cron")]` plus an HTTP-trigger twin (`AuthorizationLevel.Function`) for manual invocation, `InMemoryLoggerProvider` log capture returned in the HTTP response, exception emails via `ICommsHandler.SendRawContentEmail`.
- **Configuration**: env vars via `Environment.GetEnvironmentVariable` (e.g., `ServiceBusConnectionString`, `%ServiceBusCommsQueueName%`, `BaseApiUrl`). New settings follow the same pattern; never hardcode.
- **Email templates**: follow existing template files and `EmailService` usage; keep subject/body conventions consistent with current notifications.
- **Outbound HTTP to the Api**: base URL from `BaseApiUrl` env var; authenticate with the service key pattern; log request/outcome. Take the `HttpMessageHandler` through an internal constructor seam (see `ExecuteDueLotteriesFunction`) so tests can fake it.

## Tests
`HockeyPickup.Comms.Tests`: xUnit + Moq + FluentAssertions, same versions and Arrange/Act/Assert style as the Api. **Coverage must stay at 100% line AND 100% branch.** The gate is configured in the test csproj (the NSwag client `HockeyPickup.Api.cs` and generated `*.g.cs` are excluded; `Program` is `[ExcludeFromCodeCoverage]`) and runs in CI:

```
dotnet build
dotnet test HockeyPickup.Comms.Tests --no-build -p:CollectCoverage=true
```

- Tests never reach SendGrid, Telegram, the Api or the calendar feed. External calls go through `internal` constructor seams (`InternalsVisibleTo` the test project): `EmailService` takes an `ISendGridClient` factory and template loader; `TelegramBot`, `CheckCalendarFunction` and `ExecuteDueLotteriesFunction` take `HttpMessageHandler`s (`Helpers/FakeHttpMessageHandler`). Public constructors keep the production wiring, so DI is unchanged.
- `TelegramBot` tests drive the real Telegram.Bot client against a fake Bot API (polling, update dispatch, error handler); `SendChannelMessageAsync` is `virtual` so other tests use `Mock<TelegramBot>`.
- Configuration is read from process-wide env vars, so test parallelization is disabled (`AssemblyInfo.cs`) and tests set what they need with `Helpers/EnvironmentScope`.
- A new message type needs a dispatch test, a validation-failure row in `ProcessMessageAsync_Throws_WhenRequiredDataMissing`, and its `CommsHandler` method in the `PreferenceCases` (or its own tests). A new template is covered by `SendEmailAsync_SendsEveryEmbeddedTemplate` once it is in the enum and embedded.
