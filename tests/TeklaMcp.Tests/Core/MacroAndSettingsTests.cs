using TeklaMcp.Core.Macros;
using TeklaMcp.Core.Output;
using TeklaMcp.Core.Protocol;

namespace TeklaMcp.Tests.Core;

public class MacroPolicyTests
{
    // Shipped Tekla macro (environments\common\macros\modeling\CloseTemporaryViews.cs): read/view only.
    private const string SafeMacro = """
        using Tekla.Structures;
        using Tekla.Structures.Model;
        using Tekla.Structures.Model.UI;

        namespace Tekla.Technology.Akit.UserScript
        {
            public class Script
            {
                public static void Run(Tekla.Technology.Akit.IScript akit)
                {
                    Model myModel = new Model();
                    ModelViewEnumerator ViewEnum = ViewHandler.GetTemporaryViews();
                    while (ViewEnum.MoveNext())
                    {
                        Tekla.Structures.Model.UI.View View = ViewEnum.Current;
                        ViewHandler.HideView(View);
                    }
                }
            }
        }
        """;

    [Theory]
    [InlineData("A.cs", "A.cs")]
    [InlineData("  My Macro.CS ", "My Macro.CS")]
    public void ValidateName_accepts_plain_cs_names(string input, string expected) => Assert.Equal(expected, MacroPolicy.ValidateName(input));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData(@"..\x.cs")]
    [InlineData("a/b.cs")]
    [InlineData(@"C:\m\x.cs")]
    [InlineData("x.txt")]
    [InlineData("x.cs.bat")]
    public void ValidateName_rejects_paths_and_other_types(string? input) =>
        Assert.Equal(ErrorCodes.InvalidArgument, Assert.Throws<BridgeException>(() => MacroPolicy.ValidateName(input)).Code);

    [Fact]
    public void ValidateScope_normalises_and_rejects_unknown()
    {
        Assert.Equal("drawings", MacroPolicy.ValidateScope(" Drawings "));
        Assert.Equal("modeling", MacroPolicy.ValidateScope(null));
        Assert.Throws<BridgeException>(() => MacroPolicy.ValidateScope("x"));
    }

    [Fact]
    public void Scan_passes_a_read_only_macro() => Assert.Empty(MacroPolicy.Scan(SafeMacro));

    [Theory]
    [InlineData("beam.Modify();", "object-write")]
    [InlineData("part . Delete ( );", "object-write")]
    [InlineData("new Beam().Insert();", "object-write")]
    [InlineData("model.CommitChanges();", "commit")]
    [InlineData("akit.Callback(\"acmd_save_model\", \"\", \"main_frame\");", "save-command")]
    [InlineData("akit.PushButton(\"modify_button\", \"part_dial\");", "modify-command")]
    [InlineData("akit.Callback(\"acmd_perform_numbering\", \"\", \"main_frame\");", "numbering-command")]
    [InlineData("akit.Callback(\"acmd_copy_translate\", \"\", \"main_frame\");", "model-edit-command")]
    [InlineData("var s = @\"C:\\temp\\delete_me\";", "delete-command")]
    [InlineData("var s = \"a\\\"Save\\\"b\";", "save-command")]
    [InlineData("Operation.MoveObject(b, v);", "model-operation")]
    [InlineData("Operation.SaveAsWebModel(\"x\");", "model-operation")]
    [InlineData("dh.SaveActiveDrawing();", "drawing-write")]
    [InlineData("dh.CloseActiveDrawing(true);", "drawing-close-save")]
    [InlineData("p.SetUserProperty(\"X\", 1);", "user-property")]
    [InlineData("File.Delete(path);", "file-write")]
    [InlineData("System.Diagnostics.Process.Start(\"cmd\");", "process")]
    [InlineData("Assembly.LoadFrom(x);", "reflection")]
    [InlineData("dynamic d = x;", "reflection")]
    public void Scan_flags_risky_code(string code, string rule)
    {
        List<MacroFinding> findings = MacroPolicy.Scan(code);
        Assert.Contains(findings, f => f.Rule == rule);
        Assert.All(findings, f => Assert.Equal(1, f.Line));
    }

    [Fact]
    public void Scan_ignores_comments_and_keeps_line_numbers()
    {
        string code = "// beam.Delete();\n/* block\n   part.Modify(); */\nint x = 1;\nbeam.Delete();\n";
        List<MacroFinding> findings = MacroPolicy.Scan(code);
        MacroFinding f = Assert.Single(findings);
        Assert.Equal(5, f.Line);
        Assert.Equal("beam.Delete();", f.Excerpt);
    }

    [Fact]
    public void Scan_reports_line_of_multiline_verbatim_literal()
    {
        string code = "int a = 0;\nvar s = @\"first\nsecond delete\";\nint b = 0;";
        MacroFinding f = Assert.Single(MacroPolicy.Scan(code));
        Assert.Equal(2, f.Line);
    }

    [Fact]
    public void Scan_does_not_flag_code_words_inside_strings_as_code()
    {
        // ".Modify(" appears only inside a string: the code rule must not fire, the literal rule does.
        List<MacroFinding> findings = MacroPolicy.Scan("var s = \"x.Modify()\";");
        Assert.DoesNotContain(findings, f => f.Rule == "object-write");
        Assert.Contains(findings, f => f.Rule == "modify-command");
    }

    [Fact]
    public void Scan_handles_char_literals()
    {
        Assert.Empty(MacroPolicy.Scan("char q = '\"'; char b = '\\\\'; int x = 1;"));
    }
}

