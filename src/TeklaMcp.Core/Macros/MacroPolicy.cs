using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using TeklaMcp.Core.Protocol;

namespace TeklaMcp.Core.Macros
{
    public sealed class MacroFinding
    {
        public int Line { get; set; }
        public string Rule { get; set; } = "";
        public string Reason { get; set; } = "";
        public string Excerpt { get; set; } = "";
    }

    /// <summary>
    /// Name/scope validation for run_macro plus an ADVISORY static scan. The scan cannot prove a macro is harmless
    /// (C# can hide intent), so it never authorises anything: run_macro only runs macros whose SHA-256 the user has put
    /// on the allow-list (<see cref="MacroAllowList"/>). Findings are shown to help the user decide.
    /// </summary>
    public static class MacroPolicy
    {
        public const string ScopeModeling = "modeling";
        public const string ScopeDrawings = "drawings";

        private static readonly (string Id, Regex Pattern, string Reason)[] CodeRules =
        {
            ("commit", R(@"\bCommitChanges\b"), "commits changes to the Tekla database"),
            ("object-write", R(@"\.\s*(Modify|Insert|Delete)\b"), "modifies, inserts or deletes objects"),
            ("model-operation", R(@"\bOperation\s*\.\s*(MoveObject\w*|CopyObject\w*|Combine|Split\w*|Ungrouping|Group|ExplodeBentPlate|" +
                                  @"Create\w*BentPlate\w*|AddToPourUnit|RemoveFromPourUnit|CalculatePourUnits|SetHandlePoints|ConvertPartToItem|" +
                                  @"CreateShapeFromGeometry|Freeze|Open|Save\w*|dot\w*)\b"), "changes the model or opens/saves models"),
            ("operation-alias", R(@"\busing\s+static\s+[\w.]*\bOperation\b|\busing\s+\w+\s*=\s*[\w.]*\bOperation\b"),
                "an alias hides Operation calls from this check"),
            ("nested-macro", R(@"\bRunMacro\b"), "starts another macro that would not be checked"),
            ("drawing-write", R(@"\b(SaveActiveDrawing|UpdateDrawing|IssueDrawing|UnissueDrawing|PlaceViews)\b"), "saves or changes drawings"),
            ("drawing-close-save", R(@"\bCloseActiveDrawing\s*\(\s*true"), "closes a drawing and saves it"),
            ("user-property", R(@"\bSetUserProperty\b"), "writes user-defined attributes"),
            ("file-write", R(@"\b(File|Directory|FileInfo|DirectoryInfo)\s*\.\s*(Write\w*|Append\w*|Create\w*|Copy\w*|Move\w*|Delete|Replace|Open\w*|SetAttributes)\b|" +
                             @"\bnew\s+(StreamWriter|FileStream|BinaryWriter|FileInfo|DirectoryInfo)\b|\.\s*(CopyTo|MoveTo)\s*\("),
                "writes, moves or deletes files outside the tool's control"),
            ("process", R(@"\bProcess\s*\.\s*Start\b|\bProcessStartInfo\b|\bnew\s+Process\b"), "starts external programs"),
            ("network", R(@"\b(HttpClient|WebClient|WebRequest|TcpClient|UdpClient|Socket)\b"), "uses the network"),
            ("native-code", R(@"\bDllImport\b|\bextern\s"), "calls native code"),
            ("reflection", R(@"\b(Assembly\s*\.\s*Load\w*|Activator\s*\.\s*CreateInstance|InvokeMember|GetMethod|Type\s*\.\s*GetType|dynamic|CSharpCodeProvider)\b|System\.Reflection\.Emit"),
                "reflection or generated code would bypass these checks"),
            ("dynamic-akit-command", R(@"\b(Callback|PushButton|ValueChange|CommandStart|TableSelect|ListSelect)\s*\(\s*[^""@\s)]"),
                "a Tekla command built at run time cannot be checked"),
        };

        private static readonly (string Id, Regex Pattern, string Reason)[] LiteralRules =
        {
            ("save-command", R(@"save"), "save command or dialog"),
            ("delete-command", R(@"delete|erase|purge|remove"), "delete/remove command"),
            ("modify-command", R(@"modify"), "dialog Modify applies changes to selected objects"),
            ("numbering-command", R(@"numbering|renumber"), "numbering changes marks in the model"),
            ("model-edit-command", R(@"^acmd_(copy|move|split|combine|explode|mirror|rotate|cut|fit|join|update|create_(beam|column|plate|part|bolt|weld|component|connection|polybeam|contour))"),
                "creates or edits model objects"),
        };

        public static string ValidateName(string? name)
        {
            string n = (name ?? "").Trim();
            if (n.Length == 0 || n.Length > 120)
            {
                throw Invalid("name must be a macro file name such as \"MyMacro.cs\".");
            }

            if (n.IndexOfAny(new[] { '\\', '/', ':' }) >= 0 || n.Contains("..") || n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw Invalid("name must be a plain file name without folders: " + n);
            }

            if (!n.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                throw Invalid("Only C# macros (*.cs) can be run: " + n);
            }

            return n;
        }

        public static string ValidateScope(string? scope)
        {
            string s = (scope ?? ScopeModeling).Trim().ToLowerInvariant();
            if (s != ScopeModeling && s != ScopeDrawings)
            {
                throw Invalid("scope must be \"modeling\" or \"drawings\".");
            }

            return s;
        }

