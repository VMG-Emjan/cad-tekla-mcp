using System.Text.Json;
using TeklaMcp.Core.Contracts;
using TeklaMcp.Core.Protocol;

namespace TeklaMcp.Tests.Core;

public class BridgeHostTests
{
    private sealed class Handler : IBridgeHandler
    {
        public List<string> Calls { get; } = [];

        public object? Handle(string method, JsonElement? parameters, IProgressSink progress, CancellationToken cancellation)
        {
            Calls.Add(method);
            return method switch
            {
                "wait" => new { cancelled = cancellation.WaitHandle.WaitOne(TimeSpan.FromSeconds(10)) },
                "throw_cancel" => throw new OperationCanceledException(),
                "ping" => new { pong = true },
                "progress" => Progress(progress),
                "fail" => throw new BridgeException(ErrorCodes.NotFound, "nothing", new { what = "x" }),
                "boom" => throw new InvalidOperationException("kaput"),
                "echo" => parameters,
                "null" => null,
                _ => throw new BridgeException(ErrorCodes.UnknownMethod, method),
            };
        }

        private static object Progress(IProgressSink p)
        {
            p.Report(0, 2, "a");
            p.Report(1, 2, "b");
            return new { done = 2 };
        }
    }

    private static (List<BridgeMessage> Messages, Handler Handler) Run(params string[] lines)
    {
        var handler = new Handler();
        var output = new StringWriter();
        new BridgeHost(new StringReader(string.Join("\n", lines) + "\n"), output, handler).Run();
        var messages = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => JsonSerializer.Deserialize<BridgeMessage>(l, Json.Options)!).ToList();
        return (messages, handler);
    }

    [Fact]
    public void Answers_each_request_with_its_id()
    {
        var (messages, _) = Run("""{"id":7,"method":"ping"}""", "", """{"id":8,"method":"null"}""");
        Assert.Equal(2, messages.Count);
        Assert.Equal(7, messages[0].Id);
        Assert.True(messages[0].Ok);
        Assert.True(messages[0].Result!.Value.GetProperty("pong").GetBoolean());
        Assert.Equal(JsonValueKind.Object, messages[1].Result!.Value.ValueKind);
    }

    [Fact]
    public void Progress_lines_come_before_the_result()
    {
        var (messages, _) = Run("""{"id":1,"method":"progress"}""");
        Assert.Equal(3, messages.Count);
        Assert.True(messages[0].IsProgress);
        Assert.Equal("b", messages[1].Progress!.Message);
        Assert.True(messages[2].Ok);
    }

    [Fact]
    public void Expected_and_unexpected_errors_become_structured_failures()
    {
        var (messages, _) = Run("""{"id":1,"method":"fail"}""", """{"id":2,"method":"boom"}""", """{"id":3,"method":"ping"}""");
        Assert.False(messages[0].Ok);
        Assert.Equal(ErrorCodes.NotFound, messages[0].Error!.Code);
        Assert.Equal("x", messages[0].Error!.Details!.Value.GetProperty("what").GetString());
        Assert.Equal(ErrorCodes.Internal, messages[1].Error!.Code);
        Assert.Contains("kaput", messages[1].Error!.Message);
        Assert.True(messages[2].Ok);
    }

    [Fact]
    public void Bad_lines_are_answered_and_the_loop_continues()
    {
        var (messages, handler) = Run("{not json", """{"id":4}""", """{"id":5,"method":"ping"}""");
        Assert.Equal(ErrorCodes.ProtocolError, messages[0].Error!.Code);
        Assert.Equal(0, messages[0].Id);
        Assert.Equal(ErrorCodes.ProtocolError, messages[1].Error!.Code);
        Assert.Equal(4, messages[1].Id);
        Assert.True(messages[2].Ok);
        Assert.Equal(["ping"], handler.Calls);
    }

    [Fact]
    public void Shutdown_stops_the_loop()
    {
        var (messages, handler) = Run("""{"id":1,"method":"shutdown"}""", """{"id":2,"method":"ping"}""");
        Assert.Single(messages);
        Assert.Empty(handler.Calls);
    }

    /// <summary>Lines are fed while the host runs (like a pipe), so "cancel" can arrive during a request.</summary>
    private sealed class QueueReader : TextReader
    {
        public System.Collections.Concurrent.BlockingCollection<string?> Lines { get; } = new();

        public override string? ReadLine() => Lines.Take();
    }

    private sealed class LockedWriter : StringWriter
    {
        public List<string> Written { get; } = [];

        public override void WriteLine(string? value)
        {
            lock (Written)
            {
                Written.Add(value ?? "");
            }
        }
    }

    [Fact]
    public async Task Cancel_reaches_the_running_request()
    {
        var reader = new QueueReader();
        var writer = new LockedWriter();
        var host = new BridgeHost(reader, writer, new Handler());
        var run = Task.Run(host.Run);
        reader.Lines.Add("""{"id":1,"method":"wait"}""");
        await Task.Delay(200);
        reader.Lines.Add("""{"id":2,"method":"cancel","params":{"id":1}}""");
        reader.Lines.Add("""{"id":3,"method":"cancel","params":{"id":99}}""");
        reader.Lines.Add(null);
        await run.WaitAsync(TimeSpan.FromSeconds(10));
        var messages = writer.Written.Select(l => JsonSerializer.Deserialize<BridgeMessage>(l, Json.Options)!).ToList();
        Assert.True(messages.Single(m => m.Id == 2).Result!.Value.GetProperty("cancel_requested").GetBoolean());
        Assert.False(messages.Single(m => m.Id == 3).Result!.Value.GetProperty("cancel_requested").GetBoolean());
        Assert.True(messages.Single(m => m.Id == 1).Result!.Value.GetProperty("cancelled").GetBoolean());
    }

    [Fact]
    public async Task Cancel_for_a_queued_request_is_kept_until_it_starts()
    {
        var reader = new QueueReader();
        var writer = new LockedWriter();
        var run = Task.Run(new BridgeHost(reader, writer, new Handler()).Run);
        reader.Lines.Add("""{"id":1,"method":"wait"}""");
        reader.Lines.Add("""{"id":2,"method":"wait"}""");
        await Task.Delay(200);
        reader.Lines.Add("""{"id":3,"method":"cancel","params":{"id":2}}""");
        reader.Lines.Add("""{"id":4,"method":"cancel","params":{"id":1}}""");
        reader.Lines.Add(null);
        await run.WaitAsync(TimeSpan.FromSeconds(10));
        var messages = writer.Written.Select(l => JsonSerializer.Deserialize<BridgeMessage>(l, Json.Options)!).ToList();
        Assert.True(messages.Single(m => m.Id == 1).Result!.Value.GetProperty("cancelled").GetBoolean());
        Assert.True(messages.Single(m => m.Id == 2).Result!.Value.GetProperty("cancelled").GetBoolean());
    }

    [Fact]
    public void Operation_cancelled_becomes_cancelled_error()
    {
        var (messages, _) = Run("""{"id":1,"method":"throw_cancel"}""");
        Assert.Equal(ErrorCodes.Cancelled, messages[0].Error!.Code);
    }

    [Fact]
    public void End_of_input_finishes_queued_requests()
    {
        var (messages, handler) = Run("""{"id":1,"method":"ping"}""", """{"id":2,"method":"ping"}""");
        Assert.Equal(2, messages.Count(m => m.Ok));
        Assert.Equal(2, handler.Calls.Count);
    }

    [Fact]
    public void Parameters_round_trip()
    {
        var (messages, _) = Run("""{"id":1,"method":"echo","params":{"a":"Çİ"}}""");
        Assert.Equal("Çİ", messages[0].Result!.Value.GetProperty("a").GetString());
    }
}

