using System.Globalization;

namespace Hypera.Localization;

/// <summary>
/// What the engine says while a game runs, in the language of the user of the engine that runs on this thread. An
/// engine enters its language for the time of a call, so that code without a reference to it, such as a variable
/// store, speaks it too.
/// </summary>
internal static class EngineText
{
    [ThreadStatic]
    private static string? _language;

    [ThreadStatic]
    private static int _depth;

    /// <summary>Whether a running engine is what speaks on this thread.</summary>
    public static bool IsRunning => _depth > 0;

    /// <summary>Null stands for the default of the program, <see cref="HyperaLocalizer.CurrentLocale"/>.</summary>
    public static string? Language => _language;

    public static Scope Use(string? language)
    {
        var scope = new Scope(_language);
        _language = language;
        _depth++;
        return scope;
    }

    public static string Of(string key, params ReadOnlySpan<object?> args)
    {
        var texts = new string[args.Length];
        for (int i = 0; i < args.Length; i++)
        {
            texts[i] = Convert.ToString(args[i], CultureInfo.InvariantCulture) ?? string.Empty;
        }

        return HyperaLocalizer.Default.Format(key, _language, fallbackTemplate: null, texts);
    }

    internal readonly ref struct Scope(string? previous)
    {
        public void Dispose()
        {
            _language = previous;
            _depth--;
        }
    }
}