        public static List<MacroFinding> Scan(string source)
        {
            var lexed = CSharpLexer.Split(source ?? "");
            string[] lines = (source ?? "").Replace("\r\n", "\n").Split('\n');
            string[] codeLines = Normalize(lexed.Code).Replace("\r\n", "\n").Split('\n');
            var findings = new List<MacroFinding>();

            for (int i = 0; i < codeLines.Length; i++)
            {
                foreach (var rule in CodeRules)
                {
                    if (rule.Pattern.IsMatch(codeLines[i]))
                    {
                        findings.Add(Finding(i + 1, rule.Id, rule.Reason, lines));
                    }
                }
            }

            foreach (var (line, text) in lexed.Literals)
            {
                foreach (var rule in LiteralRules)
                {
                    if (rule.Pattern.IsMatch(text))
                    {
                        findings.Add(Finding(line, rule.Id, rule.Reason + " (\"" + Shorten(text, 60) + "\")", lines));
                    }
                }
            }

            return findings.OrderBy(f => f.Line).ThenBy(f => f.Rule, StringComparer.Ordinal).ToList();
        }

        /// <summary>Undo identifier tricks: "@Modify" → "Modify", "\\u0044elete" → "Delete".</summary>
        private static string Normalize(string code)
        {
            string decoded = Regex.Replace(code, @"\\u([0-9A-Fa-f]{4})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
            return Regex.Replace(decoded, @"@(?=[A-Za-z_])", "");
        }

        private static MacroFinding Finding(int line, string id, string reason, string[] lines) => new MacroFinding
        {
            Line = line,
            Rule = id,
            Reason = reason,
            Excerpt = line - 1 < lines.Length ? Shorten(lines[line - 1].Trim(), 120) : "",
        };

        private static string Shorten(string s, int max) => s.Length <= max ? s : s.Substring(0, max) + "...";

        private static Regex R(string pattern) => new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static BridgeException Invalid(string message) => new BridgeException(ErrorCodes.InvalidArgument, message);
    }

    /// <summary>Minimal C# lexer: blanks comments and string contents in code, collects string literals with line numbers.</summary>
    internal static class CSharpLexer
    {
        internal sealed class Result
        {
            public string Code { get; set; } = "";
            public List<(int Line, string Text)> Literals { get; } = new List<(int, string)>();
        }

        public static Result Split(string src)
        {
            var result = new Result();
            var code = new StringBuilder(src.Length);
            int line = 1;
            int i = 0;
            while (i < src.Length)
            {
                char c = src[i];
                char next = i + 1 < src.Length ? src[i + 1] : '\0';
                if (c == '/' && next == '/')
                {
                    while (i < src.Length && src[i] != '\n')
                    {
                        code.Append(' ');
                        i++;
                    }

                    continue;
                }

                if (c == '/' && next == '*')
                {
                    i += 2;
                    code.Append("  ");
                    while (i < src.Length && !(src[i] == '*' && i + 1 < src.Length && src[i + 1] == '/'))
                    {
                        line += Keep(code, src[i]);
                        i++;
                    }

                    i = Math.Min(src.Length, i + 2);
                    code.Append("  ");
                    continue;
                }

                bool verbatim = (c == '@' && next == '"') || (c == '$' && next == '@') || (c == '@' && next == '$');
                bool interpolated = c == '$' || (c == '@' && next == '$');
                if (c == '"' || verbatim || (c == '$' && next == '"'))
                {
                    int startLine = line;
                    while (i < src.Length && src[i] != '"')
                    {
                        code.Append(src[i]);
                        i++;
                    }

                    code.Append('"');
                    i++;
                    var literal = new StringBuilder();
                    while (i < src.Length)
                    {
                        char ch = src[i];
                        if (!verbatim && ch == '\\' && i + 1 < src.Length)
                        {
                            literal.Append(src[i + 1]);
                            code.Append("  ");
                            i += 2;
                            continue;
                        }

                        if (ch == '"')
                        {
                            if (verbatim && i + 1 < src.Length && src[i + 1] == '"')
                            {
                                literal.Append('"');
                                code.Append("  ");
                                i += 2;
                                continue;
                            }

                            break;
                        }

                        if (!verbatim && ch == '\n')
                        {
                            break;
                        }

                        literal.Append(ch);
                        line += interpolated ? KeepVisible(code, ch) : Keep(code, ch);
                        i++;
                    }

                    code.Append('"');
                    i++;
                    result.Literals.Add((startLine, literal.ToString()));
                    continue;
                }

                if (c == '\'')
                {
                    code.Append(c);
                    i++;
                    while (i < src.Length && src[i] != '\'' && src[i] != '\n')
                    {
                        code.Append(' ');
                        i += src[i] == '\\' ? 2 : 1;
                    }

                    if (i < src.Length && src[i] == '\'')
                    {
                        code.Append('\'');
                        i++;
                    }

                    continue;
                }

                if (c == '\n')
                {
                    line++;
                }

                code.Append(c);
                i++;
            }

            result.Code = code.ToString();
            return result;
        }

        /// <summary>Interpolated strings: keep the text so code inside {holes} is still checked; returns 1 for a newline.</summary>
        private static int KeepVisible(StringBuilder code, char ch)
        {
            code.Append(ch);
            return ch == '\n' ? 1 : 0;
        }

        /// <summary>Keeps line breaks (for line numbers) and blanks everything else; returns 1 for a newline.</summary>
        private static int Keep(StringBuilder code, char ch)
        {
            if (ch == '\n')
            {
                code.Append('\n');
                return 1;
            }

            code.Append(ch == '\r' ? '\r' : ' ');
            return 0;
        }
    }
}
