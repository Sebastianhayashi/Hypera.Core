using System.Collections.Immutable;
using Hypera.VirtualFs;

namespace Hypera.Plugins;

/// <summary>Writes a plugin as a single <c>.hpx</c> file: a <c>.hep</c> v2 container with deterministic bytes.</summary>
public static class PluginPackageWriter
{
    public static byte[] ToBytes(PluginPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        var options = new HepWriteOptions
        {
            BuiltAtUtc = DateTimeOffset.UnixEpoch,
            UseAutoDictionary = false,
        };
        using var output = new MemoryStream();
        HepPackageWriter.PackEntriesV2(
            [(PluginManifest.FileName, package.ManifestBytes), (PluginPackage.BytecodeFileName, package.Bytecode)],
            output,
            options,
            includesPrebuiltBytecode: true,
            prebuiltBytecodeVirtualPath: PluginPackage.BytecodeFileName);
        return output.ToArray();
    }

    /// <summary>
    /// Opens the plugin at <paramref name="sourcePath"/> and writes it to <paramref name="outputPath"/>.
    /// Nothing is written when the result has errors.
    /// </summary>
    /// <summary>
    /// Compiles the plugin folders in <c>plugins/</c> of a game project to the files that the game package carries
    /// in their place. Folders that cannot be used give no entry and keep their problems in the results.
    /// </summary>
    public static ShippedPlugins PackShipped(string gameDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        var entries = ImmutableArray.CreateBuilder<(string VirtualPath, byte[] Data)>();
        var folders = ImmutableArray.CreateBuilder<string>();
        var results = ImmutableArray.CreateBuilder<PluginLoadResult>();
        string root = Path.Combine(gameDirectory, "plugins");
        if (Directory.Exists(root))
        {
            foreach (string folder in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
            {
                string name = Path.GetFileName(folder);
                if (name.StartsWith('.') || !File.Exists(Path.Combine(folder, PluginManifest.FileName)))
                {
                    continue;
                }

                PluginLoadResult result = PluginPackage.Open(folder);
                folders.Add(name);
                results.Add(result);
                if (result.Package is { } package)
                {
                    entries.Add(($"plugins/{name}{PluginPackage.Extension}", ToBytes(package)));
                }
            }
        }

        return new ShippedPlugins(entries.ToImmutable(), folders.ToImmutable(), results.ToImmutable());
    }

    public static PluginLoadResult Pack(string sourcePath, string outputPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        PluginLoadResult result = PluginPackage.Open(sourcePath);
        if (result.Package is { } package)
        {
            string temporary = $"{outputPath}.tmp.{Guid.NewGuid():N}";
            try
            {
                File.WriteAllBytes(temporary, ToBytes(package));
                File.Move(temporary, outputPath, overwrite: true);
            }
            finally
            {
                File.Delete(temporary);
            }
        }

        return result;
    }
}

/// <summary>What <see cref="PluginPackageWriter.PackShipped"/> made of the plugin folders of a game project.</summary>
/// <param name="Entries">The <c>.hpx</c> files to add to the game package.</param>
/// <param name="Folders">Names of the plugin folders below <c>plugins/</c>.</param>
/// <param name="Results">One result for each folder, with its problems.</param>
public sealed record ShippedPlugins(
    ImmutableArray<(string VirtualPath, byte[] Data)> Entries,
    ImmutableArray<string> Folders,
    ImmutableArray<PluginLoadResult> Results)
{
    public bool Failed => Results.Any(static r => r.Package is null);

    /// <summary>Whether a file of the project is a source of one of these plugins, which the package leaves out.</summary>
    public bool IsSource(string virtualPath) => Folders.Any(
        name => virtualPath.StartsWith($"plugins/{name}/", StringComparison.OrdinalIgnoreCase));
}
