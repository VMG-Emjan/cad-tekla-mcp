using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using TeklaMcp.Core.Contracts;
using TeklaMcp.Core.Drawings;
using TeklaMcp.Core.Protocol;

namespace TeklaMcp.Core.Output
{
    /// <summary>
    /// File name templates. Tokens: {plot_file_name} {mark} {name} {title1} {title2} {title3} {kind} {id}.
    /// {mark} is the mark without brackets. Empty result falls back to mark, then id.
    /// </summary>
    public static class OutputNaming
    {
        public const string DefaultTemplate = "{plot_file_name}";

        private static readonly Regex TokenRegex = new Regex(@"\{([a-z0-9_]+)\}", RegexOptions.CultureInvariant);

        private static readonly HashSet<string> Tokens = new HashSet<string>(StringComparer.Ordinal)
        {
            "plot_file_name", "mark", "name", "title1", "title2", "title3", "kind", "id",
        };

        public static void Validate(string? template)
        {
            if (string.IsNullOrWhiteSpace(template))
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "name_template must not be empty.");
            }

            foreach (Match m in TokenRegex.Matches(template!))
            {
                if (!Tokens.Contains(m.Groups[1].Value))
                {
                    throw new BridgeException(ErrorCodes.InvalidArgument,
                        "Unknown token {" + m.Groups[1].Value + "} in name_template. Allowed: " +
                        string.Join(", ", Tokens.Select(t => "{" + t + "}")));
                }
            }

