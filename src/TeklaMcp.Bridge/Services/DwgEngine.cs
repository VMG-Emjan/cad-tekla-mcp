using System;
using System.IO;
using System.Threading;
using DrawingExport.Common.ObjectMapping;
using DrawingExport.Common.Update.Core;
using DrawingExport.Dwg.Update.Core;
using DrawingExport.Dwg.Update.FileIO;
using Tekla.Structures.Drawing;
using TeklaMcp.Core.Output;

namespace TeklaMcp.Bridge.Services
{
    /// <summary>
    /// Thin wrapper over Tekla's own drawing DWG engine. Kept in its own class so the DrawingExport/Teigha
    /// assemblies are only loaded when a DWG export actually runs.
    /// </summary>
    internal sealed class DwgEngine
    {
        private readonly DwgExportSettings _settings;
        private readonly ObjectMappingRules _rules;
        private readonly Teigha.Core.DwgVersion _version;
        private readonly FileInfo? _template;
        private readonly string _scale;

        private readonly CancellationToken _cancellation;
        private readonly Action<double>? _onProgress;

        static DwgEngine()
        {
            // Without this the engine converts every drawing object through WPF Application.Current.Dispatcher, which is
            // null outside Tekla: each object then fails with a NullReferenceException that the engine swallows, and the
            // DWG gets sheets and viewports but no lines (v1.0.0). Public switch Tekla provides for console use; process-wide,
            // never reset, which is right for the bridge (it never hosts Tekla's UI).
            DwgDatabaseUpdater.RunningInConsole = true;
        }

        public DwgEngine(DwgExportSettings settings, string versionKey, string? templatePath, CancellationToken cancellation,
            Action<double>? onProgress = null)
        {
            _cancellation = cancellation;
            _onProgress = onProgress;
            _settings = settings;
            _rules = ResolveRules(settings, out string? rulesWarning);
            RulesWarning = rulesWarning;
            _version = (Teigha.Core.DwgVersion)Enum.Parse(typeof(Teigha.Core.DwgVersion), versionKey);
            _template = templatePath == null ? null : new FileInfo(templatePath);
            _scale = DwgVersions.NormalizeScale(settings.SnapshotScale);
        }

        /// <summary>Set when the layer rules of the settings could not be used and the built-in "export all" rule was taken.</summary>
        public string? RulesWarning { get; }

        /// <summary>
        /// The engine exports only objects matched by a rule with IncludeInExport=true: no rules means an empty DWG.
        /// Unreadable or empty rules fall back to <see cref="DwgExportSettings.ExportAllLayerRulesXml"/> (Tekla's standard rule).
        /// </summary>
        private static ObjectMappingRules ResolveRules(DwgExportSettings settings, out string? warning)
        {
            warning = null;
            ObjectMappingRules? rules = null;
            try
            {
                rules = ObjectMappingRules.Deserialize(settings.LayerRulesXml);
            }
            catch (Exception ex)
            {
                Log.Info("DWG layer rules unreadable: " + ex.GetType().Name + ": " + ex.Message);
            }

            if (rules?.MappingRules != null && rules.MappingRules.Count > 0)
            {
                return rules;
            }

            warning = "The layer rules in " + Path.GetFileName(settings.SourcePath) + " are empty or unreadable; Tekla's standard rule was used " +
                      "(every object on layer 0, colours and line types as in Tekla).";
            return ObjectMappingRules.Deserialize(DwgExportSettings.ExportAllLayerRulesXml)
                   ?? throw new InvalidOperationException("Built-in DWG layer rules could not be read.");
        }

        public static string? LayerTemplateOf(DwgExportSettings settings)
        {
            try
            {
                return ObjectMappingRules.Deserialize(settings.LayerRulesXml)?.LayerTemplate;
            }
            catch (Exception ex)
            {
                Log.Info("DWG layer template unreadable: " + ex.GetType().Name + ": " + ex.Message);
                return null;
            }
        }

        /// <summary>Exports one drawing to <paramref name="outputPath"/> (synchronous).</summary>
        public void Export(Drawing drawing, string outputPath)
        {
            DwgFileUpdater.ExportDwgToFile(
                drawing,
                new EngineProgress(_cancellation, _onProgress),
                _rules,
                string.IsNullOrWhiteSpace(_settings.Coordinates) ? "Local" : _settings.Coordinates,
                _template,
                new FileInfo(outputPath),
                false, // update: do not merge into an existing DWG
                _version,
                Teigha.TD.SaveType.kDwg,
                _settings.SnapshotToModelSpace,
                _scale,
                _settings.EmbedImages,
                _settings.WithoutBlocks,
                _settings.IncludeViewsOutsideSheet,
                null,
                null,
                false,
                null);
        }

        /// <summary>Lets Tekla's engine stop between its own steps, and forwards its progress (keeps the idle timer alive).</summary>
        private sealed class EngineProgress : IProgressWrapper
        {
            private readonly CancellationToken _token;
            private readonly Action<double>? _onProgress;

            public EngineProgress(CancellationToken token, Action<double>? onProgress)
            {
                _token = token;
                _onProgress = onProgress;
            }

            public bool IsCancellationRequested() => _token.IsCancellationRequested;

            public void Report(double value, bool cancellable) => _onProgress?.Invoke(value);
        }
    }
}
