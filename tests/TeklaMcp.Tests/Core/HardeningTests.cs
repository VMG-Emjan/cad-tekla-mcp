using System.Diagnostics;
using TeklaMcp.Core.Contracts;
using TeklaMcp.Core.Drawings;
using TeklaMcp.Core.Geometry;
using TeklaMcp.Core.Macros;
using TeklaMcp.Core.Output;
using TeklaMcp.Core.Protocol;
using TeklaMcp.Core.Text;
using static TeklaMcp.Tests.Core.DrawingLogicTests;

namespace TeklaMcp.Tests.Core;

/// <summary>Tests for the fixes that came out of the independent reviews.</summary>
[Collection(ProcessEnvironmentCollection.Name)]
public class HardeningTests
{
    [Fact]
    public void Allowed_roots_restrict_output_and_enable_unc()
    {
        var rules = new OutputPathRules();
        rules.AllowedRoots.Add(@"D:\Projects");
        rules.AllowedRoots.Add(@"\\nas\drawings");
        Assert.Equal(@"D:\Projects\A\DWG", OutputDirectoryPolicy.Normalize(@"D:\Projects\A\DWG", rules));
        Assert.Equal(@"\\nas\drawings\RA", OutputDirectoryPolicy.Normalize(@"\\nas\drawings\RA", rules));
        Assert.Throws<BridgeException>(() => OutputDirectoryPolicy.Normalize(@"C:\Users\x\Documents", rules));
        Assert.Throws<BridgeException>(() => OutputDirectoryPolicy.Normalize(@"\\other\share\x", rules));
    }

    [Fact]
    public void Environment_rules_protect_system_folders()
    {
        OutputPathRules rules = OutputPathRules.FromEnvironment();
        string? windows = Environment.GetEnvironmentVariable("SystemRoot");
        Assert.NotNull(windows);
        Assert.Throws<BridgeException>(() => OutputDirectoryPolicy.Normalize(Path.Combine(windows!, "Temp", "x"), rules));
    }

    [Fact]
    public void Skip_existing_leaves_existing_files_out_of_the_work()
    {
        var drawings = new List<DrawingRecord> { D("[P.1]", plot: "A"), D("[P.2]", plot: "B") };
        var plan = OutputPlanner.Plan(drawings, new OutputOptions(), @"C:\Out", ".pdf", p => p.EndsWith(@"\A.pdf", StringComparison.Ordinal));
        List<PlannedFile> work = OutputPlanner.EnsureWritable(plan, plan.Files, overwrite: false, skipExisting: true, out var skipped);
        Assert.Equal(["B.pdf"], work.Select(f => f.RelativePath));
        Assert.Equal(["A.pdf"], skipped.Select(f => f.RelativePath));
        Assert.Throws<BridgeException>(() => OutputPlanner.EnsureWritable(plan, plan.Files, overwrite: true, skipExisting: true, out _));
    }

    [Fact]
    public void Too_long_target_paths_are_rejected_early()
    {
        string dir = @"C:\" + string.Join(@"\", Enumerable.Repeat("very-long-folder-name", 8));
        var ex = Assert.Throws<BridgeException>(() =>
            OutputPlanner.Plan([D("[P.1]", plot: new string('x', 60))], new OutputOptions(), dir, ".dwg", _ => false));
        Assert.Contains("too long", ex.Message);
    }

    [Fact]
    public void Wildcard_is_linear_and_bounded()
    {
        string value = new string('a', 5000);
        string pattern = string.Concat(Enumerable.Repeat("*a", 40)) + "b";
        var watch = Stopwatch.StartNew();
        Assert.False(Wildcard.IsMatch(value, pattern));
        Assert.True(watch.ElapsedMilliseconds < 2000, "wildcard took " + watch.ElapsedMilliseconds + " ms");
        Assert.Throws<BridgeException>(() => Wildcard.IsMatch("x", new string('*', Wildcard.MaxPatternLength + 1)));
        Assert.True(Wildcard.IsMatch("ABC", "*"));
        Assert.True(Wildcard.IsMatch("", "*"));
        Assert.False(Wildcard.IsMatch("", "?"));
        Assert.True(Wildcard.IsMatch("A.10", "*.1?"));
    }

    [Theory]
    [InlineData("Zespó³ B1-", 1250, "Zespół B1-")]
    [InlineData("Zespół B1-", 1250, "Zespół B1-")]
    [InlineData("BAYRAMİÇ", 1250, "BAYRAMİÇ")]
    [InlineData("Poz. P1-", 1250, "Poz. P1-")]
    [InlineData("Müller", 1250, "Müller")]
    [InlineData("Español", 1250, "Español")]
    [InlineData("Ź¹ł³", 1250, "Ź¹ł³")]
    [InlineData("Zespó³", 0, "Zespó³")]
    [InlineData("", 1250, "")]
    [InlineData(null, 1250, "")]
    public void TextRepair_fixes_only_misdecoded_text(string? input, int codePage, string expected) =>
        Assert.Equal(expected, TextRepair.FixMisdecoded(input, codePage));

