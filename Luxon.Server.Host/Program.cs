using System.Diagnostics;
using System.Runtime.InteropServices;
using Luxon.Server;
using Luxon.Server.Host;
using Luxon.Server.Host.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

ILogger<Program> logger = LoggerConfiguration.Factory.CreateLogger<Program>();

if (Environment.GetEnvironmentVariable("LUXON_CUSTOM_LIB_PATH") is { } customLibPath)
{
    LogUsingCustomLibPath(logger, customLibPath);
    LuxonNativeLibrary.SetCustomLibraryPath(customLibPath);
}

string pluginPath = Path.Join(AppContext.BaseDirectory, "plugin.yml");

IConfigurationRoot configuration = new ConfigurationBuilder()
    .Add(new YamlConfigurationSource(pluginPath))
    .AddEnvironmentVariables()
    .Build();

using var pluginManager = new PluginManager(configuration);
pluginManager.LoadPluginsFromConfig();

var gameManager = new GameManager();
var coroutineMonitor = new CoroutineMonitor();

var logImports = new LogImports();
var csImports = new CSharpServerImports(pluginManager, gameManager, coroutineMonitor);

LuxonServerRuntime.EnableCustomLogSink(true);

LuxonServerRuntime.SetImports(
    new LuxonServerImports
    {
        GamePluginOnAttach = csImports.GamePluginOnAttach,
        GamePluginOnCreateGame = csImports.GamePluginOnCreateGame,
        GamePluginOnJoinGame = csImports.GamePluginOnJoinGame,
        GamePluginOnCloseGame = csImports.GamePluginOnCloseGame,
        GamePluginOnRaiseEvent = csImports.GamePluginOnRaiseEvent,
        GamePluginBeforeSetProperties = csImports.GamePluginBeforeSetProperties,
        GamePluginOnSetProperties = csImports.GamePluginOnSetProperties,
        GamePluginOnLeave = csImports.GamePluginOnLeave,
        CustomLogSink = logImports.CustomLogSink,
    }
);

LuxonServerRuntime.UnhandledCallbackException += coroutineMonitor.OnUnhandledPluginException;

var ctx = ServerSynchronizationContext.Install();

using var serverManager = ServerManager.CreateFromFile(
    Path.Join(AppContext.BaseDirectory, "config.yml")
);

// Stop on Ctrl+C, docker stop (SIGTERM) etc
using var shutdown = new CancellationTokenSource();

using var sigIntRegistration = PosixSignalRegistration.Create(PosixSignal.SIGINT, RequestShutdown);
using var sigTermRegistration = PosixSignalRegistration.Create(
    PosixSignal.SIGTERM,
    RequestShutdown
);
using var sigQuitRegistration = PosixSignalRegistration.Create(
    PosixSignal.SIGQUIT,
    RequestShutdown
);

while (!shutdown.IsCancellationRequested && serverManager.RunOnce())
{
    const int managedWorkBudgetMs = 10;
    long budgetTicks = managedWorkBudgetMs * Stopwatch.Frequency / 1000;

    long start = Stopwatch.GetTimestamp();
    long deadline = start + budgetTicks;

    bool didWork;

    do
    {
        didWork = ctx.TryRunContinuation();
        didWork |= coroutineMonitor.TryServiceCallInfo();
        didWork |= coroutineMonitor.TryServiceCompletedTask();
    } while (didWork && Stopwatch.GetTimestamp() < deadline);

    long elapsed = Stopwatch.GetTimestamp() - start;

    if (elapsed > budgetTicks * 2)
    {
        double elapsedMs = TimeSpan
            .FromSeconds((double)elapsed / Stopwatch.Frequency)
            .TotalMilliseconds;
        LogDeadlineExceeded(logger, elapsedMs, managedWorkBudgetMs);
    }

    coroutineMonitor.MaybeLogStatistics();
}

serverManager.Stop();

LogServerStopped(logger);

return;

void RequestShutdown(PosixSignalContext context)
{
    // Don't let the runtime terminate the process; the loop below exits and disposes everything.
    context.Cancel = true;

    // ReSharper disable once AccessToDisposedClosure - signal registration is disposed before CTS
    if (!shutdown.IsCancellationRequested)
    {
        LogShutdownRequested(logger, context.Signal);
        // ReSharper disable once AccessToDisposedClosure - see above
        shutdown.Cancel();
    }
}

partial class Program
{
    [LoggerMessage(LogLevel.Information, "Using custom lib path: {CustomLibPath}")]
    static partial void LogUsingCustomLibPath(ILogger<Program> logger, string customLibPath);

    [LoggerMessage(
        LogLevel.Warning,
        "Managed work significantly exceeded deadline: {Elapsed} ms > {Budget} ms"
    )]
    static partial void LogDeadlineExceeded(ILogger<Program> logger, double elapsed, long budget);

    [LoggerMessage(LogLevel.Information, "Received {Signal}, shutting down")]
    static partial void LogShutdownRequested(ILogger<Program> logger, PosixSignal signal);

    [LoggerMessage(LogLevel.Information, "Server loop stopped")]
    static partial void LogServerStopped(ILogger<Program> logger);
}
