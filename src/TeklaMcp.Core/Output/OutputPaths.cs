using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using TeklaMcp.Core.Protocol;

namespace TeklaMcp.Core.Output
{
    /// <summary>
    /// Where output may go. Protected roots are never written; if allowed roots are configured
    /// (env TEKLA_MCP_OUTPUT_ROOTS, ';'-separated), output_dir must be inside one of them. UNC folders are only accepted
    /// when an allowed root explicitly covers them.
    /// </summary>
    public sealed class OutputPathRules
    {
        public const string AllowedRootsVariable = "TEKLA_MCP_OUTPUT_ROOTS";

        public List<string> ProtectedRoots { get; } = new List<string>
        {
            @"C:\TeklaStructures",
            @"C:\Program Files",
            @"C:\Program Files (x86)",
            @"C:\Windows",
            @"C:\ProgramData\Trimble",
        };

        public List<string> AllowedRoots { get; } = new List<string>();

        /// <summary>Default rules plus system folders from the environment and TEKLA_MCP_OUTPUT_ROOTS.</summary>
        public static OutputPathRules FromEnvironment()
        {
            var rules = new OutputPathRules();
            foreach (string variable in new[] { "SystemRoot", "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432" })
            {
                string? value = Environment.GetEnvironmentVariable(variable);
                if (!string.IsNullOrWhiteSpace(value) && OutputDirectoryPolicy.IsFullyQualified(value!))
                {
                    rules.ProtectedRoots.Add(value!);
                }
            }

            string? programData = Environment.GetEnvironmentVariable("ProgramData");
            if (!string.IsNullOrWhiteSpace(programData) && OutputDirectoryPolicy.IsFullyQualified(programData!))
            {
                rules.ProtectedRoots.Add(Path.Combine(programData!, "Trimble"));
                rules.ProtectedRoots.Add(Path.Combine(programData!, "Tekla Structures"));
            }

            string? allowed = Environment.GetEnvironmentVariable(AllowedRootsVariable);
            foreach (string root in (allowed ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string r = root.Trim().Trim('"');
                if (OutputDirectoryPolicy.IsFullyQualified(r))
                {
                    rules.AllowedRoots.Add(r);
                }
            }

            return rules;
        }
    }

    /// <summary>Validates the user-supplied output folder. All file writes must stay inside it.</summary>
    public static class OutputDirectoryPolicy
    {
        /// <summary>8.3 short-name segments ("PROGRA~1") would hide protected folders from the textual check.</summary>
        private static readonly Regex ShortNameSegment = new Regex(@"^[^\\/~]{1,8}~\d+(\.[^\\/]{0,3})?$", RegexOptions.CultureInvariant);

