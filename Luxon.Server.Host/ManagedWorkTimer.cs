using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;

namespace Luxon.Server.Host;

/// <summary>
/// Times the managed work done between calls to RunOnce and logs when it blows its budget, naming the slowest item so
/// the overrun can be attributed to a plugin callback.
/// </summary>
/// <remarks>
/// Not thread-safe: call only from the server thread.
/// </remarks>
internal sealed partial class ManagedWorkTimer(TimeSpan budget)
{
    [SuppressMessage(
        "Microsoft.Performance",
        "CA1823:AvoidUnusedPrivateFields",
        Justification = "Used by the logging source generator"
    )]
    private readonly ILogger<ManagedWorkTimer> logger =
        LoggerConfiguration.Factory.CreateLogger<ManagedWorkTimer>();

    private long start;
    private TimeSpan gcPauseAtStart;
    private int itemCount;
    private TimeSpan slowestDuration;
    private string? slowestKind;
    private Type? slowestType;

    private readonly TimeSpan budget = budget;

    /// <summary>
    /// Starts a window of managed work.
    /// </summary>
    /// <returns>The <see cref="Stopwatch.GetTimestamp"/> by which the window should end.</returns>
    public long Begin()
    {
        this.start = Stopwatch.GetTimestamp();
        this.gcPauseAtStart = GC.GetTotalPauseDuration();
        this.itemCount = 0;
        this.slowestDuration = TimeSpan.Zero;
        this.slowestKind = null;
        this.slowestType = null;

        return this.start + (long)(this.budget.TotalSeconds * Stopwatch.Frequency);
    }

    /// <param name="kind">What sort of work the item was, e.g. continuation.</param>
    /// <param name="subject">The item, used to name the plugin operation it belongs to.</param>
    /// <param name="itemStart">The <see cref="Stopwatch.GetTimestamp"/> taken before running the item.</param>
    public void Record(string kind, object? subject, long itemStart)
    {
        TimeSpan duration = Stopwatch.GetElapsedTime(itemStart);
        this.itemCount++;

        if (duration > this.slowestDuration)
        {
            this.slowestDuration = duration;
            this.slowestKind = kind;
            this.slowestType = GetOperationType(subject);
        }
    }

    /// <summary>
    /// Ends the window of managed work, logging a warning if it took more than twice the budget.
    /// </summary>
    public void End()
    {
        TimeSpan elapsed = Stopwatch.GetElapsedTime(this.start);

        if (elapsed <= this.budget * 2)
        {
            return;
        }

        // With no items run, or a slowest item much shorter than the window, the time went elsewhere: a GC pause,
        // or the thread not being scheduled.
        this.LogBudgetExceeded(
            elapsed.TotalMilliseconds,
            this.budget.TotalMilliseconds,
            (GC.GetTotalPauseDuration() - this.gcPauseAtStart).TotalMilliseconds,
            this.itemCount,
            this.slowestDuration.TotalMilliseconds,
            this.slowestKind ?? "none",
            this.slowestType is { } type ? DescribeOperation(type) : "none"
        );
    }

    private static Type? GetOperationType(object? subject) =>
        subject switch
        {
            null => null,
            // Async continuations are posted as an Action whose target is the state machine box.
            Delegate { Target: { } target } => target.GetType(),
            Delegate d => d.Method.DeclaringType,
            _ => subject.GetType(),
        };

    /// <summary>
    /// Names an operation, e.g. <c>GameLogicPlugin.OnRaiseEvent</c> for an async method's task or continuation, or
    /// <c>RaiseEventCallInfo</c>.
    /// </summary>
    private static string DescribeOperation(Type type)
    {
        // A state machine box such as AsyncStateMachineBox<TResult, TStateMachine> carries the compiler-generated
        // state machine type, which is named after the async method: Outer+<MethodName>d__12.
        Type? stateMachine = type.GenericTypeArguments.LastOrDefault(t =>
            typeof(IAsyncStateMachine).IsAssignableFrom(t)
        );

        if (stateMachine is null)
        {
            return type.Name;
        }

        string name = stateMachine.Name;
        int close = name.IndexOf('>', StringComparison.Ordinal);
        string method = name.StartsWith('<') && close > 0 ? name[1..close] : name;

        return stateMachine.DeclaringType is { } declaring ? $"{declaring.Name}.{method}" : method;
    }

    [LoggerMessage(
        LogLevel.Warning,
        "Managed work exceeded budget: {ElapsedMs:F1} ms > {BudgetMs} ms. GC pause: {GcPauseMs:F1} ms, "
            + "items: {ItemCount}, slowest: {SlowestMs:F1} ms {SlowestKind} [{SlowestOperation}]"
    )]
    private partial void LogBudgetExceeded(
        double elapsedMs,
        double budgetMs,
        double gcPauseMs,
        int itemCount,
        double slowestMs,
        string slowestKind,
        string slowestOperation
    );
}
