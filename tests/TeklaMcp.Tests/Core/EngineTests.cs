using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using TeklaMcp.Core.Engine;
using TeklaMcp.Core.Output;

namespace TeklaMcp.Tests.Core;

public class PresentationPortPlanTests
{
    [Theory]
    [InlineData(null, "Default")]
    [InlineData("", "Default")]
    [InlineData("Console", "Console")]
    [InlineData("RDP-Tcp#3", "RDP-Tcp#3")]
    public void Reader_session_follows_tekla_client(string? sessionName, string expected) =>
        Assert.Equal(expected, PresentationPortPlan.ReaderSession(sessionName));

    [Fact]
    public void Candidates_are_published_ports_tekla_listens_on_console_first()
    {
        var published = new[]
        {
            new PublishedPort("RDP-Tcp#3", 50001),
            new PublishedPort("Console", 61160),
            new PublishedPort("Default", 61160),
            new PublishedPort("Old", 40000),
        };
        IReadOnlyList<PublishedPort> c = PresentationPortPlan.Candidates(published, new HashSet<int> { 61160, 50001 }, "Default");
        Assert.Equal(new[] { "Console", "RDP-Tcp#3" }, c.Select(p => p.Session));
    }

    [Fact]
    public void Candidates_skip_the_reader_session_and_duplicate_ports()
    {
        var published = new[] { new PublishedPort("Console", 7000), new PublishedPort("Other", 7000), new PublishedPort("Default", 8000) };
        IReadOnlyList<PublishedPort> c = PresentationPortPlan.Candidates(published, new HashSet<int> { 7000, 8000 }, "Default");
        Assert.Single(c);
        Assert.Equal("Console", c[0].Session);
    }

    [Fact]
    public void No_candidates_when_no_published_port_is_live() =>
        Assert.Empty(PresentationPortPlan.Candidates(new[] { new PublishedPort("Console", -1), new PublishedPort("X", 9) }, new HashSet<int> { 10 }, "Default"));
}

public class TcpTableTests
{
    private static byte[] Table(int rowSize, int portOffset, int pidOffset, params (int Port, int Pid)[] rows)
    {
        var buffer = new byte[4 + rows.Length * rowSize];
        BitConverter.GetBytes(rows.Length).CopyTo(buffer, 0);
        for (int i = 0; i < rows.Length; i++)
        {
            int row = 4 + i * rowSize;
            buffer[row + portOffset] = (byte)(rows[i].Port >> 8); // network byte order
            buffer[row + portOffset + 1] = (byte)rows[i].Port;
            BitConverter.GetBytes(rows[i].Pid).CopyTo(buffer, row + pidOffset);
        }

        return buffer;
    }

    [Fact]
    public void Ipv4_rows_of_the_process_only()
    {
        byte[] t = Table(TcpTable.Ipv4RowSize, TcpTable.Ipv4PortOffset, TcpTable.Ipv4PidOffset, (51665, 100), (80, 4), (60850, 100));
        Assert.Equal(new[] { 51665, 60850 }, TcpTable.ListeningPorts(t, TcpTable.Ipv4RowSize, TcpTable.Ipv4PortOffset, TcpTable.Ipv4PidOffset, 100));
    }

    [Fact]
    public void Ipv6_rows_use_their_own_layout()
    {
        byte[] t = Table(TcpTable.Ipv6RowSize, TcpTable.Ipv6PortOffset, TcpTable.Ipv6PidOffset, (65505, 7));
        Assert.Equal(new[] { 65505 }, TcpTable.ListeningPorts(t, TcpTable.Ipv6RowSize, TcpTable.Ipv6PortOffset, TcpTable.Ipv6PidOffset, 7));
    }

    [Fact]
    public void Truncated_or_empty_buffers_are_safe()
    {
        byte[] t = Table(TcpTable.Ipv4RowSize, TcpTable.Ipv4PortOffset, TcpTable.Ipv4PidOffset, (1, 1), (2, 1));
        byte[] truncated = t.Take(t.Length - 5).ToArray();
        Assert.Equal(new[] { 1 }, TcpTable.ListeningPorts(truncated, TcpTable.Ipv4RowSize, TcpTable.Ipv4PortOffset, TcpTable.Ipv4PidOffset, 1));
        Assert.Empty(TcpTable.ListeningPorts(Array.Empty<byte>(), TcpTable.Ipv4RowSize, TcpTable.Ipv4PortOffset, TcpTable.Ipv4PidOffset, 1));
    }
}

