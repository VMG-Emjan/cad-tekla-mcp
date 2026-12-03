using System.Diagnostics;

namespace TeklaMcp.Server.Tekla;

/// <summary>A running TeklaStructures.exe as seen by Windows (no Open API call needed).</summary>
public sealed record TeklaProcess(int Pid, string WindowTitle, bool Responding, string? ExePath, string? FileVersion, DateTime? StartTime)
{
    /// <summary>Model folder from a window title like "Tekla Structures - C:\...\Model".</summary>
    public string? ModelFromTitle
    {
        get
        {
            const string prefix = "Tekla Structures - ";
            string title = WindowTitle.Trim();
            return title.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? title[prefix.Length..].Trim() : null;
        }
    }
}

public interface ITeklaProcessProbe
{
    IReadOnlyList<TeklaProcess> Find();
}

public sealed class TeklaProcessProbe : ITeklaProcessProbe
{
    public IReadOnlyList<TeklaProcess> Find()
    {
        var result = new List<TeklaProcess>();
        int session = Process.GetCurrentProcess().SessionId;
        foreach (Process p in Process.GetProcessesByName("TeklaStructures"))
        {
            using (p)
            {
                // Only this Windows session: Tekla instances of other logged-on users are not reachable anyway.
                if (SafeSession(p) != session)
                {
                    continue;
                }

                string? path = null;
                string? version = null;
                DateTime? start = null;
                try
                {
                    path = p.MainModule?.FileName;
                    version = path == null ? null : FileVersionInfo.GetVersionInfo(path).ProductVersion;
                    start = p.StartTime;
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    // Access denied or exited; keep what we have.
                }

                bool responding;
                string title;
                try
                {
                    responding = p.Responding;
                    title = p.MainWindowTitle ?? "";
                }
                catch (InvalidOperationException)
                {
                    continue; // exited meanwhile
                }

                result.Add(new TeklaProcess(p.Id, title, responding, path, version, start));
            }
        }

        return result;
    }

    private static int SafeSession(Process p)
    {
        try
        {
            return p.SessionId;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
    }
}
