using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Hypera.Bytecode;
using Hypera.Compiler;
using Hypera.Diagnostics;
using Hypera.Runtime;

namespace Hypera.Plugins;

/// <summary>What the engine runs for a game and its enabled plugins, and who runs which instruction.</summary>
/// <param name="Module">The linked module, or the game module itself when no plugin serves anything.</param>
/// <param name="Binding">The report of <see cref="PluginBinder.Bind"/>.</param>
public sealed record PluginLinkResult(BytecodeModule Module, BindingReport Binding);

/// <summary>
/// Puts a game and its plugins into one module in memory. The game's arrays are shared and keep their numbers;
/// each plugin's code is a segment of its own, its functions follow the game's and its variables are numbered
/// from <see cref="LinkedPlugins.FirstPluginSlot"/>.
/// </summary>
public static class PluginLinker
{
    /// <param name="gameModule">The game's own module.</param>
    /// <param name="plugins">The enabled plugins in the player's order. Ids are unique.</param>
    public static PluginLinkResult Link(BytecodeModule gameModule, ImmutableArray<PluginPackage> plugins)
    {
        ArgumentNullException.ThrowIfNull(gameModule);
        BytecodeModule game = gameModule.GameModule;
        if (plugins.IsDefault)
        {
            plugins = [];
        }

        if (plugins.Select(static p => p.Id).Distinct(StringComparer.Ordinal).Count() != plugins.Length)
        {
            throw new ArgumentException("Two of the plugins have the same id.", nameof(plugins));
        }

        if (plugins.IsEmpty && game.ExtensionImports.IsDefaultOrEmpty)
        {
            return new(game, BindingReport.Empty);
        }

        BindingCandidate[] candidates =
        [
            .. plugins.Select(p => new BindingCandidate(p.Id, p.Manifest.Instructions, p.Module.ExtensionImports, Obstacle(game, p))),
        ];
        BindingReport report = PluginBinder.Bind(game.ExtensionImports, candidates);

        ImmutableHashSet<string> linked = [.. report.Plugins.Where(static p => p.State == PluginBindingState.Linked).Select(static p => p.Id)];
        return linked.IsEmpty
            ? new(game, report)
            : new(Merge(game, [.. plugins.Where(p => linked.Contains(p.Id))], report), report);
    }

    /// <summary>Why a plugin cannot run together with a game.</summary>
    private static Diagnostic? Obstacle(BytecodeModule game, PluginPackage plugin)
    {
        BytecodeModule module = plugin.Module;
        if (module.CompilerOptions.SkiaRealNumericProfile != game.CompilerOptions.SkiaRealNumericProfile)
        {
            return PluginProblems.Error("HPX2101", plugin.Location, "'{0}' cannot be used with this game, because they treat decimal numbers differently.", plugin.Id);
        }

        foreach (FunctionDescriptor function in module.Functions)
        {
            string linkedName = plugin.Id + "!" + function.Name;
            if (game.FunctionExists(linkedName))
            {
                return PluginProblems.Error("HPX2102", plugin.Location, "'{0}' cannot be used with this game, because the game has a function named '@{1}'.", plugin.Id, linkedName);
            }
        }

        // A plugin that distinguishes case may hold names that the game's variable store would take for one.
        var names = new HashSet<string>(NameComparer(game));
        foreach (VariableSlotDescriptor variable in module.StaticVariables)
        {
            if (!names.Add(variable.Name))
            {
                return PluginProblems.Error("HPX2103", plugin.Location, "'{0}' cannot be used with this game, because its variable '{1}' differs from another one only by case.", plugin.Id, variable.Name);
            }
        }

        try
        {
            BytecodeVerifier.Verify(module);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return PluginProblems.Error("HPX2104", plugin.Location, "'{0}' cannot be used, because its code is damaged: {1}", plugin.Id, ex.Message);
        }

        return null;
    }

