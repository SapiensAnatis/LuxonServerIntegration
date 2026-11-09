using Luxon.Server.Plugin;

namespace Luxon.Server.Host.Plugin;

internal sealed class SetPropertiesCallInfo : CallInfo, ISetPropertiesCallInfo
{
    public required ISetPropertiesRequest Request { get; set; }

    public int ActorNr { get; set; }
}
