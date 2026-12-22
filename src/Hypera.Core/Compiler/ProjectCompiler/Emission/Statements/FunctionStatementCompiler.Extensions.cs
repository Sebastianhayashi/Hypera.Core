using System.Collections.Immutable;
using Hypera.Bytecode;
using Hypera.Diagnostics;

namespace Hypera.Compiler;

public sealed partial class ErbProjectCompiler
{
    private sealed partial class FunctionStatementCompiler
    {
        /// <summary>Compiles a line that starts with the name of a declared extension instruction.</summary>
        private void CompileExtensionStatement(
            ExtensionDeclaration declaration,
            ReadOnlySpan<char> rawAfterName,
            PreprocessedLine line,
            int col1Based,
            int nameLength,
            SourceSpan lineSpan)
        {
            bool hasSpace = !rawAfterName.IsEmpty
                && (rawAfterName[0] is ' ' or '\t' || (_options.SystemAllowFullSpace && rawAfterName[0] == '\u3000'));
            if (!rawAfterName.IsEmpty && !hasSpace && IsCommentStartAt(rawAfterName, 0, _options.EnableSpecialCommentPrefixes, _isDebugMode))
            {
                rawAfterName = ReadOnlySpan<char>.Empty;
            }

            if (!declaration.IsStatement)
            {
                CompileBareMethodCallStatement(declaration.Name, rawAfterName, line, col1Based, lineSpan);
                return;
            }

            if (!rawAfterName.IsEmpty && !hasSpace)
            {
                _diagnostics.ReportError(
                    "ERA1506",
                    $"Unexpected character '{rawAfterName[0]}' immediately after instruction '{declaration.Name}'.",
                    lineSpan,
                    _fn.FilePath,
                    null,
                    [declaration.Name, rawAfterName[0].ToString()]);
                return;
            }

            if (_fn.IsMethod)
            {
                _diagnostics.ReportError(
                    "ERA1540",
                    $"Instruction '{declaration.Name}' is forbidden inside '#FUNCTION'/'#FUNCTIONS' method '@{_fn.Name}'.",
                    lineSpan,
                    _fn.FilePath,
                    null,
                    [declaration.Name, _fn.Name]);
                return;
            }

            ImmutableArray<ExprNode?> args = declaration.IsForm
                ? ParseExtensionFormArguments(declaration, rawAfterName, line, col1Based + nameLength, lineSpan)
                : ParseExtensionArguments(rawAfterName, line, col1Based + nameLength, lineSpan);

            args = _exprParser.BindExtensionArguments(declaration, args, lineSpan, _fn.FilePath, _diagnostics);
            _emitter.EmitExtensionCall(declaration, args, dstReturnReg: 0, isMethodCall: false);
        }

        private ImmutableArray<ExprNode?> ParseExtensionArguments(
            ReadOnlySpan<char> text,
            PreprocessedLine line,
            int col1Based,
            SourceSpan lineSpan)
        {
            var result = ImmutableArray.CreateBuilder<ExprNode?>();
            ReadOnlySpan<char> clean = TrimSpaces(StripComment(text));
            if (clean.IsEmpty)
            {
                return [];
            }

            int lead = text.Length - TrimLeadingSpaces(text).Length;
            TokenStream ts = MakeStream(clean.ToString(), line, col1Based + lead, lineSpan);
            while (!ts.IsAtEnd)
            {
                if (ts.Match(ErbTokenKind.Comma))
                {
                    result.Add(null);
                    continue;
                }

                result.Add(_exprParser.ParseExpression(ts, _fn, _fn.FilePath, _diagnostics, stopAtComma: true));
                if (!ts.Match(ErbTokenKind.Comma))
                {
                    break;
                }
            }

            if (!ts.IsAtEnd)
            {
                string tok = ts.Current.Text ?? ts.Current.Kind.ToString();
                _diagnostics.ReportError("ERA1596", $"Unexpected token '{tok}' in argument list.", ts.Current.Span, _fn.FilePath, null, ["argument list", tok]);
            }

            return result.ToImmutable();
        }

        /// <summary>Everything after the comma that precedes the <c>FORM</c> parameter is FORM text.</summary>
        private ImmutableArray<ExprNode?> ParseExtensionFormArguments(
            ExtensionDeclaration declaration,
            ReadOnlySpan<char> text,
            PreprocessedLine line,
            int col1Based,
            SourceSpan lineSpan)
        {
            int before = declaration.Signature.Parameters.Length - 1;
            int start;
            ImmutableArray<ExprNode?> head = [];
            if (before == 0)
            {
                // As PRINTFORM does: only the separator goes, further spaces belong to the text.
                start = text.IsEmpty ? 0 : 1;
            }
            else
            {
                start = FindFormStart(text, before);
                if (start < 0)
                {
                    return ParseExtensionArguments(text, line, col1Based, lineSpan);
                }

                head = ParseExtensionArguments(text[..(start - 1)], line, col1Based, lineSpan);
                while (start < text.Length && (text[start] is ' ' or '\t'))
                {
                    start++;
                }
            }

            var result = ImmutableArray.CreateBuilder<ExprNode?>(before + 1);
            result.AddRange(head);
            while (result.Count < before)
            {
                result.Add(null);
            }

            string form = text[start..].ToString();
            result.Add(form.Length == 0 && declaration.Signature.Parameters[before].IsOptional
                ? null
                : ParseFormString(form, line, col1Based + start, lineSpan));
            return result.ToImmutable();
        }

        /// <summary>Returns the position after the <paramref name="commas"/>th top-level comma, or -1.</summary>
        private int FindFormStart(ReadOnlySpan<char> text, int commas)
        {
            int depth = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (TrySkipStringLiteral(text, ref i))
                {
                    i--;
                    continue;
                }

                char c = text[i];
                if (c is '(' or '[')
                {
                    depth++;
                }
                else if (c is ')' or ']')
                {
                    depth--;
                }
                else if (c == ';' && IsCommentStartAt(text, i, _options.EnableSpecialCommentPrefixes, _isDebugMode))
                {
                    return -1;
                }
                else if (c == ',' && depth == 0 && --commas == 0)
                {
                    return i + 1;
                }
            }

            return -1;
        }
    }
}
