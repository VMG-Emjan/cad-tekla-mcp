using System;
using System.IO;
using System.Reflection;
using DrawingExport.Common.Update.TeighaHelpers;
using DrawingExport.Dwg.Update.FileIO;
using Teigha.TD;

namespace TeklaMcp.Bridge.Services
{
    /// <summary>
    /// Reads a DWG written by Tekla's engine back with Tekla's own Teigha host and counts what was drawn.
    /// The engine swallows per-object errors, so "the file exists" does not mean "the drawing is in it": v1.0.0 wrote
    /// files with sheets and viewports but no lines at all. Read-only; the file is opened, counted and released.
    /// Call only from the bridge worker thread (the thread that runs the engine and owns the Teigha host).
    /// </summary>
    internal static class DwgContent
    {
        private const string ViewportClass = "AcDbViewport";
        private const string TeighaHandlerType = "DrawingExport.Dwg.Update.TeighaHelpers.TeighaHandler";

        private static OdDbHostAppServices? _host;

        /// <summary>
        /// Non-viewport entities in every block record (layouts, model space and block definitions).
        /// 0 for an empty export; compare with the template's own count when a layer template is used.
        /// </summary>
        /// <exception cref="DwgCheckUnavailableException">Tekla's Teigha host could not be reached (check not possible).</exception>
        public static long CountDrawnEntities(string path)
        {
            OdDbHostAppServices host = Host();
            long count = 0;
            using (var transaction = new OdDatabaseMemTransact(host.readFile(path)))
            {
                var database = (OdDbDatabase)transaction.Database;
                var blockTable = (OdDbBlockTable)database.getBlockTableId().safeOpenObject();
                OdDbSymbolTableIterator blocks = blockTable.newIterator();
                for (blocks.start(); !blocks.done(); blocks.step())
                {
                    var block = (OdDbBlockTableRecord)blocks.getRecordId().safeOpenObject();
                    OdDbObjectIterator entities = block.newIterator();
                    for (entities.start(); !entities.done(); entities.step())
                    {
                        if (entities.objectId().safeOpenObject().isA().name() != ViewportClass)
                        {
                            count++;
                        }
                    }
                }
            }

            // The SWIG wrappers opened above are released by the memory transaction; collect any stragglers so no
            // handle keeps the file open when it is moved into the output folder right after this check.
            if (!CanOpenExclusively(path))
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            return count;
        }

        private static bool CanOpenExclusively(string path)
        {
            try
            {
                using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    return true;
                }
            }
            catch (IOException)
            {
                return false;
            }
        }

        /// <summary>
        /// The Teigha host the engine itself uses (TeighaHandler.Instance.TeighaHost). The class is internal to Tekla's
        /// DrawingExport.Dwg.Update, so it is reached by reflection; if Tekla renames it only this check is lost.
        /// Not cached on failure, so a later call may succeed once the engine has created the host.
        /// </summary>
        private static OdDbHostAppServices Host()
        {
            if (_host != null)
            {
                return _host;
            }

            try
            {
                Type handler = typeof(DwgFileUpdater).Assembly.GetType(TeighaHandlerType, throwOnError: true)!;
                object? instance = handler.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
                _host = instance == null ? null :
                    handler.GetProperty("TeighaHost", BindingFlags.Public | BindingFlags.Instance)?.GetValue(instance) as OdDbHostAppServices;
            }
            catch (Exception ex)
            {
                throw new DwgCheckUnavailableException(TeighaHandlerType + " could not be used: " + ex.GetType().Name + ": " + ex.Message, ex);
            }

            return _host ?? throw new DwgCheckUnavailableException(TeighaHandlerType + ".TeighaHost is not available.", null);
        }
    }

    /// <summary>The content check cannot run at all (Tekla internals changed); not a statement about any file.</summary>
    internal sealed class DwgCheckUnavailableException : Exception
    {
        public DwgCheckUnavailableException(string message, Exception? inner) : base(message, inner)
        {
        }
    }
}
