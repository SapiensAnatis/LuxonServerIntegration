using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Luxon.Server.Host;

internal sealed class GameManager
{
    private readonly Dictionary<nint, GameAdditionalFields> additionalFields = [];

    public void AddPluginToGame(nint gameHandle, uint pluginId, PluginInstance instance)
    {
        ref GameAdditionalFields? gameAdditionalFields =
            ref CollectionsMarshal.GetValueRefOrAddDefault(
                this.additionalFields,
                gameHandle,
                out _
            );

        gameAdditionalFields ??= new GameAdditionalFields();
        gameAdditionalFields.Plugins.Add(pluginId, instance);
    }

    public bool TryGetPlugin(
        nint gameHandle,
        uint pluginId,
        [NotNullWhen(true)] out PluginInstance? instance
    )
    {
        instance = null;

        return this.additionalFields.TryGetValue(gameHandle, out GameAdditionalFields? fields)
            && fields.Plugins.TryGetValue(pluginId, out instance);
    }

    public bool TryRemovePlugin(
        nint gameHandle,
        uint pluginId,
        [NotNullWhen(true)] out PluginInstance? instance
    )
    {
        instance = null;

        if (!this.additionalFields.TryGetValue(gameHandle, out GameAdditionalFields? fields))
        {
            return false;
        }

        if (!fields.Plugins.Remove(pluginId, out instance))
        {
            return false;
        }

        if (fields.Plugins.Count == 0)
        {
            this.additionalFields.Remove(gameHandle);
        }

        return true;
    }
}
