using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Extensions.Logging;
using Serilog.Templates;
using Serilog.Templates.Themes;

namespace Luxon.Server.Host;

internal static class LoggerConfiguration
{
    private const string ConsoleTemplate = "[{@t:HH:mm:ss} {@l:u3} {SourceContext}] {@m}\n{@x}";

    private static ILoggerFactory? factory;

    public static ILoggerFactory Factory =>
        factory
        ?? throw new InvalidOperationException(
            $"{nameof(LoggerConfiguration)}.{nameof(Initialize)} must be called before creating loggers"
        );

    /// <summary>
    /// Creates the logger factory, backed by Serilog. Always logs to the console; everything else comes from the
    /// <c>Serilog</c> configuration section, e.g. <c>MinimumLevel</c>, or a Seq sink under <c>WriteTo</c>.
    /// </summary>
    public static void Initialize(IConfiguration configuration)
    {
        if (factory is not null)
        {
            throw new InvalidOperationException(
                $"{nameof(LoggerConfiguration)} is already initialized"
            );
        }

        Serilog.Core.Logger logger = new Serilog.LoggerConfiguration()
            .MinimumLevel.Debug()
            .ReadFrom.Configuration(configuration)
            .Enrich.FromLogContext()
            .Enrich.WithProperty("Application", "Luxon.Server.Host")
            // Logging happens on the server thread, which also services every game: never let a slow console block
            // it. The async sink hands events to a background thread, dropping them if its buffer fills up.
            .WriteTo.Async(sink =>
                sink.Console(new ExpressionTemplate(ConsoleTemplate, theme: TemplateTheme.Code))
            )
            .CreateLogger();

        var created = new SerilogLoggerFactory(logger, dispose: true);

        // Sinks such as Async and Seq write from the background; disposing the factory flushes what's still buffered.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => created.Dispose();

        factory = created;
    }
}
