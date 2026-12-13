using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Luxon.Server.Host.Plugin;
using Microsoft.Extensions.Logging;

namespace Luxon.Server.Host;

internal sealed partial class CoroutineMonitor
{
    /// <summary>
    /// Queue of Task objects representing completed plugin callbacks. This is posted to by the awaiters of the Task
    /// objects when they are completed.
    /// </summary>
    private readonly Queue<TaskContext> completedTaskQueue;

    /// <summary>
    /// Queue of Task objects representing completed plugin callbacks. This is posted to by the CallInfo's OnResultSet
    /// callback.
    /// </summary>
    private readonly Queue<InfoCallbackContext> resultSetQueue;

    /// <summary>
    /// Set of Tasks that are currently suspended. Monitored to ensure Tasks are not left dangling.
    /// </summary>
    private readonly Dictionary<Task, object?> suspendedTasks;

    private long nextStatisticsLogsAt;

    public CoroutineMonitor()
    {
        this.completedTaskQueue = new();
        this.resultSetQueue = new();
        this.suspendedTasks = new();
    }

    [SuppressMessage(
        "Microsoft.Performance",
        "CA1823:AvoidUnusedPrivateFields",
        Justification = "Used by the logging source generator"
    )]
    private readonly ILogger<CoroutineMonitor> logger =
        LoggerConfiguration.Factory.CreateLogger<CoroutineMonitor>();

    public void NotifyCallbackSuspended(Task task)
    {
        if (!this.suspendedTasks.TryAdd(task, null))
        {
            this.LogFailedToAddTask();
        }
    }

    public void NotifyCallInfoResultSet(InfoCallbackContext ctx)
    {
        this.resultSetQueue.Enqueue(ctx);
    }

    public void NotifyPluginTaskCompleted(TaskContext ctx)
    {
        this.completedTaskQueue.Enqueue(ctx);
    }

    /// <param name="serviced">The call info whose result was passed back to Luxon, for diagnostics.</param>
    public bool TryServiceCallInfo(out CallInfo? serviced)
    {
#pragma warning disable CA2000 // Dispose objects before losing scope. Will be disposed by ServiceCompletedTasks.
        if (!this.resultSetQueue.TryDequeue(out var commandContext))
#pragma warning restore CA2000
        {
            serviced = null;
            return false;
        }

        serviced = commandContext.CallInfo;

        LuxonGamePluginResult result;
        try
        {
            result = CSharpServerImports.FinishCommand(
                commandContext.CallInfo,
                commandContext.Request,
                commandContext.ManagedRequest
            );
        }
#pragma warning disable CA1031 // Do not catch general exception types. A faulty plugin result must not take down the server.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            this.OnUnhandledPluginException(ex);
            result = LuxonGamePluginResult.Fail;
        }

        commandContext.CoroutineHandle.Resume(result);

        // Pass it on to the completed task queue, if already completed, but otherwise set it up to join that queue
        // once the task is completed. This allows the task queue to dispose of contexts with the knowledge that
        // their info coroutine has already been processed.
        if (commandContext.PluginTask.IsCompleted)
        {
            this.NotifyPluginTaskCompleted(commandContext);
        }
        else
        {
            commandContext
                .PluginTask.GetAwaiter()
                .OnCompleted(() => this.NotifyPluginTaskCompleted(commandContext));
        }

        return true;
    }

    /// <param name="serviced">The plugin task that was cleaned up, for diagnostics. Its context has been disposed.</param>
    public bool TryServiceCompletedTask(out Task? serviced)
    {
        if (!this.completedTaskQueue.TryDequeue(out var taskContext))
        {
            serviced = null;
            return false;
        }

        serviced = taskContext.PluginTask;

        var task = taskContext.PluginTask;

        Debug.Assert(
            task.IsCompleted,
            "The only thing that adds to CompletedTaskQueue is the OnCompleted callback of task awaiters"
        );

        if (task.IsCompletedSuccessfully)
        {
            this.LogPluginTaskCompletedSuccessfully();
        }
        else
        {
            if (task.IsCanceled)
            {
                this.LogPluginTaskWasCanceled();
            }
            else if (task.IsFaulted)
            {
                this.OnUnhandledPluginException(task.Exception);
            }

            if (taskContext is InfoCallbackContext infoContext && !infoContext.CallInfo.HasResult())
            {
                // If the task was cancelled or failed before setting a result, then set an error and restart the command.
                // This will enqueue it in CommandRestartQueue.
#if DEBUG
                int oldLength = this.resultSetQueue.Count;
#endif
                infoContext.CallInfo.Fail();

#if DEBUG
                Debug.Assert(
                    this.resultSetQueue.Count == oldLength + 1,
                    "Calling Fail should add the info to the queue"
                );
#endif
            }
        }

        taskContext.Dispose();
        if (!this.suspendedTasks.Remove(task, out _))
        {
            this.LogFailedToRemoveTask();
        }

        return true;
    }

    public void OnUnhandledPluginException(Exception exception)
    {
        Exception displayException =
            (exception is AggregateException { InnerExceptions: [{ } singleException] })
                ? singleException
                : exception;

        this.LogUnhandledExceptionInPluginCallback(displayException);
    }

    public void MaybeLogStatistics()
    {
        long now = Environment.TickCount64;

        if (now < this.nextStatisticsLogsAt)
        {
            return;
        }

        if (
            this.suspendedTasks.Count > 0
            || this.completedTaskQueue.Count > 0
            || this.resultSetQueue.Count > 0
        )
        {
            this.LogSize("SuspendedTasks", this.suspendedTasks.Count);
            this.LogSize("CompletedTaskQueue", this.completedTaskQueue.Count);
            this.LogSize("ResultSetQueue", this.resultSetQueue.Count);
        }

        this.nextStatisticsLogsAt = now + 30_000; // 30 seconds
    }

    [LoggerMessage(LogLevel.Error, "Unhandled exception in plugin callback")]
    private partial void LogUnhandledExceptionInPluginCallback(Exception exception);

    [LoggerMessage(LogLevel.Debug, "Plugin task completed successfully")]
    private partial void LogPluginTaskCompletedSuccessfully();

    [LoggerMessage(LogLevel.Warning, "Plugin task was canceled")]
    private partial void LogPluginTaskWasCanceled();

    [LoggerMessage(LogLevel.Debug, "{Name} size: {Size}")]
    private partial void LogSize(string name, int size);

    [LoggerMessage(LogLevel.Error, "Failed to add suspended task reference")]
    partial void LogFailedToAddTask();

    [LoggerMessage(LogLevel.Error, "Failed to remove suspended task reference")]
    partial void LogFailedToRemoveTask();
}
