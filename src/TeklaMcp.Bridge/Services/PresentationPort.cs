using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Tekla.Structures.DrawingPresentationModelInterface;

namespace TeklaMcp.Bridge.Services
{
    /// <summary>
    /// Tekla's DWG engine gets the drawing lines from Tekla's own gRPC "drawing presentation" server. The client finds that
    /// server only through a per-user registry value written by Tekla:
    ///   HKCU\Software\Trimble\Tekla Structures\&lt;version&gt;\Drawings\PresentationPlugin\&lt;SESSIONNAME|Default&gt;\GrpcServerPort
    /// Tekla does not always write it (seen 2026-12-03: server running on a port, value missing). Without it every DWG is
    /// empty. This class checks the connection and, only if it fails, finds the port among the ports the Tekla process
    /// listens on (the one answering the presentation service's Ping with "Pong") and writes that value - the user approved
    /// this registry write. Nothing else is changed.
    /// </summary>
    internal static class PresentationPort
    {
        private const string ValueName = "GrpcServerPort";
        private const string Pong = "Pong";

        /// <summary>
        /// Makes the presentation server reachable for the export. Returns a warning for the tool result (null when all was
        /// fine) and an undo action that puts the previous registry value back after the export (null when nothing was written),
        /// so the repair does not outlive the job.
        /// </summary>
        public static string? Ensure(int teklaProcessId, out Action? undo)
        {
            undo = null;
            if (Pings())
            {
                return null;
            }

            object settings = Settings(out string keyDescription);
            int previous = GetPort(settings);
            foreach (int port in ListeningPorts(teklaProcessId).Where(p => p != previous))
            {
                SetPort(settings, port);
                if (Pings())
                {
                    Log.Info("Presentation server found on port " + port + " (Tekla pid " + teklaProcessId + "); " + ValueName +
                             " written for this export (" + keyDescription + ").");
                    undo = () => RestoreIfStill(settings, port, previous);
                    return "Tekla had not published its drawing presentation server port (" + ValueName + " " +
                           (previous < 0 ? "missing" : "was " + previous) + "); the tool found it on port " + port +
                           " of the running Tekla and set it in " + keyDescription + " for this export (put back afterwards).";
                }
            }

            // Not found: put back what was there so this check never leaves a wrong value behind.
            SetPort(settings, previous);
            return "Tekla's drawing presentation server could not be reached and no port of the running Tekla answered; " +
                   "DWG files will be empty and are refused by the content check. Restarting Tekla usually helps.";
        }

        /// <summary>Puts the previous value back unless someone (Tekla) changed the value in the meantime.</summary>
        private static void RestoreIfStill(object settings, int written, int previous)
        {
            try
            {
                if (GetPort(settings) == written)
                {
                    SetPort(settings, previous);
                    Log.Info(ValueName + " put back to " + previous + ".");
                }
            }
            catch (Exception ex)
            {
                Log.Info("Could not put " + ValueName + " back: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static readonly TimeSpan PingTimeout = TimeSpan.FromSeconds(10);

        /// <summary>Connects the way Tekla's engine does (registry port) and pings; bounded, since a wrong port may never answer.</summary>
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

        // ---------------------------------------------------------------- registry, the same way Tekla's client reads it

        /// <summary>DotNetKit.AppUserSettingsHelper.CreateTeklaVersionSpecific("Drawings\PresentationPlugin\" + session), by reflection.</summary>
        private static object Settings(out string keyDescription)
        {
            string session = Environment.GetEnvironmentVariable("SESSIONNAME");
            string relative = @"Drawings\PresentationPlugin\" + (string.IsNullOrEmpty(session) ? "Default" : session);
            Type helper = typeof(Connection).Assembly.GetReferencedAssemblies()
                .Where(a => a.Name == "DotNetKit").Select(a => Assembly.Load(a)).First()
                .GetType("DotNetKit.AppUserSettingsHelper", throwOnError: true)!;
            object settings = helper.GetMethod("CreateTeklaVersionSpecific", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null)!
                .Invoke(null, new object[] { relative })!;
            keyDescription = @"HKCU\...\" + relative + @"\" + ValueName;
            return settings;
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
            Collect(AfInet, rowSize: 24, portOffset: 8, pidOffset: 20, processId, ports);
            Collect(AfInet6, rowSize: 56, portOffset: 20, pidOffset: 52, processId, ports);
            return ports.ToList();
        }

        private static void Collect(int family, int rowSize, int portOffset, int pidOffset, int processId, SortedSet<int> ports)
        {
            int size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, TcpTableOwnerPidListener, 0);
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(buffer, ref size, false, family, TcpTableOwnerPidListener, 0) != 0)
                {
                    return;
                }

                int rows = Marshal.ReadInt32(buffer);
                for (int i = 0; i < rows; i++)
                {
                    IntPtr row = buffer + 4 + i * rowSize;
                    if (Marshal.ReadInt32(row + pidOffset) != processId)
                    {
                        continue;
                    }

                    // dwLocalPort: port in network byte order in the low 16 bits.
                    int raw = Marshal.ReadInt32(row + portOffset);
                    ports.Add(((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF));
                }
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
