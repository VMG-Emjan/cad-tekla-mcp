using TeklaMcp.Core.Contracts;
using TeklaMcp.Core.Drawings;
using TeklaMcp.Core.Protocol;

namespace TeklaMcp.Tests.Core;

public class DrawingLogicTests
{
    internal static DrawingRecord D(string mark, DrawingKind kind = DrawingKind.Single, string id = "", string name = "", string title1 = "",
        bool upToDate = true, string? plot = null, DateTime? modified = null) => new()
    {
        Id = id.Length > 0 ? id : Guid.NewGuid().ToString(),
        Mark = mark,
        Kind = kind,
        Name = name,
        Title1 = title1,
        IsUpToDate = upToDate,
        PlotFileName = plot,
        Modified = modified,
    };

    [Theory]
    [InlineData("GADrawing", DrawingKind.Ga)]
    [InlineData("AssemblyDrawing", DrawingKind.Assembly)]
    [InlineData("SinglePartDrawing", DrawingKind.Single)]
    [InlineData("CastUnitDrawing", DrawingKind.CastUnit)]
    [InlineData("MultiDrawing", DrawingKind.Multi)]
    [InlineData("SomethingElse", DrawingKind.Unknown)]
    [InlineData(null, DrawingKind.Unknown)]
    public void FromTeklaTypeName_maps_classes(string? typeName, DrawingKind expected) =>
        Assert.Equal(expected, DrawingKinds.FromTeklaTypeName(typeName));

    [Fact]
    public void Sort_orders_by_kind_then_natural_mark()
    {
        var sorted = DrawingKinds.Sort([D("[P.10]"), D("[A.2]", DrawingKind.Assembly), D("[P.2]"), D("[1]", DrawingKind.Ga), D("[P.1]")]);
        Assert.Equal(["[1]", "[A.2]", "[P.1]", "[P.2]", "[P.10]"], sorted.Select(d => d.Mark));
    }

    [Theory]
    [InlineData("P.10", "P.1*", true)]
    [InlineData("p.1", "P.1", true)]
    [InlineData("P.1", "P.?", true)]
    [InlineData("P.12", "P.?", false)]
    [InlineData("A+B", "A+B", true)]
    [InlineData("AxB", "A.B", false)]
    [InlineData("anything", null, true)]
    [InlineData("anything", "", true)]
    public void Wildcard_matches_case_insensitively_and_escapes_regex(string value, string? pattern, bool expected) =>
        Assert.Equal(expected, Wildcard.IsMatch(value, pattern));

    [Theory]
    [InlineData("[P.1]", "P.1")]
    [InlineData(" [ A1 ] ", "A1")]
    [InlineData("P.1", "P.1")]
    [InlineData("[", "[")]
    [InlineData(null, "")]
    public void StripBrackets_removes_tekla_mark_brackets(string? mark, string expected) =>
        Assert.Equal(expected, Wildcard.StripBrackets(mark));

    [Fact]
    public void Filter_applies_every_condition()
    {
        var d = D("[P.1]", DrawingKind.Single, name: "Plate", title1: "PARCA DETAYI", upToDate: false, modified: new DateTime(2026, 11, 19));
        Assert.True(DrawingFilterLogic.Matches(null, d));
        Assert.True(DrawingFilterLogic.Matches(new DrawingFilter(), d));
        Assert.True(DrawingFilterLogic.Matches(new DrawingFilter { Kinds = [DrawingKind.Single] }, d));
        Assert.False(DrawingFilterLogic.Matches(new DrawingFilter { Kinds = [DrawingKind.Ga] }, d));
        Assert.True(DrawingFilterLogic.Matches(new DrawingFilter { Mark = "[P.*]" }, d));
        Assert.False(DrawingFilterLogic.Matches(new DrawingFilter { Mark = "A*" }, d));
        Assert.True(DrawingFilterLogic.Matches(new DrawingFilter { Name = "pl*" }, d));
        Assert.True(DrawingFilterLogic.Matches(new DrawingFilter { Title = "*DETAY*" }, d));
        Assert.False(DrawingFilterLogic.Matches(new DrawingFilter { Title = "GENEL*" }, d));
        Assert.True(DrawingFilterLogic.Matches(new DrawingFilter { UpToDate = false }, d));
        Assert.False(DrawingFilterLogic.Matches(new DrawingFilter { UpToDate = true }, d));
        Assert.True(DrawingFilterLogic.Matches(new DrawingFilter { ModifiedAfter = new DateTime(2026, 11, 1) }, d));
        Assert.False(DrawingFilterLogic.Matches(new DrawingFilter { ModifiedAfter = new DateTime(2026, 12, 1) }, d));
        Assert.False(DrawingFilterLogic.Matches(new DrawingFilter { ModifiedBefore = new DateTime(2026, 11, 1) }, d));
        Assert.False(DrawingFilterLogic.Matches(new DrawingFilter { Issued = true }, d));
        Assert.False(DrawingFilterLogic.Matches(new DrawingFilter { Frozen = true }, d));
    }

