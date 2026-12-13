using System.Diagnostics;
using Luxon.Server;
using Luxon.Server.Host;
using Luxon.Server.Host.Configuration;
using Luxon.Server.Host.Plugin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

// host.yml configures the host and its plugins; config.yml (read by Luxon itself) configures the native server.
string hostConfigPath = Path.Join(AppContext.BaseDirectory, "host.yml");

IConfigurationRoot configuration = new ConfigurationBuilder()
    .Add(new YamlConfigurationSource(hostConfigPath))
    .AddEnvironmentVariables()
    .Build();

LoggerConfiguration.Initialize(configuration);

ILogger<Program> logger = LoggerConfiguration.Factory.CreateLogger<Program>();

if (Environment.GetEnvironmentVariable("LUXON_CUSTOM_LIB_PATH") is { } customLibPath)
{
    LogUsingCustomLibPath(logger, customLibPath);
    LuxonNativeLibrary.SetCustomLibraryPath(customLibPath);
}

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

var managedWork = new ManagedWorkTimer(budget: TimeSpan.FromMilliseconds(10));

while (serverManager.RunOnce())
{
    long deadline = managedWork.Begin();

    bool didWork;

    do
    {
        didWork = false;

        long itemStart = Stopwatch.GetTimestamp();
        if (ctx.TryRunContinuation(out object? continuation))
        {
            managedWork.Record("continuation", continuation, itemStart);
            didWork = true;
        }

        itemStart = Stopwatch.GetTimestamp();
        if (coroutineMonitor.TryServiceCallInfo(out CallInfo? callInfo))
        {
            managedWork.Record("call_info", callInfo, itemStart);
            didWork = true;
        }

        itemStart = Stopwatch.GetTimestamp();
        if (coroutineMonitor.TryServiceCompletedTask(out Task? completedTask))
        {
            managedWork.Record("completed_task", completedTask, itemStart);
            didWork = true;
        }
    } while (didWork && Stopwatch.GetTimestamp() < deadline);

    managedWork.End();

    coroutineMonitor.MaybeLogStatistics();
}

partial class Program
{
    [LoggerMessage(LogLevel.Information, "Using custom lib path: {CustomLibPath}")]
    static partial void LogUsingCustomLibPath(ILogger<Program> logger, string customLibPath);
}
