using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TeklaMcp.Core.Macros
{
    /// <summary>
    /// The user's list of approved macros, by SHA-256 of the file content. One entry per line:
    ///   &lt;64 hex chars&gt;  [anything else, e.g. file name]  [# comment]
    /// Blank lines and lines starting with # are ignored. Only the user edits this file; no tool writes it, so an
    /// LLM cannot approve a macro by itself. Changing a macro changes its hash, so it must be approved again.
    /// </summary>
    public sealed class MacroAllowList
    {
        public const string FileVariable = "TEKLA_MCP_MACRO_ALLOWLIST";

        private static readonly Regex HashPattern = new Regex("^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant);

        private readonly HashSet<string> _hashes;

        private MacroAllowList(string path, HashSet<string> hashes)
        {
            Path = path;
            _hashes = hashes;
        }

        public string Path { get; }

        public int Count => _hashes.Count;

        /// <summary>TEKLA_MCP_MACRO_ALLOWLIST, else %LOCALAPPDATA%\TeklaMcp\macro-allowlist.txt.</summary>
        public static string DefaultPath()
        {
            string? fromEnv = Environment.GetEnvironmentVariable(FileVariable);
            if (!string.IsNullOrWhiteSpace(fromEnv))
            {
                return fromEnv!.Trim().Trim('"');
            }

            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return System.IO.Path.Combine(local, "TeklaMcp", "macro-allowlist.txt");
        }

        /// <summary>Loads the list; a missing file is an empty list.</summary>
        public static MacroAllowList Load(string path)
        {
            var hashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(path))
            {
                foreach (string raw in File.ReadAllLines(path))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#')
                    {
                        continue;
                    }

                    string first = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)[0];
                    if (HashPattern.IsMatch(first))
                    {
                        hashes.Add(first.ToLowerInvariant());
                    }
                }
            }

            return new MacroAllowList(path, hashes);
        }

        public bool Contains(string sha256Hex) => _hashes.Contains(sha256Hex ?? "");

        public static string Sha256Hex(byte[] content)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return string.Concat(sha.ComputeHash(content).Select(b => b.ToString("x2")));
            }
        }

        /// <summary>The line the user adds to approve a macro.</summary>
        public static string EntryLine(string sha256Hex, string macroPath) =>
            sha256Hex + "  " + System.IO.Path.GetFileName(macroPath) + "  # " + macroPath;

        /// <summary>Template written next to the documentation (never by a tool at run time).</summary>
        public static string FileHeader() => new StringBuilder()
            .AppendLine("# Tekla MCP – approved macros (run_macro runs only these).")
            .AppendLine("# One line per macro: <sha256> <name> # <path>. run_macro reports the exact line to add.")
            .ToString();
    }
}
