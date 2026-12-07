using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32;
using Tekla.Structures.DrawingPresentationModelInterface;
using TeklaMcp.Core.Engine;

namespace TeklaMcp.Bridge.Services
{
    /// <summary>
    /// Tekla's DWG engine and its PDF printer (DPMPrinterCommand) get the drawing lines from Tekla's own gRPC "drawing presentation" server. The client finds that
    /// server through a per-user registry value:
    ///   HKCU\Software\Trimble\Tekla Structures\&lt;version&gt;\Drawings\PresentationPlugin\&lt;SESSIONNAME|Default&gt;\GrpcServerPort
    /// Tekla writes it under its own SESSIONNAME (e.g. "Console" when started from the desktop); this bridge often runs without
    /// SESSIONNAME and so reads "Default", where nothing is written. Steps, cheapest and least invasive first:
    ///   1. the value as the engine reads it now;
    ///   2. a value Tekla published under another session name - used by switching this process's SESSIONNAME (no write);
    ///   3. last resort (approved by the user): find the port among the ports Tekla listens on and write it under the reader's
    ///      key for the duration of the job; a journal file lets the next bridge undo it if this one is killed.
    /// </summary>
    internal static class PresentationPort
    {
        private const string ValueName = "GrpcServerPort";
        private const string Pong = "Pong";
        private const string SessionVariable = "SESSIONNAME";
        private const string TeklaRegistryRoot = @"Software\Trimble\Tekla Structures";
        private const string PluginKey = @"Drawings\PresentationPlugin";

        private static readonly TimeSpan PingTimeout = TimeSpan.FromSeconds(10);
        private static readonly string JournalPath = EngineState.DefaultPath(EngineState.PortJournalFile);

        /// <summary>What an unreachable server means for a DWG job (the engine writes empty drawings).</summary>
        public const string DwgEffect = "DWG files will be empty and are refused by the content check";

        /// <summary>What it means for a PDF job (Tekla's DPMPrinterCommand silently writes no file).</summary>
        public const string PdfEffect = "Tekla's PDF printer will write no file";

        /// <summary>
        /// <see cref="Ensure"/> for one output job: adds its warnings, never throws. Child processes such as Tekla's
        /// DPMPrinterCommand inherit the process SESSIONNAME switched here, so they find the server too.
        /// </summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static void EnsureForJob(List<string> warnings, string failureEffect, out Action? undo)
        {
            undo = null;
            int? pid = TeklaProcessId();
            if (pid == null)
            {
                return; // the server side already refuses to run with zero or several Tekla processes
            }

            try
            {
                warnings.AddRange(Ensure(pid.Value, failureEffect, out undo));
            }
            catch (Exception ex)
            {
                Log.Info("Presentation server check failed: " + ex.GetType().Name + ": " + (ex.Message ?? "").Replace('\r', ' ').Replace('\n', ' '));
                warnings.Add("Could not check Tekla's drawing presentation server (" + ex.GetType().Name + "); if the output comes out " +
                             "empty or missing, restart Tekla.");
            }
        }

        /// <summary>
        /// Makes the presentation server reachable for the job. Returns warnings for the tool result and an undo action that
        /// restores what was changed (process SESSIONNAME or the registry value) when the job ends; null when nothing changed.
        /// </summary>
        public static List<string> Ensure(int teklaProcessId, string failureEffect, out Action? undo)
        {
            undo = null;
            var warnings = new List<string>();
            string? leftover = RestorePendingJournal();
            if (leftover != null)
            {
                warnings.Add(leftover);
            }

            if (Pings())
            {
                return warnings;
            }

            List<int> listening = ListeningPorts(teklaProcessId);
            string? originalSession = Environment.GetEnvironmentVariable(SessionVariable);
            string reader = PresentationPortPlan.ReaderSession(originalSession);
            try
            {
                foreach (PublishedPort candidate in PresentationPortPlan.Candidates(PublishedPorts(), listening, reader))
                {
                    SetSession(candidate.Session);
                    if (Pings())
                    {
                        Log.Info("Presentation server found via the port Tekla published under session '" + candidate.Session + "' (" +
                                 candidate.Port + "); using that session name for this export, no registry change.");
                        undo = () => SetSessionValue(originalSession);
                        return warnings;
                    }
                }
            }
            finally
            {
                if (undo == null)
                {
                    SetSessionValue(originalSession); // also after an exception: never leave the bridge on a foreign session name
                }
            }
            string? written = WriteFoundPort(teklaProcessId, listening, out undo);
            warnings.Add(written ??
                "Tekla's drawing presentation server could not be reached and no port of the running Tekla answered; " +
                failureEffect + ". Restarting Tekla usually helps.");
            return warnings;
        }