public sealed class EngineStateTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tekla-mcp-state-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void Journal_round_trip_and_clear()
    {
        string path = Path.Combine(_dir, EngineState.PortJournalFile);
        Assert.Null(EngineState.TryRead<PortJournalEntry>(path));
        var entry = new PortJournalEntry { Session = "Default", Written = 61160, Previous = -1, BridgeProcessId = 42, WrittenUtc = DateTime.UtcNow };
        EngineState.Write(path, entry);
        EngineState.Write(path, entry); // overwrite path
        PortJournalEntry? read = EngineState.TryRead<PortJournalEntry>(path);
        Assert.NotNull(read);
        Assert.Equal(61160, read!.Written);
        Assert.Equal(-1, read.Previous);
        Assert.Contains("\"written\"", File.ReadAllText(path));
        EngineState.Clear(path);
        Assert.False(File.Exists(path));
        EngineState.Clear(path); // missing file is fine
    }

    [Fact]
    public void Unreadable_state_reads_as_missing()
    {
        Directory.CreateDirectory(_dir);
        string path = Path.Combine(_dir, EngineState.DrawingMarkFile);
        File.WriteAllText(path, "{ not json");
        Assert.Null(EngineState.TryRead<EngineDrawingMark>(path));
    }

    [Fact]
    public void Classify_open_drawing_origin()
    {
        var mark = new EngineDrawingMark { DrawingId = "ABC", Mark = "[B.1]", BridgeProcessId = 5 };
        Assert.Equal(OpenDrawingOrigin.LeftByInterruptedExport, EngineState.Classify(mark, "abc", markOwnerAlive: false));
        Assert.Equal(OpenDrawingOrigin.ExportRunning, EngineState.Classify(mark, "ABC", markOwnerAlive: true));
        Assert.Equal(OpenDrawingOrigin.Unknown, EngineState.Classify(mark, "OTHER", markOwnerAlive: false));
        Assert.Equal(OpenDrawingOrigin.Unknown, EngineState.Classify(null, "ABC", markOwnerAlive: false));
        Assert.Equal(OpenDrawingOrigin.Unknown, EngineState.Classify(mark, null, markOwnerAlive: false));
    }
}

public class EngineDiagnosticsTests
{
    [Fact]
    public void Tally_counts_only_engine_exceptions()
    {
        var t = new EngineErrorTally();
        t.Add("System.NullReferenceException", "DrawingExport.Dwg.Update.Core", "Object reference not set");
        t.Add("System.NullReferenceException", "DrawingExport.Dwg.Update.Core", "Object reference not set");
        t.Add("System.InvalidOperationException", "DrawingExport.Common", "x");
        t.Add("System.NullReferenceException", "System.Windows", "outside the engine");
        t.Add("System.IO.FileNotFoundException", "DrawingExport.Common", "Could not load 'DrawingExport.Common.ObjectMapping.XmlSerializers'");
        t.Add("System.Exception", null, "no source");
        Assert.Equal(3, t.Count);
        Assert.Equal("NullReferenceException ×2, InvalidOperationException ×1", t.Summary());
    }

    [Fact]
    public void Empty_tally_has_no_summary() => Assert.Null(new EngineErrorTally().Summary());

    [Fact]
    public void Trace_collector_keeps_failures_without_ui()
    {
        var log = new List<string>();
        var c = new TraceCollector(log.Add);
        c.Fail("first", "detail");
        c.Fail(new string('x', 2000), null);
        c.WriteLine("engine progress");
        c.Write("  ");
        List<string> failures = c.TakeFailures();
        Assert.Equal("first detail", failures[0]);
        Assert.EndsWith("…", failures[1]);
        Assert.True(failures[1].Length <= TraceCollector.MaxMessageChars + 1);
        Assert.Empty(c.TakeFailures());
        Assert.Contains(log, l => l.StartsWith("Tekla assertion failed", StringComparison.Ordinal));
        Assert.Contains("[tekla] engine progress", log);
        Assert.Equal(3, log.Count);
    }

    [Fact]
    public void Trace_collector_caps_kept_failures()
    {
        var c = new TraceCollector(_ => { });
        for (int i = 0; i < TraceCollector.MaxKeptFailures + 10; i++)
        {
            c.Fail("f" + i);
        }

        Assert.Equal(TraceCollector.MaxKeptFailures, c.TakeFailures().Count);
    }