    [Fact]
    public void Filter_on_dates_excludes_drawings_without_date()
    {
        var d = D("[P.1]");
        Assert.False(DrawingFilterLogic.Matches(new DrawingFilter { ModifiedAfter = new DateTime(2000, 1, 1) }, d));
    }

    [Theory]
    [InlineData(841.0, 594.0, "A1 landscape")]
    [InlineData(594.0, 841.0, "A1 portrait")]
    [InlineData(1189.0, 841.0, "A0 landscape")]
    [InlineData(420.0, 297.0, "A3 landscape")]
    [InlineData(296.0, 210.0, "A4 landscape")]
    [InlineData(23780.0, 841.0, "23780x841")]
    public void SheetSizes_names_iso_sizes(double w, double h, string expected) => Assert.Equal(expected, SheetSizes.Describe(w, h));

    [Fact]
    public void SheetSizes_returns_null_for_missing_values()
    {
        Assert.Null(SheetSizes.Describe(null, 100));
        Assert.Null(SheetSizes.Describe(0, 100));
    }

    [Fact]
    public void Selection_requires_exactly_one_way()
    {
        Assert.Equal(ErrorCodes.InvalidArgument, Assert.Throws<BridgeException>(() => DrawingSelectionLogic.Validate(null)).Code);
        Assert.Throws<BridgeException>(() => DrawingSelectionLogic.Validate(new DrawingSelection()));
        Assert.Throws<BridgeException>(() => DrawingSelectionLogic.Validate(new DrawingSelection { Ids = ["a"], UseTeklaSelection = true }));
        Assert.Throws<BridgeException>(() => DrawingSelectionLogic.Validate(new DrawingSelection { Ids = ["a"], Filter = new DrawingFilter() }));
        DrawingSelectionLogic.Validate(new DrawingSelection { Filter = new DrawingFilter() });
        DrawingSelectionLogic.Validate(new DrawingSelection { Ids = ["a"] });
        DrawingSelectionLogic.Validate(new DrawingSelection { UseTeklaSelection = true });
    }

    [Fact]
    public void Selection_by_ids_reports_unknown_and_ignores_duplicates()
    {
        var all = new List<DrawingRecord> { D("[P.2]", id: "B"), D("[P.1]", id: "A") };
        var picked = DrawingSelectionLogic.Apply(new DrawingSelection { Ids = ["a", "B", "A", "X"] }, all, out var unknown);
        Assert.Equal(["[P.1]", "[P.2]"], picked.Select(d => d.Mark));
        Assert.Equal(["X"], unknown);
    }

    [Fact]
    public void Selection_by_empty_filter_selects_everything_sorted()
    {
        var all = new List<DrawingRecord> { D("[P.2]"), D("[1]", DrawingKind.Ga) };
        var picked = DrawingSelectionLogic.Apply(new DrawingSelection { Filter = new DrawingFilter() }, all, out var unknown);
        Assert.Equal(2, picked.Count);
        Assert.Equal(DrawingKind.Ga, picked[0].Kind);
        Assert.Empty(unknown);
    }

    [Fact]
    public void IsUpToDateStatus_accepts_only_up_to_date_states()
    {
        Assert.True(DrawingKinds.IsUpToDateStatus("DrawingIsUpToDate"));
        Assert.True(DrawingKinds.IsUpToDateStatus("DrawingIsUpToDateButMayNeedChecking"));
        Assert.False(DrawingKinds.IsUpToDateStatus("PartsWereModified"));
    }

    [Fact]
    public void Describe_shortens_long_id_lists()
    {
        string text = DrawingSelectionLogic.Describe(Enumerable.Range(1, 12).Select(i => i.ToString()));
        Assert.StartsWith("1, 2", text);
        Assert.EndsWith("(+2)", text);
    }
}