        /// <summary>Step 3: scan Tekla's ports, write the one that answers, journal it so it is undone even after a crash.</summary>
        private static string? WriteFoundPort(int teklaProcessId, List<int> listening, out Action? undo)
        {
            undo = null;
            string session = PresentationPortPlan.ReaderSession(Environment.GetEnvironmentVariable(SessionVariable));
            object settings = Settings(session);
            int previous = GetPort(settings);
            foreach (int port in listening.Where(p => p != previous))
            {
                EngineState.Write(JournalPath, new PortJournalEntry
                {
                    Session = session,
                    Written = port,
                    Previous = previous,
                    BridgeProcessId = Process.GetCurrentProcess().Id,
                    WrittenUtc = DateTime.UtcNow,
                });
                SetPort(settings, port);
                if (Pings())
                {
                    Log.Info("Presentation server found on port " + port + " (Tekla pid " + teklaProcessId + "); " + ValueName +
                             " written under '" + session + "' for this export.");
                    undo = () => RestoreIfStill(settings, port, previous);
                    return "Tekla had not published its drawing presentation server port where this bridge reads it (" + ValueName +
                           " under '" + session + "' " + (previous < 0 ? "missing" : "was " + previous) + "); the tool found it on port " +
                           port + " of the running Tekla and set it for this export (put back afterwards).";
                }
            }

            SetPort(settings, previous);
            EngineState.Clear(JournalPath);
            return null;
        }

