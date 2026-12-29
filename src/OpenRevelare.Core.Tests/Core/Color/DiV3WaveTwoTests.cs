using OpenRevelare.Core;
using OpenRevelare.ColorManagement;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class DiV3WaveTwoTests
{
    [Theory]
    [InlineData(95,0,0)]
    [InlineData(300,.011426,.007457)]
    [InlineData(445,.077843,.054293)]
    [InlineData(470,.10000,.071485)]
    [InlineData(685,.45280,.515617)]
    [InlineData(800,.682196,1.180303)]
    [InlineData(900,.828910,2.067270)]
    [InlineData(1023,.93110,3.265338)]
    public void Academy_neutral_reference(double code, double sdr, double hdr)
    {
        var scene = NegativeSceneAdapter.FromCineon(code,code,code);
        foreach (var space in new[] {ColorSpaces.Rec709, ColorSpaces.DisplayP3, ColorSpaces.AdobeRgb, ColorSpaces.Rec2020})
        {
            bool wide = space == ColorSpaces.Rec2020;
            var (r,g,b) = Aces2Output.For(wide ? 1000 : 100,space).Transform(scene);
            foreach (double v in new[] {r,g,b})
                Assert.InRange(Math.Abs((wide ? v*100/203 : v) - (wide ? hdr : sdr)),0,1e-5);
        }
    }

    [Fact]
    public void Warm_Academy_transform_does_not_allocate_per_pixel()
    {
        var odt = Aces2Output.For(1000, ColorSpaces.Rec2020);
        var grey = NegativeSceneAdapter.FromCineon(470,470,470);
        var skin = (.48, .22, .12);
        var expectedGrey = odt.Transform(grey);
        var expectedSkin = odt.Transform(skin);
        long start = GC.GetAllocatedBytesForCurrentThread();
        bool stable = true;
        for (int i = 0; i < 4096; i++)
            stable &= odt.Transform(grey) == expectedGrey && odt.Transform(skin) == expectedSkin;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.True(stable);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Signed_red_and_lower_master_peak_are_bounded_in_target_space()
    {
        var red = ColorSpaces.Apply(ColorSpaces.Convert(ColorSpaces.Rec2020,ColorSpaces.Srgb),[1,0,0]);
        var v = red.Select(x => (float)(x*2)).ToArray();
        HighlightRolloff.BoundBt2020(v,1);
        for (int i=0;i<3;i++) Assert.Equal(red[i],v[i],5);
        Assert.Equal(400,PrintStockCatalog.CompressPeak(1000,1000,400),7);
        Assert.Equal(203,PrintStockCatalog.CompressPeak(203,1000,400));
        Assert.Equal(800,PrintStockCatalog.CompressPeak(800,1000,2000));
    }

    [Fact]
    public void Catalog_loads_both_members_and_uses_the_correct_partner()
    {
        var p = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi, CinemaDiSettings = new() };
        Assert.Equal(DigitalCinemaDrt.Aces2V1,p.CinemaDiSettings.DigitalDrt);
        p.CinemaDiSettings.SwitchBranch(CinemaDiRenderBranch.FilmPrint);
        Assert.Equal("or.vision2383.d65",p.PrintLut);
        Assert.Equal(8,PrintStockCatalog.Stocks.Count);
        Assert.Equal(["or.kodak5383.d65", "or.kodak5384.d65", "or.exr5386.d65"],
            PrintStockCatalog.Stocks.Where(s => s.Group == "Historical").Select(s => s.Id));
        foreach (var stock in PrintStockCatalog.Stocks)
        {
            p.PrintLut = stock.Id;
            Assert.True(PrintLuts.IsBuiltin(stock.Id));
            foreach (var member in new[] {stock.Sdr,stock.Hdr})
            {
                var target = member == stock.Sdr ? OutputTarget.Sdr(ColorSpaces.Srgb) : OutputTarget.Hdr(400);
                var lut = ColorPipeline.PrintLutFor(p,target,ColorPipelineVersion.DiV3)!.Value;
                Assert.Equal(member.LatticeSha256,lut.Lut.ContentIdentity);
                Assert.Equal(member.Output,lut.Contract.Output.ToString());
            }
        }
    }

    [Fact]
    public void Bundled_stocks_sample_graded_Cineon_density_directly_in_both_members()
    {
        using var cmm = new LittleCmsEngine();
        var p = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi, CinemaDiSettings = new() };
        p.CinemaDiSettings.SwitchBranch(CinemaDiRenderBranch.FilmPrint);
        foreach (var stock in PrintStockCatalog.Stocks)
        {
            p.PrintLut = stock.Id;
            foreach (int peak in new[] { 0, 1000 })
            {
                p.HdrPeakNits = peak;
                var target = p.ResolvedOutputTarget;
                float[] film = [.26f, .12f, .08f, .04f, .15f, .31f];
                var expected = (float[])film.Clone();
                LogEncoding.ToCineonDi(expected, p);
                var use = ColorPipeline.PrintLutFor(p, target, ColorPipelineVersion.DiV3)!.Value;
                use.Lut.Apply(expected);
                if (target.IsExtended)
                {
                    Pq.DecodeToCarrier(expected, OutputTarget.ReferenceWhiteNits);
                    PrintStockCatalog.MapPeak(expected, stock.Hdr.PeakNits, target);
                    OutputRender.Convert(expected, ColorSpaces.Rec2020, target.Space, GamutMapping.PreserveExtended);
                }
                else
                    ColorPipeline.ConvertPrintLutNativeOutput(expected, ColorPipeline.NativeSpaceOf(use.Contract.Output), target.Space, cmm);
                ColorPipeline.ToOutputTargetFor(film, p, target, ColorPipelineVersion.DiV3, cmm);
                Assert.Equal(expected, film);
            }
        }
    }

    [Fact]
    public void Matched_grey_never_needs_negative_gain()
    {
        using var cmm = new LittleCmsEngine();
        var p = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi, CinemaDiSettings = new(), HdrPeakNits = 1000 };
        var film = new PreparedFilmFrame(new ImageBuffer(1,1,Enumerable.Repeat((float)Math.Pow(10,-1.106),3).ToArray()),
            null,ColorPipelineVersion.DiV3);
        var master = Pipeline.RenderPreparedFilm(film,p,film.PipelineVersion,cmm);
        var template = Pipeline.RenderPreparedFilm(film,p.SdrRendition(version:film.PipelineVersion),film.PipelineVersion,cmm);
        var paired = HdrGainMap.ColourMatchedSdrBase(template,master,ColorSpaces.Srgb);
        Assert.True(master.Pixels.Data[0] >= .183f);
        Assert.Equal(.183,Srgb.SrgbToLinear(template.Pixels.Data[0]),4);
        Assert.Equal(.183,Srgb.SrgbToLinear(paired.Pixels.Data[0]),4);
        p.CinemaDiSettings.Aces2Reference = Aces2ReferenceMode.CinemaReference;
        var cinemaSdr = Pipeline.RenderPreparedFilm(film,p.SdrRendition(version:film.PipelineVersion),film.PipelineVersion,cmm);
        Assert.Equal(.1, Srgb.SrgbToLinear(cinemaSdr.Pixels.Data[0]), 4);
        var absolute = Pipeline.RenderPreparedFilm(film,p,film.PipelineVersion,cmm);
        Assert.Equal(.071485,absolute.Pixels.Data[0],4);
        Assert.NotEqual(master.Fingerprint, absolute.Fingerprint);
    }

    [Fact]
    public void Cineon_decodes_in_working_primaries_and_relative_hdr_preserves_the_neutral_ramp()
    {
        var scene = NegativeSceneAdapter.FromCineon(600,470,300);
        var ap1 = NegativeSceneAdapter.Multiply(NegativeSceneAdapter.ToAp1, scene);
        Assert.Equal(NegativeSceneAdapter.Decode(600), ap1.Item1, 8);
        Assert.Equal(.18, ap1.Item2, 8);
        Assert.Equal(NegativeSceneAdapter.Decode(300), ap1.Item3, 8);
        var target = OutputTarget.Hdr(1000);
        var codes = Enumerable.Range(95, 929).SelectMany(code => Enumerable.Repeat(code / 1023f, 3)).ToArray();
        Aces2Output.Render(codes, target);
        var sdr = Aces2Output.For(100, ColorSpaces.Rec709);
        for (int code = 95; code <= 1023; code++)
        {
            double light = NegativeSceneAdapter.Decode(code) * Aces2Output.ModernDisplaySceneGain;
            double grey = sdr.Transform((light, light, light)).Item1;
            Assert.InRange(codes[(code - 95) * 3], grey - 1e-5, target.HighlightHeadroom + 1e-5);
        }
    }

    // AP0 to linear limiting RGB, in units of 100 nits. Vectors from the
    // single-precision forward CTL reference at aces-core 069b0bc3.
    [Theory]
    [InlineData(1,0,0,.99348092,0,.01398291,1.47753155,.00750478,.00316316)]
    [InlineData(0,1,0,0,.52091694,.06771551,0,1.22721994,0)]
    [InlineData(0,0,1,0,.03638919,.37482992,0,.00475712,.69737983)]
    [InlineData(.48,.22,.12,.51665449,.09962876,.06427506,.59629375,.19919154,.11150686)]
    public void Academy_chromatic_reference(double r,double g,double b,double sr,double sg,double sb,
        double hr,double hg,double hb)
    {
        var s = Aces2Output.For(100,ColorSpaces.Rec709).Transform((r,g,b));
        var h = Aces2Output.For(1000,ColorSpaces.Rec2020).Transform((r,g,b));
        foreach (double delta in new[] { s.Item1-sr,s.Item2-sg,s.Item3-sb,h.Item1-hr,h.Item2-hg,h.Item3-hb })
            Assert.InRange(Math.Abs(delta),0,.0001);
    }

    private static float Density(int code) => (float)Math.Pow(10,(code-1023)*.002);

    [Fact]
    public void Placement_uses_cosited_codes_excludes_fill_and_keeps_the_print_grade()
    {
        var film = new PreparedFilmFrame(new ImageBuffer(5,1,
            [Density(200),Density(400),Density(600), Density(470),Density(470),Density(470),
             Density(700),Density(250),Density(300), 1,1,1, float.NaN,1,1]),
             [false,false,false,true,false], ColorPipelineVersion.DiV3);
        var baseCodes = CineonPlacement.Histogram(film);
        Assert.Equal(3,baseCodes.Count);
        Assert.Equal(.2126*200+.7152*400+.0722*600,baseCodes.Percentiles[2],2);
        Assert.All(baseCodes.Bins,row => Assert.Equal(3,row.Sum()));
        var p = new FrameParams {RenderWorkflow=RenderWorkflowMode.CinemaDi, PrintContrast=.5, PrintExposureEv=.3};
        foreach (int aim in new[] {445,470})
        {
            p.PrintExposureEv = CineonPlacement.PlacePatchAtCode(p,CineonPlacement.Histogram(film,p).Percentiles[2],aim);
            Assert.Equal(aim,CineonPlacement.Histogram(film,p).Percentiles[2],2);
            Assert.Equal(.5,p.PrintContrast);
        }
    }

    [Fact]
    public void Matching_solves_for_the_active_stock_and_rejects_unreachable_targets()
    {
        using var cmm = new LittleCmsEngine();
        var p = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi, CinemaDiSettings = new() };
        p.CinemaDiSettings.SwitchBranch(CinemaDiRenderBranch.FilmPrint);
        float[] patch = [Density(470),Density(470),Density(470)];
        var match = CineonPlacement.AutoMatchMidGreyToPrint(p,patch,cmm);
        Assert.True(match.CanApply);
        Assert.InRange(Math.Abs(match.Residual),0,.001);
        Assert.False(CineonPlacement.AutoMatchMidGreyToPrint(p,patch,cmm,2).CanApply);
        Assert.Equal(0,p.PrintExposureEv);
        Assert.Equal(CinemaDiRenderBranch.FilmPrint,p.CinemaDiSettings.RenderBranch);
    }

    [Fact]
    public void Pq_import_requires_consent_and_derives_from_the_effective_master()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path,"LUT_3D_SIZE 2\n"+string.Concat(Enumerable.Repeat("0.7 0.7 0.7\n",8)));
            var lut = PrintLuts.Validate(path);
            var p = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi, HdrPeakNits=400,
                PrintLut=path, PrintLutOutput="Rec2020Pq" };
            var asset = PrintLuts.ConfirmImport(lut,true,LutOutputEncoding.Rec2020Pq);
            p.CinemaDiSettings.ExternalContract = asset;
            const ColorPipelineVersion version = ColorPipelineVersion.DiV3;
            var sdr = OutputTarget.Sdr(ColorSpaces.Srgb);
            Assert.Throws<NotSupportedException>(() => ColorPipeline.PrintLutFor(p,sdr,version));
            Assert.Throws<InvalidDataException>(() => (asset with {MasterPeakNits=400}).Verify(lut,path,asset.Output));
            p.CinemaDiSettings.ExternalContract = asset with { DeriveSdr=true };
            var template = p.SdrRendition(version:version);
            var samples = new float[] { .1f,.1f,.1f };
            using var cmm = new LittleCmsEngine();
            ColorPipeline.ToOutputTargetFor(samples,template,sdr,version,cmm);
            double compressed = PrintStockCatalog.CompressPeak(Pq.ToNits(.7f),1000,400);
            double expected = PrintStockCatalog.CompressPeak(compressed/203,400d/203,1,.5);
            Assert.Equal(expected,Srgb.SrgbToLinear(samples[0]),4);
            Assert.Equal(400,p.HdrPeakNits);
        }
        finally { PrintLuts.Forget(path); File.Delete(path); }
    }

    private static MeterPatch Patch(int code)
    {
        double h = (1023-code)*.002;
        return new(h,h,h,100,0,0);
    }

    [Theory]
    [InlineData("kodak-endura-premier",470,200,1,2)]
    [InlineData("kodak-endura-premier",470,250,1.1951,2)]
    [InlineData("kodak-ektacolor-edge",470,200,1.4154,2)]
    [InlineData("kodak-ektacolor-edge",470,250,1.7370,2)]
    [InlineData("kodak-portra-endura",470,200,1.7091,2)]
    [InlineData("kodak-portra-endura",470,250,2.0975,2)]
    [InlineData("kodak-portra-endura",420,200,2.0975,2)]
    [InlineData("ilford-mgfb",470,200,1,2)]
    [InlineData("ilford-mgfb",470,250,1,4)]
    [InlineData("ilford-mgfb",420,200,1,4)]
    public void Physical_fit_preserves_grey(string id,int grey,int shadow,double slope,double grade)
    {
        var paper = DarkroomPaperCatalog.Get(id);
        var policy = paper.IsMonochrome ? PaperFitPolicy.PreferPhysicalGrade : PaperFitPolicy.AllowDigitalSlope;
        var fit = DarkroomEnlargerMath.SolveGreyShadow(new(Patch(grey),Patch(shadow),.18,.95,policy,false,3),paper,new());
        Assert.True(fit.CanApply);
        Assert.Equal(grade,fit.Grade);
        Assert.InRange(Math.Abs(slope-fit.Slope),0,.0001);
        Assert.All(fit.GreyRgb,v => Assert.Equal(.18,v,6));
        Assert.All(fit.ShadowDensityFraction,v => Assert.True(v>=.95-1e-4));
        Assert.All(fit.U,v => Assert.Equal((grey-470)*.002*fit.Slope,v,6));
    }

    [Fact]
    public void Locked_half_grades_reach_the_target_or_report_a_real_shortfall()
    {
        var paper = DarkroomPaperCatalog.Get("ilford-mgfb");
        for (int half=-2; half<=10; half++)
        foreach (double flash in new[] { 0,.05,.1 })
        foreach (double matte in new[] { 0,.5,1 })
        {
            var settings = new DarkroomModeSettings { PaperGrade=half*.5, PaperPreflash=flash, PaperSurfaceMatte=matte };
            var request = new PaperFitRequest(Patch(420),Patch(200),Policy:PaperFitPolicy.AllowDigitalSlope,MaxSlope:3);
            var fit = DarkroomEnlargerMath.SolveGreyShadow(request,paper,settings);
            Assert.Equal(settings.PaperGrade,fit.Grade);
            var response = new PaperResponse(paper,settings,1);
            double Exposure(int code) => 1.106+fit.Slope*((1023-code)*.002-1.106)+fit.U[1];
            double density = response.Density(Exposure(200),true)/response.Density(double.PositiveInfinity,true);
            Assert.Equal(density,fit.ShadowDensityFraction[1],8);
            Assert.Equal(.18,response.Reflectance(Exposure(420),true),5);
            if (fit.CanApply) Assert.True(density >= .95-1e-4);
            else Assert.Contains("shadow-shortfall",fit.Warnings);
        }
    }

    [Fact]
    public void Cap_and_reversed_samples_are_diagnostic()
    {
        var paper = DarkroomPaperCatalog.Get("kodak-portra-endura");
        var request = new PaperFitRequest(Patch(420),Patch(200),Policy:PaperFitPolicy.AllowDigitalSlope);
        var limited = DarkroomEnlargerMath.SolveGreyShadow(request,paper,new());
        Assert.False(limited.CanApply);
        Assert.Equal(2,limited.Slope);
        Assert.Equal(-.2,limited.U[0],6);
        Assert.False(DarkroomEnlargerMath.SolveGreyShadow(request with { ShadowH=Patch(470) },paper,new()).CanApply);
    }
}
