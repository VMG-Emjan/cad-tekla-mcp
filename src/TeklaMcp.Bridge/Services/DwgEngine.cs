using System;
using System.IO;
using System.Threading;
using DrawingExport.Common.ObjectMapping;
using DrawingExport.Common.Update.Core;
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

        public DwgEngine(DwgExportSettings settings, string versionKey, string? templatePath, CancellationToken cancellation,
            Action<double>? onProgress = null)
        {
            _cancellation = cancellation;
            _onProgress = onProgress;
            _settings = settings;
            _rules = string.IsNullOrWhiteSpace(settings.LayerRulesXml)
                ? new ObjectMappingRules()
                : ObjectMappingRules.Deserialize(settings.LayerRulesXml) ?? new ObjectMappingRules();
            _version = (Teigha.Core.DwgVersion)Enum.Parse(typeof(Teigha.Core.DwgVersion), versionKey);
            _template = templatePath == null ? null : new FileInfo(templatePath);
            _scale = DwgVersions.NormalizeScale(settings.SnapshotScale);
        }

        public static string? LayerTemplateOf(DwgExportSettings settings)
        {
            if (string.IsNullOrWhiteSpace(settings.LayerRulesXml))
            {
                return null;
            }

            return ObjectMappingRules.Deserialize(settings.LayerRulesXml)?.LayerTemplate;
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
