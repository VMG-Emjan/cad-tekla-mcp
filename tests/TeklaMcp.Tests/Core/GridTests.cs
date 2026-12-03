using TeklaMcp.Core.Contracts;
using TeklaMcp.Core.Geometry;
using TeklaMcp.Core.Protocol;

namespace TeklaMcp.Tests.Core;

public class GridCoordinatesTests
{
    [Fact]
    public void Parse_relative_accumulates_spacings_and_repeats() =>
        Assert.Equal([0, 6000, 12000, 18000, 24000, 31500], GridCoordinates.Parse("0 4*6000 7500", relative: true));

    [Fact]
    public void Parse_relative_with_offset_start() =>
        Assert.Equal([-500, 5500, 11500], GridCoordinates.Parse("-500.00 2*6000.00", relative: true));

    [Fact]
    public void Parse_absolute_keeps_plain_values() =>
        Assert.Equal([0, 3500, 7000], GridCoordinates.Parse("0.00 3500.00 7000.00", relative: false));

    [Fact]
    public void Parse_absolute_repeat_steps_from_previous() =>
        Assert.Equal([0, 3000, 6000], GridCoordinates.Parse("0 2*3000", relative: false));

    [Fact]
    public void Parse_leading_repeat_starts_at_zero() =>
        Assert.Equal([0, 3000, 6000], GridCoordinates.Parse("2*3000", relative: true));

    [Fact]
    public void Parse_handles_empty_and_comma_decimals()
    {
        Assert.Empty(GridCoordinates.Parse("", relative: true));
        Assert.Empty(GridCoordinates.Parse(null, relative: true));
        Assert.Equal([0.5, 100.5], GridCoordinates.Parse("0,5 100", relative: true));
    }

    [Fact]
    public void Parse_rejects_garbage() =>
        Assert.Throws<BridgeException>(() => GridCoordinates.Parse("0 abc", relative: true));

    [Fact]
    public void Combine_pairs_labels_and_leaves_extra_lines_unlabeled()
    {
        var lines = GridCoordinates.Combine([0, 10, 20], ["A", "B"]);
        Assert.Equal(["A", "B", ""], lines.Select(l => l.Label));
        Assert.Equal(20, lines[2].Coordinate);
    }
}

public class GridSpecResolverTests
{
    // X lines 1..4 at 0/6000/12000/18000, Y lines A/B/C at 0/5000/12000, Z levels.
    private static GridDefinition Grid(int index = 0, CoordinateSystemInfo? frame = null, string labelsY = "A B C") =>
        GridDefinition.FromTeklaStrings(index, "0 3*6000", "1 2 3 4", "0 5000 7000", labelsY, "0 3500 7000", "+0.00 +3.50 +7.00", frame);

    private static GridBox Resolve(string spec, params GridDefinition[] grids) =>
        GridSpecResolver.Resolve(spec, grids, lineDepthMm: 1000, marginMm: 100, zMinMm: null, zMaxMm: null, gridIndex: null);

    [Fact]
    public void Line_and_range_build_the_expected_box()
    {
        GridBox box = Resolve("B/2-4", Grid());
        Assert.Equal(5900, box.GlobalBox.Min.X);
        Assert.Equal(18100, box.GlobalBox.Max.X);
        Assert.Equal(4000, box.GlobalBox.Min.Y);
        Assert.Equal(6000, box.GlobalBox.Max.Y);
        Assert.Equal(-GridSpecResolver.Unbounded, box.GlobalBox.Min.Z);
        Assert.False(box.Rotated);
        Assert.Contains("B (y=5000 +/-1000)", box.Description);
    }

    [Fact]
    public void Reversed_range_and_axis_order_do_not_matter()
    {
        GridBox a = Resolve("B/2-4", Grid());
        GridBox b = Resolve("4-2/B", Grid());
        Assert.Equal(a.GlobalBox.Min.X, b.GlobalBox.Min.X);
        Assert.Equal(a.GlobalBox.Max.Y, b.GlobalBox.Max.Y);
    }

    [Fact]
    public void Plan_rectangle_and_dot_ranges()
    {
        GridBox box = Resolve("2..4/A-C", Grid());
        Assert.Equal(-100, box.GlobalBox.Min.Y);
        Assert.Equal(12100, box.GlobalBox.Max.Y);
    }

    [Fact]
    public void Z_limits_are_applied()
    {
        GridBox box = GridSpecResolver.Resolve("B", [Grid()], 1000, 100, 0, 3500, null);
        Assert.Equal(0, box.GlobalBox.Min.Z);
        Assert.Equal(3500, box.GlobalBox.Max.Z);
        Assert.Equal(-GridSpecResolver.Unbounded, box.GlobalBox.Min.X);
    }

    [Fact]
    public void Labels_containing_dashes_resolve()
    {
        GridDefinition g = Grid(labelsY: "A-1 B-1 C-1");
        Assert.Equal(4000, Resolve("B-1", g).GlobalBox.Min.Y);
        Assert.Equal(-100, Resolve("A-1-C-1", g).GlobalBox.Min.Y);
    }

