using System.Runtime.InteropServices;
using Luxon.Ser;
using Luxon.Server.Host.Helpers;
using Luxon.Server.Plugin;
using Microsoft.Extensions.Logging;

namespace Luxon.Server.Host.Plugin;

internal sealed class PluginHost : IPluginHost
{
    /// <summary>
    /// The highest actor number Luxon assigns before wrapping back to 1 (0xfe in Game::create_peer).
    /// </summary>
    private const int MaxActorId = 0xfe;

    private readonly Game game;
    private bool isClosed;

    public PluginHost(Game game, HttpClient httpClient)
    {
        this.game = game;
        this.HttpClient = httpClient;

        // Cached so that it remains readable after the native game is destroyed, e.g. in OnCloseGame continuations.
        this.GameId = game.Id;
    }

    public string GameId { get; }

    public IReadOnlyList<IActor> GameActors
    {
        get
        {
            this.ThrowIfGameNotAccessible();

            // Actor numbers are reused and can have gaps, so scan the whole range.
            // TODO: Request a Luxon API to list a game's peers instead of one FFI call per actor number.
            int peerCount = (int)this.game.PeerCount;
            List<IActor> actors = new(peerCount);
            for (int actorId = 1; actorId <= MaxActorId && actors.Count < peerCount; actorId++)
            {
                if (this.game.FindPeerByActorId(actorId) != null)
                {
                    actors.Add(new Actor(this, actorId));
                }
            }

            return actors;
        }
    }

    public ILogger<IPluginHost> Logger { get; } =
        LoggerConfiguration.Factory.CreateLogger<IPluginHost>();

    public HttpClient HttpClient { get; }

    public IDictionary<object, object?> GameProperties { get; set; } =
        new Dictionary<object, object?>();

    public void BroadcastEvent(
        byte targetGroup,
        int senderActor,
        byte interestGroup,
        byte evCode,
        IDictionary<byte, object?> data,
        SendParameters sendParameters = new()
    )
    {
        this.ThrowIfGameNotAccessible();

        using var evt = LuxonEvent.Create();
        evt.SetReceiversGroup(targetGroup);
        evt.SetRoutingMetadata(
            evCode,
            senderActor,
            sendParameters.DeliveryMode,
            sendParameters.ChannelId,
            interestGroup
        );
        evt.SetTopParams(Value.FromManagedDictionary(data));

        this.game.BroadcastEvent(evt);
    }

    public void BroadcastEvent(
        ReadOnlySpan<int> receiverActors,
        int senderActor,
        byte evCode,
        IDictionary<byte, object?> data,
        SendParameters sendParameters = new()
    )
    {
        this.ThrowIfGameNotAccessible();

        const int interestGroupAllUsers = 0;

        using var evt = LuxonEvent.Create();
        evt.SetReceiversActors(receiverActors);
        evt.SetRoutingMetadata(
            evCode,
            senderActor,
            sendParameters.DeliveryMode,
            sendParameters.ChannelId,
            interestGroupAllUsers
        );
        evt.SetTopParams(Value.FromManagedDictionary(data));

        this.game.BroadcastEvent(evt);
    }

    public bool SetProperties(
        int actorNr,
        Dictionary<object, object?> data,
        Dictionary<object, object?>? expected,
        bool broadcast
    )
    {
        this.ThrowIfGameNotAccessible();

        if (expected != null)
        {
            throw new NotSupportedException(
                "Check-and-swap is not yet supported in SetProperties. Set expected to null to proceed."
            );
        }

        if (actorNr == 0)
        {
            this.game.InsertGameProperties(Value.FromManagedHashtable(data), broadcast);
            return true;
        }

        this.InsertActorProperties(actorNr, data, broadcast);
        return true;
    }

    /// <summary>
    /// Merges <paramref name="data"/> into an actor's properties, matching Photon's SetProperties semantics.
    /// </summary>
    /// <remarks>
    /// Do not use <see cref="GamePeer.SetActorProperties(Value)"/> for this: it replaces the actor's whole property
    /// table, wiping keys such as PlayerId that were set when the actor joined.
    /// </remarks>
    internal void InsertActorProperties(
        int actorNr,
        IDictionary<object, object?> data,
        bool broadcast
    )
    {
        this.ThrowIfGameNotAccessible();

        if (this.game.FindPeerByActorId(actorNr) == null)
        {
            throw new ArgumentException($"Actor {actorNr} not found.", nameof(actorNr));
        }

        if (!this.game.InsertActorProperties(actorNr, Value.FromManagedHashtable(data), broadcast))
        {
            throw new InvalidOperationException(
                $"Failed to insert properties for actor {actorNr}."
            );
        }
    }

    public ILogger<T> CreateLogger<T>()
    {
        return LoggerConfiguration.Factory.CreateLogger<T>();
    }

    public GamePeer? FindPeerByActorId(int actorNr)
    {
        this.ThrowIfGameNotAccessible();
        
        return this.game.FindPeerByActorId(actorNr);
    }

    /// <summary>
    /// Called when the native game is closing. After this, any further attempt to access the game will throw.
    /// </summary>
    public void Close()
    {
        this.isClosed = true;
    }

    /// <summary>
    /// Throws unless the native game may be accessed: the caller must be on the server thread (checked first, since
    /// <see cref="isClosed"/> is only safe to read there) and the game must not have been closed.
    /// </summary>
    public void ThrowIfGameNotAccessible()
    {
        ServerSynchronizationContext.ThrowIfNotOnServerThread();
        ObjectDisposedException.ThrowIf(this.isClosed, this);
    }
}
