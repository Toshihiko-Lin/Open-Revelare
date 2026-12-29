using OpenRevelare.Core;
using OpenRevelare.Gui.ViewModels;
using Xunit;

namespace OpenRevelare.Tests;

/// <summary>
/// The film-style picker's rows and selection across the states that rebuild it (D-033 /
/// D-034): construction, the HDR toggle, and the output declaration.
/// </summary>
public sealed class PrintLutPickerTests
{
    [Fact]
    public void Film_stock_categories_split_modern_and_historical_in_order()
    {
        using var vm = new MainViewModel { RenderWorkflowIndex = 1 };
        vm.CinemaBranch = CinemaDiRenderBranch.FilmPrint;
        Assert.True(vm.ShowLutCategories);
        Assert.Equal(new[] { "", "__builtin_modern__", "__builtin_historical__" },
            vm.LutCategories.Take(3).Select(c => c.Key));
        Assert.Equal(5 + PrintLuts.Bundled().Count, vm.LutCategories.Single(c => c.Key == "__builtin_modern__").Count);
        Assert.Equal(3, vm.LutCategories.Single(c => c.Key == "__builtin_historical__").Count);
        Assert.All(vm.CinemaStocks.Where(s => PrintLuts.IsBuiltin(s.Path)), stock =>
            Assert.Equal(PrintStockCatalog.Find(stock.Path)?.Group == "Historical"
                ? "__builtin_historical__" : "__builtin_modern__", stock.CategoryKey));
    }

