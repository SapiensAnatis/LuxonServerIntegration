using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;

namespace Luxon.Server.Host;

/// <summary>
/// Synchronization context that forces continuations to run on a single thread
/// This is so that Luxon state isn't accessed from multiple threads after an await boundary
/// </summary>
internal sealed partial class ServerSynchronizationContext : SynchronizationContext
{
    private static int? serverThreadId;

    [SuppressMessage(
        "Microsoft.Performance",
        "CA1823:AvoidUnusedPrivateFields",
        Justification = "Used by the logging source generator"
    )]
    private readonly ILogger<ServerSynchronizationContext> logger =
        LoggerConfiguration.Factory.CreateLogger<ServerSynchronizationContext>();

    /// <summary>
    /// Queue of work items to process. <see cref="Post"/> can be called by the runtime from any thread so this has
    /// to be thread-safe.
    /// </summary>
    private readonly ConcurrentQueue<WorkItem> queue = new();

    private static bool IsOnServerThread => Environment.CurrentManagedThreadId == serverThreadId;

    public static ServerSynchronizationContext Install()
    {
        if (serverThreadId != null)
        {
            throw new InvalidOperationException(
                $"{nameof(ServerSynchronizationContext)} is already installed"
            );
        }

        serverThreadId = Environment.CurrentManagedThreadId;

        var ctx = new ServerSynchronizationContext();
        SetSynchronizationContext(ctx);

        return ctx;
    }

    public static void ThrowIfNotOnServerThread()
    {
        if (!IsOnServerThread)
        {
            throw new InvalidOperationException(
                "Game state may only be accessed from the server thread. Avoid ConfigureAwait(false) and Task.Run "
                    + "in plugin code that touches the game."
            );
        }
    }

    public override void Post(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);

        this.queue.Enqueue(new WorkItem(d, state));
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);

        if (!IsOnServerThread)
        {
            // This is a little tricky to implement and I don't think it's actually relevant for modern code
            throw new NotSupportedException(
                $"{nameof(ServerSynchronizationContext)}.{nameof(this.Send)} is not supported off of the server thread"
            );
        }

        d(state);
    }

    /// <param name="subject">The work item that was run, for diagnostics.</param>
    public bool TryRunContinuation(out object? subject)
    {
        ThrowIfNotOnServerThread();

        if (!this.queue.TryDequeue(out var item))
        {
            subject = null;
            return false;
        }

        subject = item.State ?? item.Callback;

        try
        {
            item.Callback(item.State);
        }
#pragma warning disable CA1031 // Do not catch general exception types. Exceptions here come from async void methods; don't let them take down the server.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            this.LogUnhandledException(ex);
        }

        return true;
    }

    [LoggerMessage(LogLevel.Error, "Unhandled exception in work posted to the server thread")]
    private partial void LogUnhandledException(Exception exception);

    private readonly record struct WorkItem(SendOrPostCallback Callback, object? State);
}