    private static StringComparer NameComparer(BytecodeModule game) =>
        game.CompilerOptions.IgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static BytecodeModule Merge(BytecodeModule game, ImmutableArray<PluginPackage> plugins, BindingReport report)
    {
        BytecodeVerifier.Verify(game);

        // Built-ins are shared by name. The game's module need not list all of them, so a variable store of the game
        // alone says which number each one has.
        var builtins = new VariableStore(game, new CharacterStore(game.CompilerOptions, game.ReplaceConfig), 0L);

        var functions = game.Functions.ToBuilder();
        var variables = ImmutableArray.CreateBuilder<VariableSlotDescriptor>();
        var slotsByName = new Dictionary<string, int>(NameComparer(game));
        var functionOwners = new Dictionary<string, PluginUnit>(NameComparer(game));
        var units = ImmutableArray.CreateBuilder<PluginUnit>(plugins.Length);

        foreach (PluginPackage plugin in plugins)
        {
            units.Add(Relocate(plugin, builtins, functions, variables, slotsByName, functionOwners));
        }

        ImmutableArray<PluginUnit> all = units.MoveToImmutable();

        int[] Bindings(string? importer, int count)
        {
            var bindings = new int[count];
            Array.Fill(bindings, -1);
            foreach (InstructionBinding binding in report.Instructions)
            {
                if (binding.ImporterId == importer && binding.ProviderId is { } provider && binding.Handler is { } handler)
                {
                    bindings[binding.ImportIndex] = all.First(u => u.Id == provider).Functions[handler];
                }
            }

            return bindings;
        }

        foreach (PluginUnit unit in all)
        {
            Bindings(unit.Id, unit.Package.Module.ExtensionImports.Length).CopyTo(unit.Bindings, 0);
        }

        return new BytecodeModule
        {
            Header = game.Header,
            ModuleFlags = game.ModuleFlags,
            CompilerOptions = game.CompilerOptions,
            ReplaceConfig = game.ReplaceConfig,
            Instructions = game.Instructions,
            DenseIntJumpTables = game.DenseIntJumpTables,
            SparseIntJumpTables = game.SparseIntJumpTables,
            StringJumpTables = game.StringJumpTables,
            IntConstants = game.IntConstants,
            StringConstants = game.StringConstants,
            Functions = functions.ToImmutable(),
            EventGroups = game.EventGroups,
            StaticVariables = [.. game.StaticVariables, .. variables],
            DefinedMacros = game.DefinedMacros,
            ExtensionImports = game.ExtensionImports,
            RequiredFeatures = game.RequiredFeatures,
            SourceMap = game.SourceMap,
            DefaultFunctionStaticSizes = game.DefaultFunctionStaticSizes,
            Linked = new LinkedPlugins
            {
                Game = game,
                Units = all,
                GameBindings = Bindings(null, game.ExtensionImports.Length),
                Report = report,
                Variables = variables.ToImmutable(),
                SlotsByName = slotsByName,
                FunctionOwners = functionOwners,
            },
        };
    }