        /// <summary>Returns the normalised absolute folder or throws INVALID_ARGUMENT.</summary>
        public static string Normalize(string? outputDir, OutputPathRules? rules = null)
        {
            rules ??= new OutputPathRules();
            string dir = (outputDir ?? "").Trim();
            if (dir.Length == 0)
            {
                throw Invalid("output_dir is required (absolute folder path, e.g. C:\\Out\\PDF).");
            }

            if (dir.IndexOfAny(new[] { '*', '?', '"', '<', '>', '|' }) >= 0 || dir.Any(char.IsControl))
            {
                throw Invalid("output_dir contains characters that are not allowed in a folder path: " + dir);
            }

            if (dir.StartsWith(@"\\?\", StringComparison.Ordinal) || dir.StartsWith(@"\\.\", StringComparison.Ordinal))
            {
                throw Invalid("Device paths (\\\\?\\ or \\\\.\\) are not allowed: " + dir);
            }

            if (!IsFullyQualified(dir))
            {
                throw Invalid("output_dir must be an absolute path (e.g. C:\\Out\\PDF), got: " + dir);
            }

            if (dir.IndexOf(':', 2) >= 0)
            {
                throw Invalid("output_dir must not contain ':' after the drive letter (alternate data streams): " + dir);
            }

            string full;
            try
            {
                full = TrimSeparators(Path.GetFullPath(dir));
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException || ex is System.Security.SecurityException)
            {
                throw Invalid("output_dir is not a valid folder path: " + dir + " (" + ex.Message + ")");
            }

            if (full.Split('\\', '/').Any(segment => ShortNameSegment.IsMatch(segment)))
            {
                throw Invalid("output_dir must use long folder names, not 8.3 short names: " + full);
            }

            string? root = Path.GetPathRoot(full);
            if (root != null && string.Equals(TrimSeparators(root), full, StringComparison.OrdinalIgnoreCase))
            {
                throw Invalid("output_dir must not be a drive or share root: " + full);
            }

            CheckRoots(full, rules);
            return full;
        }

        /// <summary>Protected/allowed checks only; also used by the bridge on the physical (link-resolved) path.</summary>
        public static void CheckRoots(string fullPath, OutputPathRules rules)
        {
            foreach (string p in rules.ProtectedRoots)
            {
                if (IsWithin(p, fullPath))
                {
                    throw Invalid("output_dir is inside a protected folder (" + p + "): " + fullPath);
                }
            }

            bool unc = fullPath.StartsWith(@"\\", StringComparison.Ordinal);
            if (rules.AllowedRoots.Count > 0 || unc)
            {
                if (!rules.AllowedRoots.Any(a => IsWithin(a, fullPath)))
                {
                    throw Invalid(unc
                        ? "Network (UNC) output folders are only allowed when listed in " + OutputPathRules.AllowedRootsVariable + ": " + fullPath
                        : "output_dir is outside the allowed folders (" + string.Join("; ", rules.AllowedRoots) + "): " + fullPath);
                }
            }
        }

        public static bool IsFullyQualified(string path)
        {
            if (path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/'))
            {
                return true;
            }

            // UNC: \\server\share\...
            if (path.StartsWith(@"\\", StringComparison.Ordinal) && path.Length > 2)
            {
                string[] parts = path.Substring(2).Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
                return parts.Length >= 2;
            }

            return false;
        }

        /// <summary>True when <paramref name="candidate"/> equals or is below <paramref name="root"/> (case-insensitive).</summary>
        public static bool IsWithin(string root, string candidate)
        {
            string r = TrimSeparators(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
            string c = TrimSeparators(Path.GetFullPath(candidate)) + Path.DirectorySeparatorChar;
            return c.StartsWith(r, StringComparison.OrdinalIgnoreCase);
        }

        private static string TrimSeparators(string path) => path.TrimEnd('\\', '/');

        private static BridgeException Invalid(string message) => new BridgeException(ErrorCodes.InvalidArgument, message);
    }

    /// <summary>Turns arbitrary drawing names/marks into safe Windows file names.</summary>
    public static class FileNameSanitizer
    {
        public const int DefaultMaxLength = 150;

        private static readonly HashSet<char> Invalid = new HashSet<char>("<>:\"/\\|?*".ToCharArray());

        private static readonly HashSet<string> ReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM\u00B9", "COM\u00B2", "COM\u00B3",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT\u00B9", "LPT\u00B2", "LPT\u00B3",
        };

        public static string Sanitize(string? name, int maxLength = DefaultMaxLength)
        {
            var sb = new StringBuilder();
            bool lastWasSpace = false;
            foreach (char ch in name ?? "")
            {
                char c = Invalid.Contains(ch) || char.IsControl(ch) ? '_' : ch;
                bool isSpace = char.IsWhiteSpace(c);
                if (isSpace && lastWasSpace)
                {
                    continue;
                }

                sb.Append(isSpace ? ' ' : c);
                lastWasSpace = isSpace;
            }

            string result = sb.ToString().Trim().TrimEnd('.', ' ');
            if (result.Length > maxLength)
            {
                int cut = maxLength;
                if (char.IsHighSurrogate(result[cut - 1]))
                {
                    cut--;
                }

                result = result.Substring(0, cut).TrimEnd('.', ' ');
            }

            if (result.Length == 0 || result == "." || result == "..")
            {
                return "_";
            }

            int dot = result.IndexOf('.');
            string stem = dot >= 0 ? result.Substring(0, dot) : result;
            if (ReservedNames.Contains(stem.Trim()))
            {
                result = "_" + result;
            }

            return result;
        }
    }
}
