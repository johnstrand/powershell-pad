using System;
using System.Management.Automation.Language;
using System.Text;

namespace PsPad.WorkerHost
{
    internal static class PowerShellFormatter
    {
        /// <summary>
        /// Lightweight AST/token-aware indentation formatter used when PSScriptAnalyzer is not available.
        /// Normalizes line endings, trims trailing whitespace, and aligns braces/blocks with 4-space indentation.
        /// </summary>
        public static string FormatFallback(string script)
        {
            if (string.IsNullOrEmpty(script))
            {
                return string.Empty;
            }

            var normalized = script.Replace("\r\n", "\n").Replace("\r", "\n");
            var lines = normalized.Split('\n');

            // Use PowerShell tokenizer to ignore braces inside strings and comments
            Parser.ParseInput(normalized, out Token[] tokens, out _);

            var lineOpenDelta = new int[lines.Length];
            var lineCloseLeading = new int[lines.Length];

            if (tokens != null)
            {
                foreach (var token in tokens)
                {
                    if (token.Kind == TokenKind.LCurly)
                    {
                        var idx = token.Extent.StartLineNumber - 1;
                        if (idx >= 0 && idx < lines.Length)
                        {
                            lineOpenDelta[idx]++;
                        }
                    }
                    else if (token.Kind == TokenKind.RCurly)
                    {
                        var idx = token.Extent.StartLineNumber - 1;
                        if (idx >= 0 && idx < lines.Length)
                        {
                            if (lineOpenDelta[idx] > 0)
                            {
                                lineOpenDelta[idx]--;
                            }
                            else
                            {
                                lineCloseLeading[idx]++;
                            }
                        }
                    }
                }
            }

            var sb = new StringBuilder(normalized.Length + 64);
            int indent = 0;

            for (int i = 0; i < lines.Length; i++)
            {
                var trimmed = lines[i].Trim();
                if (trimmed.Length == 0)
                {
                    if (i < lines.Length - 1)
                    {
                        sb.Append("\r\n");
                    }
                    continue;
                }

                // Dedent for leading closing braces on this line
                var leadingCloses = lineCloseLeading[i];
                indent = Math.Max(0, indent - leadingCloses);

                // Also handle '} else {' or '} catch {' where token tracking had 1 open and 1 close on same line
                if (trimmed.StartsWith("}", StringComparison.Ordinal) && leadingCloses == 0 && indent > 0)
                {
                    // Single-line '} else {' decremented openDelta by matching its own '{', so temporarily dedent this line
                    sb.Append(' ', (indent - 1) * 4);
                }
                else
                {
                    sb.Append(' ', indent * 4);
                }

                sb.Append(trimmed);
                if (i < lines.Length - 1)
                {
                    sb.Append("\r\n");
                }

                indent = Math.Max(0, indent + lineOpenDelta[i]);
            }

            return sb.ToString();
        }
    }
}
