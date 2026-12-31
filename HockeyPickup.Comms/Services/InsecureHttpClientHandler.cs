namespace HockeyPickup.Comms.Services;

// Outbound calls to the Api ignore certificate errors so localhost works during development
// (shared by TelegramBot and ExecuteDueLotteriesFunction).
public static class InsecureHttpClientHandler
{
    public static HttpMessageHandler Create()
    {
        return new HttpClientHandler
        {
            ClientCertificateOptions = ClientCertificateOption.Manual,
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
        };
    }
}
