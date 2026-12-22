using System.Collections.Immutable;
using Hypera.Bytecode;
using Hypera.Diagnostics;

namespace Hypera.Compiler;

/// <summary>
/// An extension instruction known to a <see cref="SymbolTable"/>, from an ERH declaration or from the
/// import table of a compiled module.
/// </summary>
public sealed class ExtensionDeclaration(ExtensionSignature signature, bool isForm, SourceSpan span, string? filePath)
{
    public ExtensionSignature Signature { get; } = signature;
    public bool IsForm { get; } = isForm;
    public SourceSpan Span { get; } = span;
    public string? FilePath { get; } = filePath;

    /// <summary>Position in <see cref="BytecodeModule.ExtensionImports"/>.</summary>
    public int Index { get; internal set; }

    public string Name => Signature.Name;
    public bool IsStatement => Signature.ReturnKind == ExtensionValueKind.None;

    /// <summary>The declaration as a game writes it in an ERH file.</summary>
    public string DeclaredForm
    {
        get
        {
            ImmutableArray<ExtensionParameter> parameters = Signature.Parameters;
            var parts = new string[parameters.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                ExtensionParameter p = parameters[i];
                bool repeats = Signature.IsVariadic && i == parts.Length - 1;
                string type = p.Kind switch
                {
                    ExtensionValueKind.Int => "INT",
                    ExtensionValueKind.Str => IsForm && i == parts.Length - 1 ? "FORM" : "STR",
                    ExtensionValueKind.IntRef => "REF",
                    _ => "REFS",
                };
                string name = string.IsNullOrEmpty(p.Name) ? string.Empty : " " + p.Name;
                parts[i] = type + (repeats ? "..." : string.Empty) + name + (p.IsOptional && !repeats ? "?" : string.Empty);
            }

            string directive = Signature.ReturnKind switch
            {
                ExtensionValueKind.Int => "#HPR_FUNC",
                ExtensionValueKind.Str => "#HPR_FUNCS",
                _ => "#HPR_INSTR",
            };
            return $"{directive} {Name}({string.Join(", ", parts)})";
        }
    }
}

public sealed partial class SymbolTable
{
    /// <summary>Names with this prefix belong to the engine.</summary>
    public const string ReservedPrefix = "HPR_";

    private readonly List<ExtensionDeclaration> _extensions = [];
    private readonly Dictionary<string, ExtensionDeclaration> _extensionsByName = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Declared extension instructions, in import-table order.</summary>
    public IReadOnlyList<ExtensionDeclaration> Extensions => _extensions;

    public bool TryGetExtension(string name, out ExtensionDeclaration declaration)
    {
        if (_extensionsByName.TryGetValue(name, out ExtensionDeclaration? found)
            && (_options.IgnoreCase || string.Equals(found.Name, name, StringComparison.Ordinal)))
        {
            declaration = found;
            return true;
        }

        declaration = null!;
        return false;
    }

    public static bool HasReservedPrefix(string name) => name.StartsWith(ReservedPrefix, StringComparison.OrdinalIgnoreCase);

    internal static bool ReportReservedPrefix(string name, SourceSpan span, string? filePath, DiagnosticBag diagnostics)
    {
        if (!HasReservedPrefix(name))
        {
            return false;
        }

        diagnostics.ReportError("ERA1915", $"'{name}' cannot be declared: names that start with 'HPR_' are reserved for the engine.", span, filePath, null, [name]);
        return true;
    }

    /// <summary>Reports a local variable that would hide an extension instruction, or takes a reserved name.</summary>
    internal bool ReportLocalVariableNameClash(string name, SourceSpan span, string? filePath, DiagnosticBag diagnostics)
    {
        if (ReportReservedPrefix(name, span, filePath, diagnostics))
        {
            return true;
        }

        if (!TryGetExtension(name, out _))
        {
            return false;
        }

        diagnostics.ReportError("ERA1919", $"The variable '{name}' has the name of a declared extension instruction.", span, filePath, null, [name]);
        return true;
    }

    internal void DeclareExtension(ExtensionDeclaration declaration, DiagnosticBag diagnostics)
    {
        string name = declaration.Name;
        if (ReportReservedPrefix(name, declaration.Span, declaration.FilePath, diagnostics))
        {
            return;
        }

        bool ignoreFuncCase = _options.IgnoreCase && !_options.CompatiFunctionNoIgnoreCase;
        if (IsReservedKeyword(name)
            || IsFunctionLocalBuiltinName(name)
            || BuiltinInstructionCatalog.TryGet(name, _options.IgnoreCase, _options.UseScopedVariableInstruction, out _)
            || BuiltinMethodCatalog.TryGet(name, ignoreFuncCase, _options.SkiaRealNumericProfile, out _)
            || BuiltinVariableCatalog.TryGet(name, _options.IgnoreCase, _options.SkiaRealNumericProfile, out _))
        {
            diagnostics.ReportError("ERA1917", $"The extension instruction '{name}' has the name of a built-in instruction, function, variable or keyword.", declaration.Span, declaration.FilePath, null, [name]);
            return;
        }

        if (_extensionsByName.TryGetValue(name, out ExtensionDeclaration? existing))
        {
            if (!existing.Signature.Equals(declaration.Signature) || existing.IsForm != declaration.IsForm)
            {
                diagnostics.ReportError("ERA1916", $"'{name}' is already declared differently: {existing.DeclaredForm}", declaration.Span, declaration.FilePath, null, [name, existing.DeclaredForm]);
            }

            return;
        }

        AddExtension(declaration);
    }

    /// <summary>Takes over an import table as it is; its order gives the indexes that the code uses.</summary>
    internal void ImportExtensions(ImmutableArray<ExtensionImport> imports)
    {
        foreach (ExtensionImport import in imports)
        {
            AddExtension(new ExtensionDeclaration(import.Signature, import.IsForm, default, null));
        }
    }

    /// <summary>Fixes the import order, so that it does not depend on where the declarations are written.</summary>
    internal void SortExtensions()
    {
        _extensions.Sort(static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        for (int i = 0; i < _extensions.Count; i++)
        {
            _extensions[i].Index = i;
        }
    }

    /// <summary>Checks against names that are only known after all sources have been scanned.</summary>
    internal void ValidateExtensionNames(DiagnosticBag diagnostics)
    {
        foreach (ExtensionDeclaration d in _extensions)
        {
            if (_macros.ContainsKey(d.Name))
            {
                diagnostics.ReportError("ERA1918", $"The extension instruction '{d.Name}' has the name of a #DEFINE macro.", d.Span, d.FilePath, null, [d.Name]);
            }
            else if (_globalVariables.ContainsKey(d.Name))
            {
                diagnostics.ReportError("ERA1919", $"The variable '{d.Name}' has the name of a declared extension instruction.", d.Span, d.FilePath, null, [d.Name]);
            }
            else if (_funcRefs.ContainsKey(d.Name)
                || _allFunctions.Any(f => string.Equals(f.Name, d.Name, StringComparison.OrdinalIgnoreCase)))
            {
                diagnostics.ReportError("ERA1920", $"The extension instruction '{d.Name}' has the name of a function of the game.", d.Span, d.FilePath, null, [d.Name]);
            }
        }
    }

    private void AddExtension(ExtensionDeclaration declaration)
    {
        declaration.Index = _extensions.Count;
        _extensions.Add(declaration);
        _extensionsByName[declaration.Name] = declaration;
    }
}