public class DwgSettingsTests
{
    private const string Standard = """
        <?xml version="1.0" encoding="utf-8"?>
        <DwgExportOptions Version="1.1">
          <FileAttributes FileExtension=".dwg" FilePrefix="TEKLA_" FileSuffix="" FileVersion="Dwg.UI.DwgFileVersion.vAC24" />
          <Preferences OpenFolder="true" OutputDirectory=".\PlotFiles" UpdateExisting="false" EmbedImages="true" WithoutBlocks="false" IncludeViewsOutsideSheet="false" SnapshotToModelSpace="true" SnapshotScale="1.0" CoordinatesToUse="Local" />
          <LayerRules>&lt;?xml version="1.0" encoding="utf-16"?&gt;
        &lt;ObjectMappingRules&gt;&lt;LayerTemplate /&gt;&lt;Version&gt;1.0&lt;/Version&gt;&lt;/ObjectMappingRules&gt;</LayerRules>
        </DwgExportOptions>
        """;

    [Fact]
    public void Parse_reads_tekla_standard_settings()
    {
        DwgExportSettings s = DwgExportSettings.Parse(Standard, "standard.dwgsetting");
        Assert.Equal("vAC24", s.FileVersion);
        Assert.True(s.EmbedImages);
        Assert.False(s.WithoutBlocks);
        Assert.True(s.SnapshotToModelSpace);
        Assert.Equal("1.0", s.SnapshotScale);
        Assert.Equal("Local", s.Coordinates);
        Assert.StartsWith("<?xml", s.LayerRulesXml);
        Assert.Contains("<ObjectMappingRules>", s.LayerRulesXml);
    }

    [Fact]
    public void Parse_uses_defaults_for_missing_attributes()
    {
        DwgExportSettings s = DwgExportSettings.Parse("<DwgExportOptions />", "x");
        Assert.Equal("vAC24", s.FileVersion);
        Assert.True(s.EmbedImages);
        // Tekla's engine exports nothing without a matching rule, so a file without rules gets the "export all" rule.
        Assert.Equal(DwgExportSettings.ExportAllLayerRulesXml, s.LayerRulesXml);
        Assert.True(s.UsesBuiltInLayerRules);
    }

    [Fact]
    public void Parse_keeps_the_rules_of_the_file()
    {
        DwgExportSettings s = DwgExportSettings.Parse(Standard, "standard.dwgsetting");
        Assert.False(s.UsesBuiltInLayerRules);
        Assert.NotEqual(DwgExportSettings.ExportAllLayerRulesXml, s.LayerRulesXml);
    }

    [Fact]
    public void Defaults_match_tekla_standard_and_export_everything()
    {
        DwgExportSettings s = DwgExportSettings.Defaults();
        Assert.True(s.SnapshotToModelSpace);
        Assert.True(s.UsesBuiltInLayerRules);
        Assert.Contains("IncludeInExport=\"true\"", s.LayerRulesXml);
        Assert.Contains("ObjectType=\"DrawingObject\"", s.LayerRulesXml);
    }

    [Theory]
    [InlineData("not xml")]
    [InlineData("<Other />")]
    public void Parse_rejects_other_files(string xml) =>
        Assert.Equal(ErrorCodes.InvalidArgument, Assert.Throws<BridgeException>(() => DwgExportSettings.Parse(xml, "x")).Code);

    [Theory]
    [InlineData("2010", "vAC24")]
    [InlineData("2000", "vAC15")]
    [InlineData("2013", "vAC27")]
    [InlineData("vac21", "vAC21")]
    [InlineData("Dwg.UI.DwgFileVersion.vAC18", "vAC18")]
    public void Versions_map_years_and_keys(string input, string expected) => Assert.Equal(expected, DwgVersions.ToKey(input));

    [Theory]
    [InlineData("2018")]
    [InlineData("")]
    [InlineData("vAC32")]
    public void Versions_reject_unsupported(string input) => Assert.Throws<BridgeException>(() => DwgVersions.ToKey(input));

    [Fact]
    public void Versions_convert_back_and_scale_is_normalised()
    {
        Assert.Equal("2010", DwgVersions.ToYear("vAC24"));
        Assert.Equal("1.5", DwgVersions.NormalizeScale("1,5"));
        Assert.Equal("1.0", DwgVersions.NormalizeScale("abc"));
        Assert.Equal("1.0", DwgVersions.NormalizeScale("-2"));
    }
}
