using System.Text;
using Hypera.Compiler;
using Hypera.Configuration;
using Hypera.Plugins;
using Hypera.Rendering;
using Hypera.Runtime;
using Hypera.Tests.Compiler;
using Xunit;
using static Hypera.Tests.Plugins.PluginTestDirectory;

namespace Hypera.Tests.Plugins;

/// <summary>Builds plugin folders and games, and runs them through <see cref="HyperaGameHost"/>.</summary>
internal sealed class LinkerTestKit : IDisposable
{
    private readonly PluginTestDirectory _dir = new();
    private int _folders;

    public void Dispose() => _dir.Dispose();

    /// <param name="instructions">Declarations such as <c>SCREEN(INT a, STR b?)=HANDLER</c>, with an optional
    /// leading <c>INT </c> or <c>STR </c> return type.</param>
    public PluginPackage Plugin(string id, string script, string[]? instructions = null, string? header = null, string? config = null, string version = "1.0.0")
    {
        string root = PluginTestDirectory.Plugin(
            _dir.Root,
            (++_folders).ToString(System.Globalization.CultureInfo.InvariantCulture),
            Manifest(id, version, instructions: string.Join(",", (instructions ?? []).Select(Instruction))),
            script);
        if (header is not null)
        {
            File.WriteAllText(Path.Combine(root, "ERB", "main.ERH"), header, new UTF8Encoding(true));
        }

        PluginLoadResult loaded = PluginPackage.Open(root);
        Assert.True(loaded.Package is not null, string.Join("\n", loaded.Problems.Select(p => p.ToString())));
        return loaded.Package;
    }

    private static string Instruction(string declaration)
    {
        int equals = declaration.LastIndexOf('=');
        string head = declaration[..equals];
        string handler = declaration[(equals + 1)..];
        string? returns = head.StartsWith("INT ", StringComparison.Ordinal) ? "INT"
            : head.StartsWith("STR ", StringComparison.Ordinal) ? "STR"
            : null;
        head = returns is null ? head : head[4..];
        int paren = head.IndexOf('(');
        string[] parameters = head[(paren + 1)..^1].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        string list = string.Join(",", parameters.Select(p => "\"" + p + "\""));
        string result = returns is null ? "" : $"\"returns\":\"{returns}\",";
        return $$"""{"name":"{{head[..paren]}}",{{result}}"params":[{{list}}],"handler":"{{handler}}"}""";
    }

    public static HyperaGameHost Game(
        string script,
        string? header = null,
        PluginPackage[]? plugins = null,
        CompilerOptions? options = null,
        RuntimeOptions? runtime = null,
        long? seed = null)
    {
        var vfs = new CompilerMemoryVfs();
        if (header is not null)
        {
            vfs.AddFile("ERH/HEADER.ERH", header);
        }

        vfs.AddFile("ERB/MAIN.ERB", script);
        return HyperaGameHost.LoadFromVfs(vfs, options: new HyperaGameLoadOptions
        {
            CompilerOptionsOverride = options ?? CompilerOptions.Default with { IgnoreUncalledFunction = false },
            Plugins = [.. plugins ?? []],
            RuntimeOptionsOverride = runtime,
            RandomSeed = seed,
        });
    }

    public static EngineStepStatus Start(HyperaGameHost host, string entry = "MAIN")
    {
        EmueraEngine engine = host.Engine;
        engine.PushEntryFrame(engine.Module.Functions.First(f => f.Name == entry));
        return engine.Step(2_000_000);
    }

    /// <summary>Runs <c>@MAIN</c> to its end and returns what it printed.</summary>
    public static string Run(HyperaGameHost host)
    {
        EngineStepStatus status = Start(host);
        if (host.Engine.FaultException is { } fault)
        {
            throw fault;
        }

        Assert.Equal(EngineStepStatus.Completed, status);
        return Output(host.Engine);
    }

    public static string Output(EmueraEngine engine)
    {
        var text = new StringBuilder();
        foreach (DisplayOperation operation in engine.CaptureSnapshot().Operations)
        {
            if (operation.Kind is DisplayOperationKind.PrintTextSpan or DisplayOperationKind.PrintButtonSpan)
            {
                text.Append(operation.Text);
            }
            else if (operation.Kind == DisplayOperationKind.NewLine)
            {
                text.Append('\n');
            }
        }

        return text.ToString();
    }
}
