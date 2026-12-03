using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using TeklaMcp.Core.Protocol;

namespace TeklaMcp.Core.Output
{
    /// <summary>
    /// Options read from a Tekla "*.dwgsetting" file (Export drawings dialog settings). Output folder, prefix and
    /// "open folder" from the file are ignored: the tool decides where files go and how they are named.
    /// </summary>
    public sealed class DwgExportSettings
    {
        public const int MaxFileChars = 2_000_000;

        public string SourcePath { get; set; } = "";
        public string FileVersion { get; set; } = "vAC24";
        public bool EmbedImages { get; set; } = true;
        public bool WithoutBlocks { get; set; }
        public bool IncludeViewsOutsideSheet { get; set; }
        public bool SnapshotToModelSpace { get; set; }
        public string SnapshotScale { get; set; } = "1.0";
        public string Coordinates { get; set; } = "Local";

        /// <summary>
        /// The single rule of Tekla's own standard.dwgsetting: every drawing object, layer "0", colours/line types as in Tekla.
        /// Tekla's engine exports only objects matched by a rule with IncludeInExport=true, so empty rules give an empty DWG;
        /// this rule is used whenever a settings file has none.
        /// </summary>
        public const string ExportAllLayerRulesXml =
            "<?xml version=\"1.0\" encoding=\"utf-16\"?>" +
            "<ObjectMappingRules xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
            "<LayerTemplate /><Version>1.0</Version><MappingRules><MappingRule>" +
            "<Setting IncludeInExport=\"true\" Color=\"AsTSObject\" LineStyle=\"AsTSObject\" LineWeight=\"AsTSObject\" PaperSpace=\"false\" LayerName=\"0\" />" +
            "<Filter ObjectType=\"DrawingObject\" FilterName=\"\" GroupingStyle=\"All\" />" +
            "</MappingRule></MappingRules></ObjectMappingRules>";

        /// <summary>Serialized ObjectMappingRules XML (layer rules). Never empty after Parse/Defaults.</summary>
        public string LayerRulesXml { get; set; } = ExportAllLayerRulesXml;

        /// <summary>True when the settings file had no layer rules and <see cref="ExportAllLayerRulesXml"/> is used.</summary>
        public bool UsesBuiltInLayerRules { get; set; } = true;

        /// <summary>Defaults equal to Tekla's "standard" settings (Poland/General/drawing_settings/standard.dwgsetting).</summary>
        public static DwgExportSettings Defaults() => new DwgExportSettings { SourcePath = "(built-in defaults)", SnapshotToModelSpace = true };

        public static DwgExportSettings Parse(string xml, string sourcePath)
        {
            if (xml.Length > MaxFileChars)
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "DWG settings file is unexpectedly large: " + sourcePath);
            }

            XDocument doc;
            try
            {
                var readerSettings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxFileChars };
                using (var reader = XmlReader.Create(new StringReader(xml), readerSettings))
                {
                    doc = XDocument.Load(reader);
                }
            }
            catch (XmlException ex)
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "DWG settings file is not valid XML: " + sourcePath + " (" + ex.Message + ")");
            }

            XElement? root = doc.Root;
            if (root == null || root.Name.LocalName != "DwgExportOptions")
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "Not a Tekla DWG export settings file: " + sourcePath);
            }

            var s = new DwgExportSettings { SourcePath = sourcePath };
            XElement? file = root.Element("FileAttributes");
            XElement? prefs = root.Element("Preferences");
            string? version = (string?)file?.Attribute("FileVersion");
            if (!string.IsNullOrWhiteSpace(version))
            {
                s.FileVersion = DwgVersions.NormalizeTeklaKey(version!);
            }

            s.EmbedImages = Bool(prefs, "EmbedImages", s.EmbedImages);
            s.WithoutBlocks = Bool(prefs, "WithoutBlocks", s.WithoutBlocks);
            s.IncludeViewsOutsideSheet = Bool(prefs, "IncludeViewsOutsideSheet", s.IncludeViewsOutsideSheet);
            s.SnapshotToModelSpace = Bool(prefs, "SnapshotToModelSpace", s.SnapshotToModelSpace);
            s.SnapshotScale = Text(prefs, "SnapshotScale", s.SnapshotScale);
            s.Coordinates = Text(prefs, "CoordinatesToUse", s.Coordinates);
            string rules = (root.Element("LayerRules")?.Value ?? "").Trim();
            if (rules.Length > 0)
            {
                s.LayerRulesXml = rules;
                s.UsesBuiltInLayerRules = false;
            }

            return s;
        }

        private static bool Bool(XElement? e, string attribute, bool fallback)
        {
            string? v = (string?)e?.Attribute(attribute);
            return bool.TryParse(v, out bool b) ? b : fallback;
        }

        private static string Text(XElement? e, string attribute, string fallback)
        {
            string? v = (string?)e?.Attribute(attribute);
            return string.IsNullOrWhiteSpace(v) ? fallback : v!.Trim();
        }
    }

    /// <summary>Maps user-facing AutoCAD years to the Teigha/Tekla version keys used by the export.</summary>
    public static class DwgVersions
    {
        private static readonly Dictionary<string, string> YearToKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["2000"] = "vAC15",
            ["2004"] = "vAC18",
            ["2007"] = "vAC21",
            ["2010"] = "vAC24",
            ["2013"] = "vAC27",
        };

        public static IReadOnlyCollection<string> Years => YearToKey.Keys.ToList();

        /// <summary>"2010" → "vAC24"; also accepts "vAC24" and "Dwg.UI.DwgFileVersion.vAC24".</summary>
        public static string ToKey(string value)
        {
            string v = (value ?? "").Trim();
            if (YearToKey.TryGetValue(v, out string? key))
            {
                return key;
            }

            string normalized = NormalizeTeklaKey(v);
            if (YearToKey.Values.Contains(normalized, StringComparer.OrdinalIgnoreCase))
            {
                return YearToKey.Values.First(k => string.Equals(k, normalized, StringComparison.OrdinalIgnoreCase));
            }

            throw new BridgeException(ErrorCodes.InvalidArgument,
                "dwg_version must be one of " + string.Join(", ", YearToKey.Keys) + " (got '" + value + "').");
        }

        public static string ToYear(string key) =>
            YearToKey.FirstOrDefault(kv => string.Equals(kv.Value, key, StringComparison.OrdinalIgnoreCase)).Key ?? key;

        public static string NormalizeTeklaKey(string value)
        {
            const string prefix = "Dwg.UI.DwgFileVersion.";
            string v = value.Trim();
            return v.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? v.Substring(prefix.Length) : v;
        }

        /// <summary>Tekla wants an invariant-culture decimal for the snapshot scale; invalid values fall back to 1.0.</summary>
        public static string NormalizeScale(string? scale)
        {
            string s = (scale ?? "").Trim().Replace(',', '.');
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d > 0 && !double.IsInfinity(d)
                ? d.ToString("R", CultureInfo.InvariantCulture)
                : "1.0";
        }
    }
}
