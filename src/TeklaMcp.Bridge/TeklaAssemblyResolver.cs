using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace TeklaMcp.Bridge
{
    /// <summary>
    /// Loads Tekla Open API assemblies from the installed Tekla bin folder at runtime (they are referenced with
    /// Private=false, so they are not next to the bridge exe). Must be installed before any Tekla type is touched.
    /// </summary>
    internal static class TeklaAssemblyResolver
    {
        private const string DefaultBin = @"C:\TeklaStructures\2026.0\bin";

        public static string TeklaBin { get; private set; } = DefaultBin;

        public static void Install()
        {
            TeklaBin = FindTeklaBin();
            AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;

            // Tekla's DWG engine (Teigha) loads native DLLs from the Tekla bin and Teigha folders.
            SetDllDirectory(TeklaBin);
            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            Environment.SetEnvironmentVariable("PATH", TeklaBin + ";" + TeighaDir + ";" + path);
            Log.Info("Tekla bin: " + TeklaBin);
        }

        private static string TeighaDir => Path.Combine(TeklaBin, "ExternalDeps", "Teigha");

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDllDirectory(string path);

        /// <summary>TEKLA_BIN env var, else the running TeklaStructures.exe folder, else the 2026.0 default.</summary>
        private static string FindTeklaBin()
        {
            string? fromEnv = Environment.GetEnvironmentVariable("TEKLA_BIN");
            if (!string.IsNullOrWhiteSpace(fromEnv) && Directory.Exists(fromEnv))
            {
                return fromEnv!.TrimEnd('\\');
            }

            try
            {
                Process? p = Process.GetProcessesByName("TeklaStructures").FirstOrDefault();
                string? exe = p?.MainModule?.FileName;
                if (!string.IsNullOrEmpty(exe))
                {
                    return Path.GetDirectoryName(exe)!;
                }
            }
            catch (Exception ex)
            {
                Log.Info("Could not read Tekla process path: " + ex.Message);
            }

            return DefaultBin;
        }

        private static Assembly? OnAssemblyResolve(object? sender, ResolveEventArgs args)
        {
            string name = new AssemblyName(args.Name).Name ?? "";
            if (name.Length == 0 || name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            foreach (string dir in new[] { Path.Combine(TeklaBin, "Net48Runtime"), TeklaBin, TeighaDir })
            {
                string candidate = Path.Combine(dir, name + ".dll");
                if (File.Exists(candidate))
                {
                    return Assembly.LoadFrom(candidate);
                }
            }

            return null;
        }
    }

    /// <summary>Bridge logging goes to stderr; stdout is reserved for the JSON protocol.</summary>
    internal static class Log
    {
        private static readonly object Sync = new object();

        public static TextWriter Writer { get; set; } = Console.Error;

        public static void Info(string message)
        {
            lock (Sync)
            {
                Writer.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff") + " [bridge] " + message);
                Writer.Flush();
            }
        }
    }
}
