using TeklaMcp.Core.Contracts;
using TeklaMcp.Server.Tekla;
using TeklaMcp.Server.Tools;

namespace TeklaMcp.Tests.Server;

public class ToolArgsTests
{
    [Fact]
    public void ParseKinds_accepts_aliases_and_rejects_unknown()
    {
        Assert.Equal([DrawingKind.Ga, DrawingKind.Single], ToolArgs.ParseKinds(["GA", "single_part", "single"]));
        Assert.Null(ToolArgs.ParseKinds(null));
        Assert.Null(ToolArgs.ParseKinds([]));
        Assert.Throws<ToolArgumentException>(() => ToolArgs.ParseKinds(["beam"]));
    }

    [Fact]
    public void ParseDate_reads_iso_dates()
    {
        Assert.Equal(new DateTime(2026, 11, 19), ToolArgs.ParseDate("2026-11-19", "x"));
        Assert.Null(ToolArgs.ParseDate(" ", "x"));
        Assert.Throws<ToolArgumentException>(() => ToolArgs.ParseDate("yesterday", "x"));
    }

    [Fact]
    public void Filter_is_null_when_nothing_is_set()
    {
        Assert.Null(ToolArgs.Filter(null, " ", null, "", null));
        Assert.NotNull(ToolArgs.Filter(null, null, null, null, upToDate: false));
    }

    [Fact]
    public void Selection_requires_exactly_one_way()
    {
        Assert.Throws<ToolArgumentException>(() => ToolArgs.Selection(null, false, false, null));
        Assert.Throws<ToolArgumentException>(() => ToolArgs.Selection(["a"], true, false, null));
        Assert.Throws<ToolArgumentException>(() => ToolArgs.Selection(null, true, true, null));
        Assert.Throws<ToolArgumentException>(() => ToolArgs.Selection(null, false, true, new DrawingFilter()));

        DrawingSelection all = ToolArgs.Selection(null, false, true, null);
        Assert.NotNull(all.Filter);
        DrawingSelection ids = ToolArgs.Selection([" a ", ""], false, false, null);
        Assert.Equal(["a"], ids.Ids);
        Assert.Null(ids.Filter);
        Assert.True(ToolArgs.Selection(null, true, false, null).UseTeklaSelection);
    }

    [Fact]
    public void Range_checks_bounds()
    {
        Assert.Equal(5, ToolArgs.Range(5, 1, 10, "n"));
        Assert.Throws<ToolArgumentException>(() => ToolArgs.Range(0, 1, 10, "n"));
    }

    [Fact]
    public void Model_path_is_read_from_the_window_title()
    {
        Assert.Equal(@"C:\M\Model 1", new TeklaProcess(1, "Tekla Structures - C:\\M\\Model 1 ", true, null, null, null).ModelFromTitle);
        Assert.Null(new TeklaProcess(1, "Tekla Structures", true, null, null, null).ModelFromTitle);
    }

    [Fact]
    public void CheckSingleTekla_requires_one_process()
    {
        Assert.NotNull(TeklaGate.CheckSingleTekla([]));
        Assert.Null(TeklaGate.CheckSingleTekla([FakeProbe.One()]));
        Assert.NotNull(TeklaGate.CheckSingleTekla([FakeProbe.One(1), FakeProbe.One(2)]));
    }
}