    [Fact]
    public void Trace_assert_goes_to_the_collector_not_a_dialog()
    {
        // Like the bridge's TeklaTrace.Install: the collector replaces every listener (the test host's own one throws).
        var c = new TraceCollector(_ => { });
        TraceListener[] saved = Trace.Listeners.Cast<TraceListener>().ToArray();
        Trace.Listeners.Clear();
        Trace.Listeners.Add(c);
        try
        {
            Trace.Assert(false, "engine catch block");
        }
        finally
        {
            Trace.Listeners.Clear();
            Trace.Listeners.AddRange(saved);
        }

        Assert.Contains("engine catch block", c.TakeFailures());
    }
}

public class PdfContentTests
{
    private static byte[] Zlib(string content)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            byte[] bytes = Encoding.Latin1.GetBytes(content);
            z.Write(bytes, 0, bytes.Length);
        }

        return output.ToArray();
    }

    private static byte[] Pdf(params (string Dict, byte[] Data)[] streams)
    {
        using var pdf = new MemoryStream();
        void Text(string s) => pdf.Write(Encoding.Latin1.GetBytes(s));
        Text("%PDF-1.4\n");
        int n = 1;
        foreach (var (dict, data) in streams)
        {
            Text(n++ + " 0 obj\n<< " + dict + " /Length " + data.Length + " >>\nstream\r\n");
            pdf.Write(data);
            Text("\r\nendstream\nendobj\n");
        }

        Text("trailer << >>\n%%EOF\n");
        return pdf.ToArray();
    }

    [Fact]
    public void Flate_content_with_paths_and_text_counts_as_drawing()
    {
        byte[] pdf = Pdf(("/Filter /FlateDecode", Zlib("q 1 0 0 1 0 0 cm 0 0 m 100 100 l S BT /F1 12 Tf (B.1) Tj ET Q")));
        PdfContentReport r = PdfContent.Analyze(pdf);
        Assert.True(r.Checked);
        Assert.True(r.HasDrawing);
        Assert.Equal(2, r.DrawingOperators); // S and Tj
    }

    [Fact]
    public void Empty_page_has_no_drawing()
    {
        PdfContentReport r = PdfContent.Analyze(Pdf(("/Filter /FlateDecode", Zlib("q Q"))));
        Assert.True(r.Checked);
        Assert.False(r.HasDrawing);
    }

    [Fact]
    public void Uncompressed_content_is_read_and_strings_are_not_operators()
    {
        PdfContentReport r = PdfContent.Analyze(Pdf(("", Encoding.Latin1.GetBytes("BT (S f B Do) Tj ET"))));
        Assert.Equal(1, r.DrawingOperators);
    }

    [Fact]
    public void Images_and_unknown_filters_are_not_counted_or_checked()
    {
        PdfContentReport r = PdfContent.Analyze(Pdf(
            ("/Subtype /Image /Filter /FlateDecode", Zlib("S S S")),
            ("/Filter /DCTDecode", new byte[] { 0xFF, 0xD8, 0xFF })));
        Assert.Equal(2, r.Streams);
        Assert.False(r.Checked);
        Assert.False(r.HasDrawing);
    }

    [Fact]
    public void Corrupt_flate_stream_is_skipped()
    {
        PdfContentReport r = PdfContent.Analyze(Pdf(("/Filter /FlateDecode", new byte[] { 0x78, 0x9C, 1, 2, 3, 4, 5 })));
        Assert.False(r.Checked);
    }

    [Fact]
    public void An_unreadable_content_stream_makes_the_result_unchecked_not_empty()
    {
        // A readable but empty stream plus a content stream with a predictor (not decoded): must not be judged "empty".
        PdfContentReport r = PdfContent.Analyze(Pdf(
            ("", Encoding.Latin1.GetBytes("q Q")),
            ("/Filter /FlateDecode /DecodeParms << /Predictor 12 >>", Zlib("0 0 m 1 1 l S"))));
        Assert.Equal(1, r.UndecodableStreams);
        Assert.False(r.Checked);
    }

    [Fact]
    public void Escaped_parenthesis_inside_a_string_is_not_the_end_of_the_string() =>
        Assert.Equal(1, PdfContent.CountDrawingOperators(@"BT (a \) S f) Tj ET"));

    [Fact]
    public void Empty_or_garbage_input_is_safe()
    {
        Assert.False(PdfContent.Analyze(Array.Empty<byte>()).Checked);
        Assert.False(PdfContent.Analyze(Encoding.Latin1.GetBytes("stream without end")).Checked);
    }
}