    private static PluginUnit Relocate(
        PluginPackage plugin,
        VariableStore builtins,
        ImmutableArray<FunctionDescriptor>.Builder functions,
        ImmutableArray<VariableSlotDescriptor>.Builder variables,
        Dictionary<string, int> slotsByName,
        Dictionary<string, PluginUnit> functionOwners)
    {
        BytecodeModule module = plugin.Module;
        int functionBase = functions.Count;
        var byName = new Dictionary<string, int>(module.GetEngineFunctionNameMap().Count, ((Dictionary<string, int>)module.GetEngineFunctionNameMap()).Comparer);
        foreach ((string name, int index) in module.GetEngineFunctionNameMap())
        {
            byName.Add(name, functionBase + index);
        }

        var ownVariables = new Dictionary<string, string>(module.CompilerOptions.IgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var unit = new PluginUnit
        {
            Package = plugin,
            FunctionBase = functionBase,
            Bindings = new int[module.ExtensionImports.Length],
            Functions = byName,
            Variables = ownVariables,
        };

        var slots = new Dictionary<int, int>(module.StaticVariables.Length);
        foreach (VariableSlotDescriptor variable in module.StaticVariables)
        {
            if (IsBuiltin(variable))
            {
                slots[variable.SlotId] = builtins.BuiltinSlot(variable.Name)
                    ?? throw new InvalidOperationException($"The game has no built-in variable '{variable.Name}' for plugin '{plugin.Id}'.");
                continue;
            }

            int slot = LinkedPlugins.FirstPluginSlot + variables.Count;
            string stored = unit.StoredName(variable.Name);
            slots[variable.SlotId] = slot;
            ownVariables.TryAdd(variable.Name, stored);
            slotsByName.Add(stored, slot);
            variables.Add(variable with { SlotId = slot, Name = stored, Owner = unit });
        }

        int Slot(int slotId) => slotId < 0 ? slotId : slots[slotId];

        var code = new Instruction[module.Instructions.Length];
        for (int pc = 0; pc < code.Length; pc++)
        {
            // Only static slots and function ids change: jump targets, constants and jump tables belong to the segment.
            Instruction instruction = module.Instructions[pc];
            if (BytecodePostLinkOptimizer.TryGetDirectStaticSlot(in instruction, out int slot) && slot >= 0)
            {
                instruction = BytecodePostLinkOptimizer.WithStaticSlot(in instruction, slots[slot]);
            }
            else if (instruction.Op is OpCode.Call or OpCode.TryCall or OpCode.JumpFunc or OpCode.TryJumpFunc && instruction.Immediate >= 0)
            {
                instruction = instruction with { Immediate = instruction.Immediate + functionBase };
            }

            code[pc] = instruction;
        }

        unit.Code = new CodeSegment(
            unit,
            ImmutableCollectionsMarshal.AsImmutableArray(code),
            module.IntConstants,
            module.StringConstants,
            module.DenseIntJumpTables,
            module.SparseIntJumpTables,
            module.StringJumpTables,
            module.SourceMap);

        for (int i = 0; i < module.Functions.Length; i++)
        {
            FunctionDescriptor function = module.Functions[i];
            string linkedName = unit.LinkedName(function.Name);
            functionOwners.TryAdd(linkedName, unit);
            functions.Add(function with
            {
                FunctionId = functionBase + i,
                Name = linkedName,
                Parameters = [.. function.Parameters.Select(p => IsStaticParameter(function, p) ? p with { RegisterOrSlotIndex = Slot(p.RegisterOrSlotIndex) } : p)],
                LocalVariables =
                [
                    .. function.LocalVariables.Select(v => v.Scope is VariableScopeKind.FunctionDynamic or VariableScopeKind.Reference
                        ? v
                        : v with
                        {
                            SlotId = slots.GetValueOrDefault(v.SlotId, v.SlotId),
                            Name = v.Name.Contains('@', StringComparison.Ordinal) ? unit.StoredName(v.Name) : v.Name,
                            Owner = unit,
                        }),
                ],
                ArgSlotId = Slot(function.ArgSlotId),
                ArgsSlotId = Slot(function.ArgsSlotId),
                ArgfSlotId = Slot(function.ArgfSlotId),
                Segment = unit.Code,
            });
        }

        return unit;
    }

    private static bool IsBuiltin(VariableSlotDescriptor variable) =>
        !variable.IsGameDefined
        && (variable.Scope != VariableScopeKind.FunctionStatic || !variable.Name.Contains('@', StringComparison.Ordinal));

    /// <summary>Whether a parameter is a static variable, and its index therefore a slot number.</summary>
    private static bool IsStaticParameter(FunctionDescriptor function, FunctionParameterDescriptor parameter)
    {
        if (parameter.IsByRef || parameter.RegisterOrSlotIndex < 0)
        {
            return false;
        }

        int colon = parameter.Name.IndexOf(':');
        ReadOnlySpan<char> name = colon > 0 ? parameter.Name.AsSpan(0, colon) : parameter.Name;
        foreach (VariableSlotDescriptor local in function.LocalVariables)
        {
            if (local.Scope == VariableScopeKind.FunctionDynamic
                && local.SlotId == parameter.RegisterOrSlotIndex
                && local.ValueKind == parameter.ValueKind
                && name.Equals(local.Name, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }
}