    [Fact]
    public void TextRepair_code_page_comes_from_environment()
    {
        string? old = Environment.GetEnvironmentVariable(TextRepair.CodePageVariable);
        try
        {
            Environment.SetEnvironmentVariable(TextRepair.CodePageVariable, "0");
            Assert.Equal(0, TextRepair.CodePageFromEnvironment());
            Environment.SetEnvironmentVariable(TextRepair.CodePageVariable, null);
            Assert.Equal(TextRepair.DefaultCodePage, TextRepair.CodePageFromEnvironment());
        }
        finally
        {
            Environment.SetEnvironmentVariable(TextRepair.CodePageVariable, old);
        }
    }

    [Fact]
    public void Settings_with_a_dtd_are_rejected()
    {
        const string xml = "<!DOCTYPE a [<!ENTITY x \"y\">]><DwgExportOptions />";
        Assert.Equal(ErrorCodes.InvalidArgument, Assert.Throws<BridgeException>(() => DwgExportSettings.Parse(xml, "x")).Code);
    }

    [Theory]
    [InlineData("0.0001", "0.0001")]
    [InlineData("Infinity", "1.0")]
    [InlineData("2", "2")]
    public void Snapshot_scale_keeps_precision(string input, string expected) => Assert.Equal(expected, DwgVersions.NormalizeScale(input));

    [Fact]
    public void Z_limits_are_global_even_for_a_raised_grid()
    {
        var frame = new CoordinateSystemInfo { Origin = new Vec3(0, 0, 5000) };
        var grid = GridDefinition.FromTeklaStrings(0, "0 6000", "1 2", "0 5000", "A B", "0", "+0", frame);
        GridBox box = GridSpecResolver.Resolve("1-2/A", [grid], 1000, 0, 0, 3500, null);
        Assert.Equal(0, box.GlobalBox.Min.Z);
        Assert.Equal(3500, box.GlobalBox.Max.Z);
        Assert.Contains("global z 0..3500", box.Description);
        Assert.Throws<BridgeException>(() => GridSpecResolver.Resolve("1-2/A+0", [grid], 1000, 0, 0, 3500, null));
    }

    [Fact]
    public void Allow_list_reads_hashes_and_ignores_comments()
    {
        string file = Path.Combine(Path.GetTempPath(), "tekla-mcp-allow-" + Guid.NewGuid().ToString("N") + ".txt");
        string sha = MacroAllowList.Sha256Hex(System.Text.Encoding.UTF8.GetBytes("abc"));
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", sha);
        try
        {
            File.WriteAllLines(file, [MacroAllowList.FileHeader(), "", "# " + new string('0', 64), MacroAllowList.EntryLine(sha.ToUpperInvariant(), @"C:\m\A.cs"), "not-a-hash x"]);
            MacroAllowList list = MacroAllowList.Load(file);
            Assert.Equal(1, list.Count);
            Assert.True(list.Contains(sha));
            Assert.False(list.Contains(new string('0', 64)));
            Assert.Equal(0, MacroAllowList.Load(file + ".missing").Count);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("var s = $\"{b.Insert()}\";", "object-write")]
    [InlineData("b.@Modify();", "object-write")]
    [InlineData("b.\\u004Dodify();", "object-write")]
    [InlineData("Action a = b.Modify;", "object-write")]
    [InlineData("using Op = Tekla.Structures.Model.Operations.Operation;", "operation-alias")]
    [InlineData("using static Tekla.Structures.Model.Operations.Operation;", "operation-alias")]
    [InlineData("Operation.RunMacro(\"x.cs\");", "nested-macro")]
    [InlineData("File.WriteAllText(p, s);", "file-write")]
    [InlineData("var w = new StreamWriter(p);", "file-write")]
    [InlineData("new FileInfo(p).CopyTo(q);", "file-write")]
    [InlineData("akit.Callback(cmd, \"\", \"main_frame\");", "dynamic-akit-command")]
    [InlineData("var p = new ProcessStartInfo(\"x\");", "process")]
    [InlineData("var c = new HttpClient();", "network")]
    [InlineData("[DllImport(\"user32\")] static extern int X();", "native-code")]
    public void Scanner_catches_common_evasions(string code, string rule) =>
        Assert.Contains(MacroPolicy.Scan(code), f => f.Rule == rule);

    [Fact]
    public void Scanner_accepts_plain_namespace_imports() =>
        Assert.Empty(MacroPolicy.Scan("using Tekla.Structures.Model.Operations;\nusing Tekla.Structures.Drawing;\nint x = 1;"));
}
