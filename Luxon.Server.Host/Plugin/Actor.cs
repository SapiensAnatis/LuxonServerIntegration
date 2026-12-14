using System.Diagnostics;
using Luxon.Ser;
using Luxon.Server.Host.Collections;
using Luxon.Server.Plugin;

namespace Luxon.Server.Host.Plugin;

internal sealed class Actor : IActor
{
    private readonly PluginHost host;

    public Actor(PluginHost host, int actorNr)
    {
        this.host = host;
        this.ActorNr = actorNr;
    }

    public int ActorNr { get; }

    public void SetProperties(IDictionary<object, object?> properties)
    {
        // Merge rather than replace, so existing properties such as PlayerId are kept.
        this.host.InsertActorProperties(this.ActorNr, properties, broadcast: false);
    }

    public IDictionary<object, object?> Properties
    {
        get
        {
            this.host.ThrowIfGameNotAccessible();

            var luxonTable = this.GamePeer.GetActorProperties();
            if (luxonTable is not { Content: IDictionary<Value, Value> hashtable })
            {
                throw new UnreachableException("Actor properties was not a dictionary");
            }

            return new TypelessLuxonDictionaryProxy(hashtable);
        }
    }

    private GamePeer GamePeer
    {
        get
        {
            GamePeer? gamePeer = this.host.FindPeerByActorId(this.ActorNr);
            ObjectDisposedException.ThrowIf(gamePeer is null, this);

            return gamePeer;
        }
    }
}