    [Fact]
    public void Lowercase_labels_match_when_no_exact_match() => Assert.Equal(4000, Resolve("b", Grid()).GlobalBox.Min.Y);

    [Theory]
    [InlineData("X9")]
    [InlineData("2-X9")]
    public void Unknown_labels_are_reported(string spec)
    {
        var ex = Assert.Throws<BridgeException>(() => Resolve(spec, Grid()));
        Assert.Equal(ErrorCodes.NotFound, ex.Code);
    }

    [Theory]
    [InlineData("B/C")]
    [InlineData("B//2")]
    [InlineData("")]
    public void Invalid_specs_are_rejected(string spec) => Assert.Throws<BridgeException>(() => Resolve(spec, Grid()));

    [Fact]
    public void Range_across_axes_is_not_a_range() => Assert.Throws<BridgeException>(() => Resolve("2-B", Grid()));

    [Fact]
    public void No_grids_is_not_found() =>
        Assert.Equal(ErrorCodes.NotFound, Assert.Throws<BridgeException>(() => Resolve("B")).Code);

    [Fact]
    public void Rotated_grid_gives_global_bounding_box()
    {
        var frame = new CoordinateSystemInfo { Origin = new Vec3(1000, 0, 0), AxisX = new Vec3(0, 1, 0), AxisY = new Vec3(-1, 0, 0) };
        GridBox box = Resolve("2-3/A-B", Grid(frame: frame));
        Assert.True(box.Rotated);
        // local x 5900..12100 → global y; local y -100..5100 → global x = 1000 - y
        Assert.Equal(5900, box.GlobalBox.Min.Y, 6);
        Assert.Equal(12100, box.GlobalBox.Max.Y, 6);
        Assert.Equal(-4100, box.GlobalBox.Min.X, 6);
        Assert.Equal(1100, box.GlobalBox.Max.X, 6);
    }

    [Fact]
    public void Same_labels_in_two_grids_need_grid_index_when_positions_differ()
    {
        var moved = Grid(1, new CoordinateSystemInfo { Origin = new Vec3(50000, 0, 0) });
        var ex = Assert.Throws<BridgeException>(() => Resolve("B/2-4", Grid(0), moved));
        Assert.Equal(ErrorCodes.InvalidArgument, ex.Code);
        GridBox picked = GridSpecResolver.Resolve("B/2-4", [Grid(0), moved], 1000, 100, null, null, gridIndex: 1);
        Assert.Equal(55900, picked.GlobalBox.Min.X);
    }

    [Fact]
    public void Identical_grids_are_not_ambiguous() => Assert.Equal(0, Resolve("B", Grid(0), Grid(1)).GridIndex);

    [Fact]
    public void Bad_grid_index_and_negative_sizes_are_rejected()
    {
        Assert.Throws<BridgeException>(() => GridSpecResolver.Resolve("B", [Grid()], 1000, 100, null, null, 5));
        Assert.Throws<BridgeException>(() => GridSpecResolver.Resolve("B", [Grid()], -1, 100, null, null, null));
        Assert.Throws<BridgeException>(() => GridSpecResolver.Resolve("B", [Grid()], 1, 1, 10, 0, null));
    }
}

public class TransformsTests
{
    [Fact]
    public void Normalize_orders_min_and_max()
    {
        Box3 b = Transforms.Normalize(new Box3 { Min = new Vec3(10, 0, 5), Max = new Vec3(0, 10, -5) });
        Assert.Equal((0d, 0d, -5d), (b.Min.X, b.Min.Y, b.Min.Z));
        Assert.Equal((10d, 10d, 5d), (b.Max.X, b.Max.Y, b.Max.Z));
    }

    [Fact]
    public void Normalize_rejects_missing_or_non_finite()
    {
        Assert.Throws<BridgeException>(() => Transforms.Normalize(null));
        Assert.Throws<BridgeException>(() => Transforms.Normalize(new Box3 { Min = new Vec3(double.NaN, 0, 0), Max = new Vec3() }));
    }

    [Fact]
    public void Intersects_detects_overlap()
    {
        var a = new Box3 { Min = new Vec3(0, 0, 0), Max = new Vec3(10, 10, 10) };
        Assert.True(Transforms.Intersects(a, new Box3 { Min = new Vec3(10, 10, 10), Max = new Vec3(20, 20, 20) }));
        Assert.False(Transforms.Intersects(a, new Box3 { Min = new Vec3(11, 0, 0), Max = new Vec3(20, 20, 20) }));
    }

    [Fact]
    public void Identity_frame_is_not_rotated()
    {
        var local = new Box3 { Min = new Vec3(1, 2, 3), Max = new Vec3(4, 5, 6) };
        Box3 g = Transforms.ToGlobalAabb(local, new CoordinateSystemInfo(), out bool rotated);
        Assert.False(rotated);
        Assert.Equal(4, g.Max.X);
    }

    [Fact]
    public void Zero_axis_is_rejected() =>
        Assert.Throws<BridgeException>(() => Transforms.ToGlobalAabb(new Box3(), new CoordinateSystemInfo { AxisX = new Vec3() }, out _));
}
