using Hypera.Bytecode;
using Hypera.Localization;

namespace Hypera.Persistence;

/// <summary>One linked plugin as a save state or a replay records it.</summary>
/// <param name="Id">The manifest's id.</param>
/// <param name="Version">The manifest's version.</param>
/// <param name="Fingerprint">The hash of the plugin's code.</param>
public sealed record PluginStamp(string Id, string Version, string Fingerprint)
{
    internal static PluginStamp[] Of(BytecodeModule module) => module.Linked is { } linked
        ? [.. linked.Units.Select(u => new PluginStamp(u.Id, u.Package.Version.ToString(), u.Package.Fingerprint))]
        : [];

    /// <summary>What a user has to change to get the recorded plugins back, or null when they are the ones in use.
    /// Id, code and order count, the version text alone does not.</summary>
    internal static string? DescribeDifference(IReadOnlyList<PluginStamp> recorded, IReadOnlyList<PluginStamp> current)
    {
        foreach (PluginStamp saved in recorded)
        {
            PluginStamp? now = current.FirstOrDefault(p => p.Id == saved.Id);
            if (now is null)
            {
                return Format("diag.plugin_differs.missing", "Plugin '{0}' version {1} is needed and is not in use.", saved.Id, saved.Version);
            }

            if (now.Fingerprint != saved.Fingerprint)
            {
                return Format("diag.plugin_differs.changed", "Plugin '{0}' version {1} is needed, and version {2} in use has other code.", saved.Id, saved.Version, now.Version);
            }
        }

        foreach (PluginStamp now in current)
        {
            if (!recorded.Any(p => p.Id == now.Id))
            {
                return Format("diag.plugin_differs.added", "Plugin '{0}' version {1} is in use and was not then.", now.Id, now.Version);
            }
        }

        for (int i = 0; i < recorded.Count; i++)
        {
            if (i >= current.Count || recorded[i].Id != current[i].Id)
            {
                return Format("diag.plugin_differs.order", "Plugin '{0}' version {1} is at another place in the plugin order.", recorded[i].Id, recorded[i].Version);
            }
        }

        return null;
    }

    private static string Format(string key, string fallback, params string[] args) =>
        HyperaLocalizer.Default.Format(key, cultureCode: null, fallback, args);
}
