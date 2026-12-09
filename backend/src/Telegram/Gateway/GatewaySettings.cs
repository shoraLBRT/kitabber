using System.Text.RegularExpressions;
using Platform.Configuration;
using Platform.Telegram.Gateway.BotApi;
using Platform.Telegram.Gateway.Fake;

namespace Platform.Telegram.Gateway;

/// <summary>Where the updates come from: <c>Telegram:Gateway:Provider</c> in configuration.</summary>
public enum GatewayProvider
{
    /// <summary>The bridge's bot through the Bot API, the default.</summary>
    BotApi,

    /// <summary>The recorded scenarios, for development and tests: Telegram is not called.</summary>
    Fake,
}

/// <summary>The settings of the gateway (ADR-0236); each is described in docs/CONFIG.md.</summary>
public static partial class GatewaySettings
{
    public const string ProviderKey = "Telegram:Gateway:Provider";
    public const string BotTokenKey = "Telegram:Gateway:BotToken";
    public const string ApiUrlKey = "Telegram:Gateway:ApiUrl";
    public const string ScenariosKey = "Telegram:Gateway:Scenarios";
    public const string FilesFolderKey = "Telegram:Gateway:FilesFolder";

    public const string DefaultApiUrl = "https://api.telegram.org";

    public static IReadOnlyList<Setting> All { get; } =
    [
        new(ProviderKey, "where the updates come from: BotApi, or Fake for the recorded scenarios")
        {
            Default = nameof(GatewayProvider.BotApi),
            AllowedValues = Enum.GetNames<GatewayProvider>(),
        },
        new(BotTokenKey, "token of the bridge's bot (123456:ABC...), not of the bot people sign in with")
        {
            Secret = true,
            RequiredWhen = configuration => ReadProvider(configuration) == GatewayProvider.BotApi,
        },
        new(ApiUrlKey, "address of the Bot API: Telegram's, or a Bot API server of our own") { Default = DefaultApiUrl },
        new(ScenariosKey, "scenarios the fake plays, separated by commas; all of them without it"),
        new(FilesFolderKey, "folder the files of messages are downloaded to before the storage; a download goes on from there after a restart"),
    ];

    /// <summary>The provider; a wrong name is reported by the check of the settings, here it is the default.</summary>
    internal static GatewayProvider ReadProvider(IConfiguration configuration) =>
        Enum.TryParse<GatewayProvider>(configuration[ProviderKey], ignoreCase: true, out var provider)
            ? provider
            : GatewayProvider.BotApi;

    internal static BotApiOptions ReadBotApi(IConfiguration configuration)
    {
        // The value is a secret: the error does not repeat it.
        var token = configuration[BotTokenKey]?.Trim() ?? string.Empty;
        if (!BotToken().IsMatch(token))
        {
            throw new InvalidOperationException($"{BotTokenKey}: not a bot token of the form 123456:ABC...");
        }

        var url = configuration[ApiUrlKey];
        url = string.IsNullOrWhiteSpace(url) ? DefaultApiUrl : url;
        return Uri.TryCreate(url, UriKind.Absolute, out var address) && address.Scheme is "http" or "https"
            ? new BotApiOptions(address!, token)
            : throw new InvalidOperationException($"{ApiUrlKey} = '{url}': expected an http or https address.");
    }

    internal static IReadOnlyList<TelegramScenario> ReadScenarios(IConfiguration configuration)
    {
        var names = (configuration[ScenariosKey] ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return [.. (names.Length == 0 ? TelegramScenario.Names : names).Select(TelegramScenario.Load)];
    }

    /// <summary>The folder of downloads: <c>Telegram:Gateway:FilesFolder</c>, or one in the system's temporary folder.</summary>
    internal static string ReadFilesFolder(IConfiguration configuration) =>
        configuration[FilesFolderKey] is { Length: > 0 } folder
            ? Path.GetFullPath(folder)
            : Path.Combine(Path.GetTempPath(), "platform-telegram-files");

    [GeneratedRegex("^[0-9]+:[A-Za-z0-9_-]+$")]
    private static partial Regex BotToken();
}
