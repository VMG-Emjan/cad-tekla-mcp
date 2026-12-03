using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using TeklaMcp.Core.Protocol;

namespace TeklaMcp.Bridge
{
    /// <summary>
    /// Bridge entry point.
    ///   TeklaMcp.Bridge.exe --pipe NAME   (normal: the MCP server created the named pipe NAME)
    ///   TeklaMcp.Bridge.exe --stdio       (manual debugging only)
    /// The protocol is one JSON object per line (UTF-8). It runs over a named pipe because Tekla's native DWG engine
    /// prints progress straight to the process stdout, which would corrupt a stdout-based protocol.
    /// stdout/stderr carry logs only.
    /// </summary>
    internal static class Program
    {
        private static readonly Regex PipeNamePattern = new Regex("^[A-Za-z0-9._-]{8,100}$");

        private static int Main(string[] args)
        {
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            var stderr = new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true };
            Console.SetError(stderr);
            Log.Writer = stderr;
            // Before any Tekla code runs: Tekla's Trace.Assert calls must never open a modal box in this process.
            TeklaTrace.Install();

            string? pipeName = ArgValue(args, "--pipe");
            bool stdio = args.Contains("--stdio");
            if (pipeName == null && !stdio)
            {
                Log.Info("Usage: TeklaMcp.Bridge.exe --pipe NAME | --stdio");
                return 2;
            }

            if (pipeName != null && !PipeNamePattern.IsMatch(pipeName))
            {
                Log.Info("Invalid pipe name.");
                return 2;
            }

            TextReader input;
            TextWriter output;
            if (pipeName != null)
            {
                Console.SetOut(stderr);
                // Asynchronous (overlapped) handle: the request reader and the response writer use the pipe at the same time.
                var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    pipe.Connect(15000);
                }
                catch (Exception ex) when (ex is TimeoutException || ex is IOException || ex is UnauthorizedAccessException)
                {
                    Log.Info("Cannot connect to the server pipe: " + ex.Message);
                    return 3;
                }

                input = new StreamReader(pipe, utf8);
                output = new StreamWriter(pipe, utf8) { AutoFlush = false };
            }
            else
            {
                output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = false };
                input = new StreamReader(Console.OpenStandardInput(), utf8);
                Console.SetOut(stderr);
                Log.Info("stdio mode: for manual tests only (DWG export output can mix into stdout).");
            }

            AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Info("Unhandled: " + e.ExceptionObject);
            TeklaAssemblyResolver.Install();

            int exitCode = 0;
            // Keep every Tekla Open API call on one STA thread.
            var worker = new Thread(() => exitCode = RunLoop(input, output)) { IsBackground = false, Name = "tekla-bridge" };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            worker.Join();
            return exitCode;
        }

        private static string? ArgValue(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int RunLoop(TextReader input, TextWriter output)
        {
            try
            {
                Log.Info("Bridge started (pid " + System.Diagnostics.Process.GetCurrentProcess().Id + ").");
                var host = new BridgeHost(input, output, new TeklaHandler(), Log.Info);
                host.Run();
                Log.Info("Bridge stopping (input closed or shutdown).");
                return 0;
            }
            catch (Exception ex)
            {
                Log.Info("Fatal: " + ex);
                return 1;
            }
        }
    }
}
