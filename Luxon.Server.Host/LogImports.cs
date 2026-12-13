using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;

namespace Luxon.Server.Host;

/// <summary>
/// Forwards Luxon's native log messages. Native loggers prefix each message with their name, e.g.
/// <c>[ServerManager] message</c> or <c>[Peer 3@1.2.3.4:5000] message</c>. The first word of the name becomes the
/// category (<c>LuxonServerNative.ServerManager</c>). For peers, the ID is added as the <c>PeerId</c> property; the
/// rest of the name is dropped, since it holds the client's IP address, which shouldn't end up in logs.
/// </summary>
internal sealed partial class LogImports
{
    private const string CategoryPrefix = "Luxon.Server.Native";

    private readonly ILogger unnamedLogger = LoggerConfiguration.Factory.CreateLogger(
        CategoryPrefix
    );

    /// <summary>
    /// Loggers by the first word of the native logger's name, which comes from a fixed set (unlike the full name,
    /// which for peers includes an ID and address), so this stays small. Not thread-safe: Luxon has no threads of its own
    /// and is only called from the server thread, so it only logs from there.
    /// </summary>
    private readonly Dictionary<string, ILogger> loggers = [];

    private readonly Dictionary<string, ILogger>.AlternateLookup<ReadOnlySpan<char>> loggersBySpan;

    public LogImports()
    {
        this.loggersBySpan = this.loggers.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    public void CustomLogSink(LuxonLogLevel luxonLevel, string message)
    {
        LogLevel level = luxonLevel switch
        {
            LuxonLogLevel.Trace => LogLevel.Trace,
            LuxonLogLevel.Debug => LogLevel.Debug,
            LuxonLogLevel.Info => LogLevel.Information,
            LuxonLogLevel.Warn => LogLevel.Warning,
            LuxonLogLevel.Error => LogLevel.Error,
            LuxonLogLevel.Critical => LogLevel.Critical,
            LuxonLogLevel.Off => LogLevel.None,
            _ => throw new UnreachableException("Invalid LuxonLogLevel."),
        };

        // Expect "[name] text"; anything else is logged unchanged.
        int nameEnd = message.IndexOf("] ", StringComparison.Ordinal);
        if (!message.StartsWith('[') || nameEnd < 2)
        {
            LogNativeMessage(this.unnamedLogger, level, message);
            return;
        }

        ReadOnlySpan<char> name = message.AsSpan(1, nameEnd - 1);
        int space = name.IndexOf(' ');
        ReadOnlySpan<char> category = space < 0 ? name : name[..space];
        ILogger logger = this.GetLogger(category);

        // Skip allocating the text for levels that are filtered out.
        if (!logger.IsEnabled(level))
        {
            return;
        }

        string text = message[(nameEnd + 2)..];

        if (space >= 0 && TryParsePeerId(category, name[(space + 1)..], out int peerId))
        {
            // Serilog turns a (string, object?) scope into a property on the event.
            using (logger.BeginScope(("PeerId", (object?)peerId)))
            {
                LogNativeMessage(logger, level, text);
            }

            return;
        }

        LogNativeMessage(logger, level, text);
    }

    /// <summary>
    /// Parses the ID from a peer logger's name, <c>Peer {id}@{address}</c>. The ID is ENet's slot number, which is
    /// reused after a peer disconnects, so it identifies a connection only for as long as it lasts.
    /// </summary>
    private static bool TryParsePeerId(
        ReadOnlySpan<char> category,
        ReadOnlySpan<char> instance,
        out int peerId
    )
    {
        peerId = 0;
        int at = instance.IndexOf('@');

        return category is "Peer"
            && at > 0
            && int.TryParse(instance[..at], CultureInfo.InvariantCulture, out peerId);
    }

    private ILogger GetLogger(ReadOnlySpan<char> category)
    {
        if (this.loggersBySpan.TryGetValue(category, out ILogger? logger))
        {
            return logger;
        }

        string name = category.ToString();
        logger = LoggerConfiguration.Factory.CreateLogger($"{CategoryPrefix}.{name}");
        this.loggers.Add(name, logger);

        return logger;
    }

    // :l renders the string as-is rather than as a quoted string value.
    [LoggerMessage("{NativeMessage:l}")]
    private static partial void LogNativeMessage(
        ILogger logger,
        LogLevel level,
        string nativeMessage
    );
}