        /// <summary>Undoes a registry write a killed bridge could not undo. Returns a warning when something was restored.</summary>
        private static string? RestorePendingJournal()
        {
            PortJournalEntry? entry = EngineState.TryRead<PortJournalEntry>(JournalPath);
            if (entry == null)
            {
                return null;
            }

            if (entry.BridgeProcessId != Process.GetCurrentProcess().Id && IsAlive(entry.BridgeProcessId))
            {
                return null; // another bridge's job is still running; its own undo will run
            }

            try
            {
                bool restored = RestoreIfStill(Settings(entry.Session), entry.Written, entry.Previous);
                return restored
                    ? "Restored " + ValueName + " under '" + entry.Session + "' to " + entry.Previous + ": an earlier export was interrupted " +
                      "before it could put the value back."
                    : null;
            }
            catch (Exception ex)
            {
                Log.Info("Could not undo the journalled " + ValueName + ": " + ex.GetType().Name + ": " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// Puts the previous value back unless someone (Tekla) changed it meanwhile. The journal is cleared only when that is
        /// settled (restored, or no longer ours), so a failed restore is retried by the next bridge.
        /// A missing value is restored as -1, which Tekla's client reads the same way as "not set".
        /// </summary>
        private static bool RestoreIfStill(object settings, int written, int previous)
        {
            try
            {
                if (GetPort(settings) != written)
                {
                    EngineState.Clear(JournalPath);
                    return false;
                }

                SetPort(settings, previous);
                EngineState.Clear(JournalPath);
                Log.Info(ValueName + " put back to " + previous + ".");
                return true;
            }
            catch (Exception ex)
            {
                Log.Info("Could not put " + ValueName + " back (kept in the journal for the next bridge): " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }
        }

        private static bool IsAlive(int processId)
        {
            try
            {
                using (Process p = Process.GetProcessById(processId))
                {
                    return !p.HasExited;
                }
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        /// <summary>Connects the way Tekla's engine does and pings; bounded, since a wrong port may never answer.</summary>
        private static bool Pings()
        {
            Task<bool> ping = Task.Run(() =>
            {
                try
                {
                    using (var connection = new Connection())
                    {
                        return connection.Service != null && string.Equals(connection.Service.Ping(), Pong, StringComparison.Ordinal);
                    }
                }
                catch (Exception ex)
                {
                    Log.Info("Presentation server ping failed: " + ex.GetType().Name + ": " + ex.Message.Split('\n')[0]);
                    return false;
                }
            });
            if (ping.Wait(PingTimeout))
            {
                return ping.Result;
            }

            Log.Info("Presentation server ping did not answer within " + PingTimeout.TotalSeconds + " s.");
            return false;
        }

        // ---------------------------------------------------------------- session name of this process (no registry change)

        private static void SetSession(string session) =>
            SetSessionValue(string.Equals(session, PresentationPortPlan.DefaultSession, StringComparison.OrdinalIgnoreCase) ? null : session);

        private static void SetSessionValue(string? value) => Environment.SetEnvironmentVariable(SessionVariable, value);

        // ---------------------------------------------------------------- registry, the way Tekla's client reads it

        /// <summary>Every GrpcServerPort under ...\Tekla Structures\*\Drawings\PresentationPlugin\* (read only).</summary>
        private static List<PublishedPort> PublishedPorts()
        {
            var found = new List<PublishedPort>();
            try
            {
                using (RegistryKey? root = Registry.CurrentUser.OpenSubKey(TeklaRegistryRoot))
                {
                    if (root == null)
                    {
                        return found;
                    }

                    foreach (string version in root.GetSubKeyNames())
                    {
                        using (RegistryKey? plugin = root.OpenSubKey(version + @"\" + PluginKey))
                        {
                            if (plugin == null)
                            {
                                continue;
                            }

                            foreach (string session in plugin.GetSubKeyNames())
                            {
                                using (RegistryKey? key = plugin.OpenSubKey(session))
                                {
                                    if (key?.GetValue(ValueName) is int port)
                                    {
                                        found.Add(new PublishedPort(session, port));
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException || ex is System.IO.IOException)
            {
                Log.Info("Could not read published presentation ports: " + ex.Message);
            }

            return found;
        }

        /// <summary>DotNetKit.AppUserSettingsHelper.CreateTeklaVersionSpecific("Drawings\PresentationPlugin\" + session), by reflection.</summary>
        private static object Settings(string session)
        {
            Type helper = typeof(Connection).Assembly.GetReferencedAssemblies()
                .Where(a => a.Name == "DotNetKit").Select(a => Assembly.Load(a)).First()
                .GetType("DotNetKit.AppUserSettingsHelper", throwOnError: true)!;
            return helper.GetMethod("CreateTeklaVersionSpecific", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null)!
                .Invoke(null, new object[] { PluginKey + @"\" + session })!;
        }

        private static int GetPort(object settings) =>
            (int)Generic(settings, "GetValue").Invoke(settings, new object[] { ValueName, -1 })!;

        private static void SetPort(object settings, int port) =>
            Generic(settings, "SetValue").Invoke(settings, new object[] { ValueName, port });

        private static MethodInfo Generic(object settings, string name)
        {
            Type iface = settings.GetType().GetInterfaces().First(i => i.Name == "IAppSettingsHelper");
            return iface.GetMethods().First(m => m.Name == name && m.IsGenericMethodDefinition).MakeGenericMethod(typeof(int));
        }

        // ---------------------------------------------------------------- TCP ports the Tekla process listens on

        private const int AfInet = 2;
        private const int AfInet6 = 23;
        private const int TcpTableOwnerPidListener = 3;

        internal static List<int> ListeningPorts(int processId)
        {
            var ports = new SortedSet<int>();
            ports.UnionWith(TcpTable.ListeningPorts(ReadTable(AfInet), TcpTable.Ipv4RowSize, TcpTable.Ipv4PortOffset, TcpTable.Ipv4PidOffset, processId));
            ports.UnionWith(TcpTable.ListeningPorts(ReadTable(AfInet6), TcpTable.Ipv6RowSize, TcpTable.Ipv6PortOffset, TcpTable.Ipv6PidOffset, processId));
            return ports.ToList();
        }

        private static byte[] ReadTable(int family)
        {
            int size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, TcpTableOwnerPidListener, 0);
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(buffer, ref size, false, family, TcpTableOwnerPidListener, 0) != 0)
                {
                    return Array.Empty<byte>();
                }

                var bytes = new byte[size];
                Marshal.Copy(buffer, bytes, 0, size);
                return bytes;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);

        /// <summary>The single running TeklaStructures process (the tools refuse to work with more than one).</summary>
        public static int? TeklaProcessId()
        {
            Process[] all = Process.GetProcessesByName("TeklaStructures");
            try
            {
                return all.Length == 1 ? all[0].Id : (int?)null;
            }
            finally
            {
                foreach (Process p in all)
                {
                    p.Dispose();
                }
            }
        }
    }
}