public class JsonTests
{
    [Fact]
    public void Uses_snake_case_and_string_enums()
    {
        string json = Json.Serialize(new DrawingRecord { Kind = DrawingKind.CastUnit, TypeName = "X", IsUpToDate = true });
        Assert.Contains("\"kind\":\"cast_unit\"", json);
        Assert.Contains("\"type_name\":\"X\"", json);
        Assert.Contains("\"is_up_to_date\":true", json);
        Assert.DoesNotContain("plot_file_name", json);
    }

    [Fact]
    public void Doubles_are_short_and_non_finite_become_null()
    {
        Assert.Equal("-25200.01", Json.Serialize(-25200.01));
        Assert.Equal("null", Json.Serialize(double.NaN));
        Assert.Equal("1E+30", Json.Serialize(1e30));
    }

    [Fact]
    public void Deserialize_reads_snake_case_and_reports_bad_input()
    {
        JsonElement e = JsonSerializer.SerializeToElement(new { limit = 5, filter = new { kinds = new[] { "ga" }, up_to_date = true } });
        ListDrawingsParams p = Json.Deserialize<ListDrawingsParams>(e);
        Assert.Equal(5, p.Limit);
        Assert.Equal([DrawingKind.Ga], p.Filter!.Kinds);
        Assert.True(p.Filter.UpToDate);
        Assert.Equal(500, Json.Deserialize<ListDrawingsParams>(null).Limit);

        JsonElement bad = JsonSerializer.SerializeToElement(new { limit = "many" });
        Assert.Equal(ErrorCodes.InvalidArgument, Assert.Throws<BridgeException>(() => Json.Deserialize<ListDrawingsParams>(bad)).Code);
    }
}