    [Fact]
    public void Refresh_detects_folder_changes_and_preserves_active_selection()
    {
        string dir = Path.Combine(Path.GetTempPath(), "openrevelare-luts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var vm = new MainViewModel { RenderWorkflowIndex = 1 };
            vm.PrintLutIndex = 1;
            string selected = vm.PrintLutNames[vm.PrintLutIndex];
            string path = Path.Combine(dir, "custom.cube");
            File.WriteAllText(path, "TITLE \"Custom LUT\"\nLUT_3D_SIZE 2\n" + string.Join("\n", Enumerable.Repeat("0 0 0", 8)));
            vm.RefreshPrintLuts(dir);
            Assert.Contains("Custom LUT", vm.PrintLutNames);
            Assert.Equal(selected, vm.PrintLutNames[vm.PrintLutIndex]);
            File.Delete(path);
            vm.RefreshPrintLuts(dir);
            Assert.DoesNotContain("Custom LUT", vm.PrintLutNames);
            Assert.Equal(selected, vm.PrintLutNames[vm.PrintLutIndex]);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Nested_user_luts_include_folder_paths_while_root_titles_stay_unchanged()
    {
        var dir = Directory.CreateTempSubdirectory("gui-lut-picker-folders-");
        try
        {
            void Write(string relativePath, string title)
            {
                string path = Path.Combine(dir.FullName, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, $"TITLE \"{title}\"\nLUT_3D_SIZE 2\n"
                    + string.Join("\n", Enumerable.Repeat("0 0 0", 8)));
            }

            Write("root.cube", "Root title");
            Write(Path.Combine("Resolve", "look.cube"), "Resolve title");
            Write(Path.Combine("Kodak", "2383", "look.CUBE"), "Print title");

            using var vm = new MainViewModel { RenderWorkflowIndex = 1 };
            vm.RefreshPrintLuts(dir.FullName);

            Assert.Equal(1, vm.PrintLutNames.Count(name => name == "Root title"));
            Assert.Contains("Resolve / Resolve title", vm.PrintLutNames);
            Assert.Contains("Kodak / 2383 / Print title", vm.PrintLutNames);
        }
        finally { dir.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void External_input_and_output_must_be_confirmed_before_committing(bool declared)
    {
        var dir = Directory.CreateTempSubdirectory("gui-di-lut-");
        string path = Path.Combine(dir.FullName, "look.cube");
        try
        {
            File.WriteAllText(path, "TITLE \"DI look\"\n" + (declared ? "# Input: Cineon Log\n" : "")
                + "LUT_3D_SIZE 2\n" + string.Join("\n", Enumerable.Repeat("0 0 0", 8)));
            using var vm = new MainViewModel { RenderWorkflowIndex = 1 };
            vm.RefreshPrintLuts(dir.FullName);
            vm.PrintLutIndex = vm.PrintLutNames.IndexOf("DI look");
            Assert.True(vm.HasLutImport);
            Assert.Equal(-1, vm.PrintLutOutputIndex);
            Assert.Equal(!declared, vm.NeedsCineonConfirmation);
            Assert.True(vm.CanEditPrintLutContract);
            vm.ConfirmLutImport();
            Assert.Empty(vm.RenderParamsForTest().PrintLut);
            vm.PrintLutOutputIndex = 2;
            vm.ConfirmCineonInput = true;
            vm.ConfirmLutImport();
            Assert.False(vm.HasLutImport);
            Assert.Equal("Srgb", vm.RenderParamsForTest().PrintLutOutput);
            Assert.Empty(vm.PrintLutTargetNote);
            vm.RenderWorkflowIndex = 0;
            Assert.False(vm.CanEditPrintLutContract);
            Assert.Empty(vm.PrintLutTargetNote);
            vm.RenderWorkflowIndex = 1;
            vm.HdrEnabled = true;
            Assert.Equal("印片色 · 单调 HDR 影调", vm.PrintLutTargetNote);
            vm.PrintLutIndex = 1;
            Assert.Equal("印片色 · 单调 HDR 影调", vm.PrintLutTargetNote);
        }
        finally { PrintLuts.Forget(path); dir.Delete(recursive: true); }
    }

    [Fact]
    public void Cinema_DI_opens_with_no_LUT_and_paired_plus_legacy_stocks()
    {
        using var vm = new MainViewModel { RenderWorkflowIndex = 1 };

        // 标准 + six legacy fixtures + eight paired stocks + 选择文件…
        Assert.Equal(16, vm.PrintLutNames.Count);
        Assert.Contains("Kodak EXR 5386 D65", vm.PrintLutNames);
        Assert.Equal(0, vm.PrintLutIndex);
        Assert.False(vm.HasPrintLut);
        Assert.Contains(vm.PrintLutNames, n => n.Contains("Kodak 2383 D65", StringComparison.Ordinal));
    }

    [Fact]
    public void Toggling_HDR_keeps_the_rows_and_the_selection()
    {
        using var vm = new MainViewModel { RenderWorkflowIndex = 1 };
        vm.PrintLutIndex = 1;
        Assert.True(vm.HasPrintLut);

        vm.HdrEnabled = true;
        Assert.Equal(16, vm.PrintLutNames.Count);
        Assert.Equal(1, vm.PrintLutIndex);
        Assert.Equal("印片色 · 单调 HDR 影调", vm.PrintLutTargetNote);

        vm.HdrEnabled = false;
        Assert.Equal(16, vm.PrintLutNames.Count);
        Assert.Equal(1, vm.PrintLutIndex);
        Assert.Equal("", vm.PrintLutTargetNote);

        vm.PrintLutIndex = 0;
        vm.HdrEnabled = true;
        Assert.Equal(0, vm.PrintLutIndex);
        vm.HdrEnabled = false;
        Assert.Equal(0, vm.PrintLutIndex);
    }

    [Fact]
    public void A_cube_whose_header_declares_its_output_offers_no_declaration()
    {
        // The shipped film looks say "Display: ITU-Rec.709, Gamma 2.4" themselves; overriding
        // that is how gamma-2.4 codes end up read as PQ luminance.
        using var vm = new MainViewModel { RenderWorkflowIndex = 1 };
        vm.PrintLutIndex = 1;
        Assert.True(vm.HasPrintLut);
        Assert.False(vm.CanEditPrintLutContract);
        vm.HdrEnabled = true;
        Assert.False(vm.CanEditPrintLutContract);
    }

    [Fact]
    public void The_output_declaration_reaches_the_render_parameters()
    {
        using var vm = new MainViewModel { RenderWorkflowIndex = 1 };
        vm.PrintLutIndex = 1;
        Assert.Equal(0, vm.PrintLutOutputIndex);            // header prefill: Rec709
        Assert.Equal("Rec709", vm.RenderParamsForTest().PrintLutOutput);

        vm.PrintLutOutputIndex = 1;                          // DCI-P3
        Assert.Equal("DciP3", vm.RenderParamsForTest().PrintLutOutput);
        Assert.Contains("DCI-P3", vm.PrintLutContractText, StringComparison.Ordinal);

        vm.PrintLutOutputIndex = -1;                         // ComboBox selection cleared
        Assert.Equal("DciP3", vm.RenderParamsForTest().PrintLutOutput);

        vm.PrintLutIndex = 0;
        var digital = vm.RenderParamsForTest();
        Assert.Equal("DciP3", digital.PrintLutOutput);
        Assert.NotEmpty(digital.PrintLut);
        Assert.Empty(EffectiveFrameParameters.Resolve(digital, ColorPipelineVersion.DiV3).PrintLut);
    }
}
