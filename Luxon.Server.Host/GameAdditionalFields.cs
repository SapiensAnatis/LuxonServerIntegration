using Luxon.Server.Host.Plugin;
using Luxon.Server.Plugin;

namespace Luxon.Server.Host;

internal sealed record PluginInstance(IGamePlugin Plugin, PluginHost Host);

internal sealed class GameAdditionalFields
{
    public Dictionary<uint, PluginInstance> Plugins { get; } = [];
}