            string withoutTokens = TokenRegex.Replace(template!, "");
            if (withoutTokens.IndexOf('{') >= 0 || withoutTokens.IndexOf('}') >= 0)
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "Unbalanced braces in name_template: " + template);
            }
        }

        /// <summary>Renders the base file name (no extension, already sanitised).</summary>
        public static string Render(string template, DrawingRecord d)
        {
            string mark = Wildcard.StripBrackets(d.Mark);
            string rendered = TokenRegex.Replace(template, m => Value(m.Groups[1].Value, d, mark)).Trim();
            if (rendered.Length == 0 || rendered.All(c => c == '-' || c == '_' || c == ' ' || c == '.'))
            {
                rendered = mark.Length > 0 ? mark : d.Id;
            }

            return FileNameSanitizer.Sanitize(rendered);
        }

        private static string Value(string token, DrawingRecord d, string mark)
        {
            switch (token)
            {
                case "plot_file_name": return StripKnownExtension(d.PlotFileName ?? "");
                case "mark": return mark;
                case "name": return d.Name;
                case "title1": return d.Title1;
                case "title2": return d.Title2;
                case "title3": return d.Title3;
                case "kind": return DrawingKinds.Key(d.Kind);
                case "id": return d.Id;
                default: return "";
            }
        }

        private static string StripKnownExtension(string fileName)
        {
            string ext = Path.GetExtension(fileName);
            return ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase) || ext.Equals(".dwg", StringComparison.OrdinalIgnoreCase) ||
                   ext.Equals(".dxf", StringComparison.OrdinalIgnoreCase) || ext.Equals(".plt", StringComparison.OrdinalIgnoreCase)
                ? fileName.Substring(0, fileName.Length - ext.Length)
                : fileName;
        }
    }

    public sealed class PlannedFile
    {
        public PlannedFile(DrawingRecord drawing, string relativePath, string fullPath, bool exists)
        {
            Drawing = drawing;
            RelativePath = relativePath;
            FullPath = fullPath;
            Exists = exists;
        }

        public DrawingRecord Drawing { get; }
        public string RelativePath { get; }
        public string FullPath { get; }
        public bool Exists { get; }
    }

    public sealed class OutputPlan
    {
        public string OutputDir { get; set; } = "";
        public List<PlannedFile> Files { get; } = new List<PlannedFile>();

        /// <summary>Target paths produced by more than one drawing (always an error).</summary>
        public Dictionary<string, List<string>> Duplicates { get; } = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        public IEnumerable<PlannedFile> Existing => Files.Where(f => f.Exists);
    }

    /// <summary>Plans target paths for a set of drawings and enforces the overwrite policy.</summary>
    public static class OutputPlanner
    {
        public const int MaxPathLength = 240;

        public static OutputPlan Plan(IReadOnlyList<DrawingRecord> drawings, OutputOptions options, string outputDir, string extension,
            Func<string, bool> fileExists)
        {
            OutputNaming.Validate(options.NameTemplate);
            if (string.IsNullOrEmpty(extension) || extension[0] != '.')
            {
                throw new ArgumentException("Extension must start with '.'", nameof(extension));
            }

            Dictionary<DrawingKind, string> folders = KindFolders(options.KindFolders);
            var plan = new OutputPlan { OutputDir = outputDir };
            var byPath = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

            foreach (DrawingRecord d in drawings)
            {
                string fileName = OutputNaming.Render(options.NameTemplate, d) + extension;
                string relative = options.GroupByKind ? Path.Combine(folders[d.Kind], fileName) : fileName;
                string full = Path.GetFullPath(Path.Combine(outputDir, relative));
                if (!OutputDirectoryPolicy.IsWithin(outputDir, full))
                {
                    throw new BridgeException(ErrorCodes.InvalidArgument, "Planned file escapes output_dir: " + full);
                }

                // Staging names are longer than final names; keep a margin below the classic 260-char Windows limit.
                if (full.Length > MaxPathLength)
                {
                    throw new BridgeException(ErrorCodes.InvalidArgument,
                        "Target path is too long for Windows (" + full.Length + " > " + MaxPathLength + " chars): " + full +
                        ". Use a shorter output_dir or name_template.");
                }

                if (!byPath.TryGetValue(full, out var ids))
                {
                    ids = new List<string>();
                    byPath[full] = ids;
                }

                ids.Add(Wildcard.StripBrackets(d.Mark) + " (" + d.Id + ")");
                plan.Files.Add(new PlannedFile(d, relative, full, fileExists(full)));
            }

            foreach (var kv in byPath.Where(kv => kv.Value.Count > 1))
            {
                plan.Duplicates[kv.Key] = kv.Value;
            }

            return plan;
        }

        /// <summary>
        /// Throws OUTPUT_CONFLICT for duplicate targets, or for existing files when neither overwrite nor skip_existing is
        /// set. Returns the files to produce; with skip_existing the existing ones are left out (see <paramref name="skipped"/>).
        /// </summary>
        public static List<PlannedFile> EnsureWritable(OutputPlan plan, IEnumerable<PlannedFile> batch, bool overwrite, bool skipExisting,
            out List<PlannedFile> skipped)
        {
            if (overwrite && skipExisting)
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "overwrite and skip_existing cannot both be true.");
            }

            var files = batch.ToList();
            skipped = skipExisting ? files.Where(f => f.Exists).ToList() : new List<PlannedFile>();
            EnsureWritable(plan, files, overwrite || skipExisting);
            return files.Where(f => !(skipExisting && f.Exists)).ToList();
        }

        /// <summary>Throws OUTPUT_CONFLICT for duplicate targets, or for existing files when overwrite is false.</summary>
        public static void EnsureWritable(OutputPlan plan, IEnumerable<PlannedFile> batch, bool overwrite)
        {
            if (plan.Duplicates.Count > 0)
            {
                throw new BridgeException(ErrorCodes.OutputConflict,
                    plan.Duplicates.Count + " target file name(s) would be produced by more than one drawing in the selection " +
                    "(checked across all batches). Use a name_template that makes names unique, e.g. \"{mark}\" or \"{plot_file_name}_{id}\".",
                    new { duplicates = plan.Duplicates.Take(50).ToDictionary(kv => kv.Key, kv => kv.Value) });
            }

            var existing = batch.Where(f => f.Exists).Select(f => f.FullPath).ToList();
            if (existing.Count > 0 && !overwrite)
            {
                throw new BridgeException(ErrorCodes.OutputConflict,
                    existing.Count + " target file(s) already exist; nothing was written. Use skip_existing=true to keep them and " +
                    "continue, overwrite=true to replace them, or another output_dir.",
                    new { existing = existing.Take(50).ToList(), existing_count = existing.Count });
            }
        }

        public static Dictionary<DrawingKind, string> KindFolders(Dictionary<string, string>? overrides)
        {
            var map = new Dictionary<DrawingKind, string>();
            foreach (DrawingKind kind in Enum.GetValues(typeof(DrawingKind)))
            {
                map[kind] = DrawingKinds.DefaultFolder(kind);
            }

            if (overrides == null)
            {
                return map;
            }

            foreach (var kv in overrides)
            {
                DrawingKind? kind = Enum.GetValues(typeof(DrawingKind)).Cast<DrawingKind>()
                    .Select(k => (DrawingKind?)k)
                    .FirstOrDefault(k => string.Equals(DrawingKinds.Key(k!.Value), (kv.Key ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
                if (kind == null)
                {
                    throw new BridgeException(ErrorCodes.InvalidArgument,
                        "Unknown kind '" + kv.Key + "' in kind_folders. Use ga, assembly, single, cast_unit, multi.");
                }

                string folder = FileNameSanitizer.Sanitize(kv.Value);
                if (folder == "_")
                {
                    throw new BridgeException(ErrorCodes.InvalidArgument, "kind_folders['" + kv.Key + "'] must be a folder name.");
                }

                map[kind.Value] = folder;
            }

            return map;
        }
    }

    /// <summary>Offset/limit windows with a next_offset for continuation.</summary>
    public static class Paging
    {
        public static List<T> Window<T>(IReadOnlyList<T> items, int offset, int limit, int maxLimit, out int? nextOffset)
        {
            if (offset < 0)
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "offset must be >= 0.");
            }

            if (limit < 1 || limit > maxLimit)
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "limit must be between 1 and " + maxLimit + ".");
            }

            var slice = items.Skip(offset).Take(limit).ToList();
            int end = offset + slice.Count;
            nextOffset = end < items.Count ? end : (int?)null;
            return slice;
        }
    }
}
