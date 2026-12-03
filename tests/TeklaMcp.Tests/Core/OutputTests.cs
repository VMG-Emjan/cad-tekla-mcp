using TeklaMcp.Core.Contracts;
using TeklaMcp.Core.Output;
using TeklaMcp.Core.Protocol;
using static TeklaMcp.Tests.Core.DrawingLogicTests;

namespace TeklaMcp.Tests.Core;

public class OutputDirectoryPolicyTests
{
    [Theory]
    [InlineData(@"C:\Out\PDF", @"C:\Out\PDF")]
    [InlineData(@"C:\Out\PDF\", @"C:\Out\PDF")]
    [InlineData(@"C:/Out/PDF", @"C:\Out\PDF")]
    [InlineData(@"C:\Out\..\Out2", @"C:\Out2")]
    [InlineData(@"  C:\Out  ", @"C:\Out")]
    public void Normalize_accepts_absolute_folders(string input, string expected) =>
        Assert.Equal(expected, OutputDirectoryPolicy.Normalize(input));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("Out")]
    [InlineData(@"..\Out")]
    [InlineData("C:Out")]
    [InlineData(@"C:\")]
    [InlineData(@"\\server\share")]
    [InlineData(@"C:\Out\*")]
    [InlineData(@"C:\Out|x")]
    [InlineData(@"\\?\C:\Out")]
    [InlineData(@"C:\TeklaStructures\2026.0\bin\out")]
    [InlineData(@"c:\windows\temp")]
    [InlineData(@"C:\Program Files\x")]
    [InlineData(@"C:\ProgramData\Trimble\Tekla Structures")]
    [InlineData(@"\\server\share\dwg")]
    [InlineData(@"C:\Out\a:b")]
    [InlineData(@"C:\PROGRA~1\x")]
    public void Normalize_rejects_unsafe_folders(string? input)
    {
        var ex = Assert.Throws<BridgeException>(() => OutputDirectoryPolicy.Normalize(input));
        Assert.Equal(ErrorCodes.InvalidArgument, ex.Code);
    }

    [Theory]
    [InlineData(@"C:\Out", @"C:\Out\a.pdf", true)]
    [InlineData(@"C:\Out", @"C:\out", true)]
    [InlineData(@"C:\Out", @"C:\Out2\a.pdf", false)]
    [InlineData(@"C:\Out", @"C:\Out\..\x.pdf", false)]
    public void IsWithin_is_case_insensitive_and_prefix_safe(string root, string candidate, bool expected) =>
        Assert.Equal(expected, OutputDirectoryPolicy.IsWithin(root, candidate));
}

public class FileNameSanitizerTests
{
    [Theory]
    [InlineData("A/B:C", "A_B_C")]
    [InlineData("a<b>c\"d|e?f*g\\h", "a_b_c_d_e_f_g_h")]
    [InlineData("CON", "_CON")]
    [InlineData("con.txt", "_con.txt")]
    [InlineData("LPT1", "_LPT1")]
    [InlineData("  x.  ", "x")]
    [InlineData("a    b", "a b")]
    [InlineData("", "_")]
    [InlineData(null, "_")]
    [InlineData("..", "_")]
    [InlineData("Zespół B1-", "Zespół B1-")]
    [InlineData("ÇİZİM Ğ", "ÇİZİM Ğ")]
    public void Sanitize_produces_safe_names(string? input, string expected) => Assert.Equal(expected, FileNameSanitizer.Sanitize(input));

    [Fact]
    public void Sanitize_truncates_long_names()
    {
        string result = FileNameSanitizer.Sanitize(new string('x', 400));
        Assert.Equal(FileNameSanitizer.DefaultMaxLength, result.Length);
    }

    [Fact]
    public void Sanitize_replaces_control_characters()
    {
        Assert.Equal("a_b", FileNameSanitizer.Sanitize("a\tb".Replace('\t', '\u0001')));
    }
}

public class OutputNamingTests
{
    [Theory]
    [InlineData("{plot_file_name}")]
    [InlineData("{mark}-R0")]
    [InlineData("PRJ-{title1}_{id}")]
    public void Validate_accepts_known_tokens(string template) => OutputNaming.Validate(template);

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("{foo}")]
    [InlineData("{mark")]
    [InlineData("mark}")]
    [InlineData("{Mark}")]
    public void Validate_rejects_bad_templates(string template) =>
        Assert.Equal(ErrorCodes.InvalidArgument, Assert.Throws<BridgeException>(() => OutputNaming.Validate(template)).Code);

    [Fact]
    public void Render_replaces_tokens_and_strips_mark_brackets()
    {
        var d = D("[P.1]", plot: "Poz. P1-.pdf", title1: "A/B");
        Assert.Equal("P.1-R0", OutputNaming.Render("{mark}-R0", d));
        Assert.Equal("Poz. P1-", OutputNaming.Render("{plot_file_name}", d));
        Assert.Equal("A_B", OutputNaming.Render("{title1}", d));
        Assert.Equal("single", OutputNaming.Render("{kind}", d));
    }

    [Fact]
    public void Render_falls_back_to_mark_then_id()
    {
        Assert.Equal("P.1", OutputNaming.Render("{name}", D("[P.1]")));
        Assert.Equal("P.1", OutputNaming.Render("{name}-", D("[P.1]")));
        Assert.Equal("id-1", OutputNaming.Render("{name}", D("", id: "id-1")));
    }
}

public class OutputPlannerTests
{
    private const string Dir = @"C:\Out";

    private static List<DrawingRecord> Drawings() =>
    [
        D("[1]", DrawingKind.Ga, id: "g", plot: "GA 1"),
        D("[A.1]", DrawingKind.Assembly, id: "a", plot: "Asm A1"),
        D("[P.1]", DrawingKind.Single, id: "p", plot: "Part P1"),
    ];

    [Fact]
    public void Plan_groups_by_kind_into_ra_folders()
    {
        var plan = OutputPlanner.Plan(Drawings(), new OutputOptions { GroupByKind = true }, Dir, ".dwg", _ => false);
        Assert.Equal(
            [@"1-General Arrangement Drawings\GA 1.dwg", @"2-Assembly Drawings\Asm A1.dwg", @"3-Single Drawings\Part P1.dwg"],
            plan.Files.Select(f => f.RelativePath));
        Assert.All(plan.Files, f => Assert.StartsWith(Dir + "\\", f.FullPath));
        Assert.Empty(plan.Duplicates);
    }

    [Fact]
    public void Plan_uses_kind_folder_overrides()
    {
        var options = new OutputOptions { GroupByKind = true, KindFolders = new() { ["single"] = "Tek" } };
        var plan = OutputPlanner.Plan(Drawings(), options, Dir, ".pdf", _ => false);
        Assert.Equal(@"Tek\Part P1.pdf", plan.Files[2].RelativePath);
    }

    [Fact]
    public void KindFolders_rejects_unknown_kind_and_empty_names()
    {
        Assert.Throws<BridgeException>(() => OutputPlanner.KindFolders(new() { ["beam"] = "x" }));
        Assert.Throws<BridgeException>(() => OutputPlanner.KindFolders(new() { ["single"] = "" }));
        Assert.Equal("a_b", OutputPlanner.KindFolders(new() { ["single"] = @"a\b" })[DrawingKind.Single]);
    }

    [Fact]
    public void EnsureWritable_rejects_duplicates_even_with_overwrite()
    {
        var drawings = new List<DrawingRecord> { D("[P.1]", plot: "Same"), D("[P.2]", plot: "Same") };
        var plan = OutputPlanner.Plan(drawings, new OutputOptions(), Dir, ".pdf", _ => false);
        Assert.Single(plan.Duplicates);
        var ex = Assert.Throws<BridgeException>(() => OutputPlanner.EnsureWritable(plan, plan.Files, overwrite: true));
        Assert.Equal(ErrorCodes.OutputConflict, ex.Code);
    }

    [Fact]
    public void EnsureWritable_rejects_existing_files_unless_overwrite()
    {
        var plan = OutputPlanner.Plan(Drawings(), new OutputOptions(), Dir, ".pdf", path => path.EndsWith("Part P1.pdf", StringComparison.Ordinal));
        Assert.Single(plan.Existing);
        var ex = Assert.Throws<BridgeException>(() => OutputPlanner.EnsureWritable(plan, plan.Files, overwrite: false));
        Assert.Equal(ErrorCodes.OutputConflict, ex.Code);
        Assert.Contains("existing", ex.DetailsObject!.GetType().GetProperties().Select(p => p.Name));
        OutputPlanner.EnsureWritable(plan, plan.Files, overwrite: true);
    }

    [Fact]
    public void EnsureWritable_only_checks_existing_files_in_the_batch()
    {
        var plan = OutputPlanner.Plan(Drawings(), new OutputOptions(), Dir, ".pdf", path => path.EndsWith("GA 1.pdf", StringComparison.Ordinal));
        OutputPlanner.EnsureWritable(plan, plan.Files.Skip(1), overwrite: false);
    }

    [Fact]
    public void Plan_validates_template_and_extension()
    {
        Assert.Throws<BridgeException>(() => OutputPlanner.Plan(Drawings(), new OutputOptions { NameTemplate = "{nope}" }, Dir, ".pdf", _ => false));
        Assert.Throws<ArgumentException>(() => OutputPlanner.Plan(Drawings(), new OutputOptions(), Dir, "pdf", _ => false));
    }

    [Fact]
    public void Plan_keeps_hostile_names_inside_the_folder()
    {
        var plan = OutputPlanner.Plan([D(@"..\..\evil", plot: @"..\..\Windows\evil")], new OutputOptions(), Dir, ".pdf", _ => false);
        Assert.StartsWith(Dir + "\\", plan.Files[0].FullPath);
        Assert.DoesNotContain(@"\..\", plan.Files[0].FullPath);
    }
}

public class PagingTests
{
    [Fact]
    public void Window_returns_slice_and_next_offset()
    {
        var items = Enumerable.Range(0, 10).ToList();
        Assert.Equal([0, 1, 2], Paging.Window(items, 0, 3, 100, out int? next));
        Assert.Equal(3, next);
        Assert.Equal([9], Paging.Window(items, 9, 3, 100, out next));
        Assert.Null(next);
        Assert.Empty(Paging.Window(items, 20, 3, 100, out next));
        Assert.Null(next);
    }

    [Theory]
    [InlineData(-1, 5)]
    [InlineData(0, 0)]
    [InlineData(0, 101)]
    public void Window_validates_arguments(int offset, int limit) =>
        Assert.Throws<BridgeException>(() => Paging.Window(new List<int> { 1 }, offset, limit, 100, out _));
}
