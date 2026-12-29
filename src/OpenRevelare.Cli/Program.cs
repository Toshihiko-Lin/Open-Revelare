using System.Diagnostics;
using System.Globalization;
using OpenRevelare.Application;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;

// OpenRevelare (C# rewrite) — headless CLI.
//
// Reads a RAW/TIFF negative, runs the density-inversion pipeline, and writes a
// normalized 16-bit TIFF/JPEG or an extended 32-bit float TIFF. Its main job now is
// verification: the --print-* flags
// below are what tools/parity compares against the frozen Python build.
//
//   OpenRevelare.Cli -i neg.tiff -o pos.tiff --input-srgb --color-space sRGB

try
{
    return args.FirstOrDefault() == "audit-input" ? InputAuditCommand.Run(args[1..]) : Run(args);
}
catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    return 2;
}

static int Run(string[] args)
{
    var opts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    string[] darkroomOptions = ["paper", "paper-matte", "paper-grade", "paper-preflash",
        "enlarger-exposure", "enlarger-ymc", "bw-toning", "paper-black", "pre-paper-contrast",
        "meter-grey", "meter-shadow", "shadow-density-fraction", "fit-paper"];

    for (int i = 0; i < args.Length; i++)
    {
        string a = args[i];
        switch (a)
        {
            case "-i": case "--input": opts["input"] = Next(args, ref i, a); break;
            case "-o": case "--output": opts["output"] = Next(args, ref i, a); break;
            case "--input-srgb": flags.Add("input-srgb"); break;
            case "--input-linear": flags.Add("input-linear"); break;
            case "--monochrome": flags.Add("monochrome"); break;
            case "--positive": flags.Add("positive"); break;
            case "--intent": opts["intent"] = Next(args, ref i, a); break;
            case "--compress": opts["compress"] = Next(args, ref i, a); break;
            case "--bench": opts["bench"] = Next(args, ref i, a); break;
            case "--decode-only": flags.Add("decode-only"); break;
            case "--t-base": opts["t-base"] = Next(args, ref i, a); break;
            case "--d-max": opts["d-max"] = Next(args, ref i, a); break;
            case "--grade": opts["grade"] = Next(args, ref i, a); break;
            case "--pivot": opts["pivot"] = Next(args, ref i, a); break;
            case "--d-max-per-channel": opts["d-max-per-channel"] = Next(args, ref i, a); break;
            case "--d-min-per-channel": opts["d-min-per-channel"] = Next(args, ref i, a); break;
            case "--scan-exposure-ev": opts["scan-exposure-ev"] = Next(args, ref i, a); break;
            case "--wb-gains": opts["wb-gains"] = Next(args, ref i, a); break;
            case "--dng-scene-linear": case "--raw-handoff": case "--no-include-di-grade":
                flags.Add(a[2..]);
                break;
            case "--include-di-grade":
                bool include = true;
                if (i + 1 < args.Length && bool.TryParse(args[i + 1], out bool value))
                {
                    include = value;
                    i++;
                }
                flags.Add(include ? "include-di-grade" : "no-include-di-grade");
                break;
            case "--print-contrast": case "--vibrance":
            case var option when option.StartsWith("--", StringComparison.Ordinal) && darkroomOptions.Contains(option[2..]):
            case "--workflow": case "--pipeline-version": case "--print-exposure": case "--printer-lights":
                opts[a[2..]] = i + 1 < args.Length ? Next(args, ref i, a) : "";
                break;
            case "--exposure": opts["exposure"] = Next(args, ref i, a); break;
            case "--black": opts["black"] = Next(args, ref i, a); break;
            case "--white": opts["white"] = Next(args, ref i, a); break;
            case "--contrast": opts["contrast"] = Next(args, ref i, a); break;
            case "--highlights": opts["highlights"] = Next(args, ref i, a); break;
            case "--shadows": opts["shadows"] = Next(args, ref i, a); break;
            case "--saturation": opts["saturation"] = Next(args, ref i, a); break;
            case "--curve-m": opts["curve-m"] = Next(args, ref i, a); break;
            case "--curve-r": opts["curve-r"] = Next(args, ref i, a); break;
            case "--curve-g": opts["curve-g"] = Next(args, ref i, a); break;
            case "--curve-b": opts["curve-b"] = Next(args, ref i, a); break;
            case "--no-preserve-hue": flags.Add("no-preserve-hue"); break;
            case "--crop": opts["crop"] = Next(args, ref i, a); break;
            case "--rotate": opts["rotate"] = Next(args, ref i, a); break;
            case "--quarter-turns": opts["quarter-turns"] = Next(args, ref i, a); break;
            case "--flip-h": flags.Add("flip-h"); break;
            case "--flip-v": flags.Add("flip-v"); break;
            case "--heic-adaptive": flags.Add("heic-adaptive"); break;
            case "--hdr-peak-nits":
                opts["hdr-peak-nits"] = i + 1 < args.Length ? Next(args, ref i, a) : "";
                break;
            case "--no-source-exif": flags.Add("no-source-exif"); break;
            case "--quality": opts["quality"] = Next(args, ref i, a); break;
            case "--distortion": opts["distortion"] = Next(args, ref i, a); break;
            case "--vignette": opts["vignette"] = Next(args, ref i, a); break;
            case "--vignette-falloff": opts["vignette-falloff"] = Next(args, ref i, a); break;
            case "--lcc": opts["lcc"] = Next(args, ref i, a); break;
            case "--lcc-linear": flags.Add("lcc-linear"); break;
            case "--decouple-matrix": opts["decouple-matrix"] = Next(args, ref i, a); break;
            case "--decouple-mode": opts["decouple-mode"] = Next(args, ref i, a); break;
            case "--decouple-chroma-matrix": opts["decouple-chroma-matrix"] = Next(args, ref i, a); break;
            case "--decouple-chroma-amp": opts["decouple-chroma-amp"] = Next(args, ref i, a); break;
            case "--decouple-cal-r": opts["decouple-cal-r"] = Next(args, ref i, a); break;
            case "--decouple-cal-g": opts["decouple-cal-g"] = Next(args, ref i, a); break;
            case "--decouple-cal-b": opts["decouple-cal-b"] = Next(args, ref i, a); break;
            case "--print-decouple-calib": flags.Add("print-decouple-calib"); break;
            case "--fb-base-rect": opts["fb-base-rect"] = Next(args, ref i, a); break;
            case "--fb-dmax-rect": opts["fb-dmax-rect"] = Next(args, ref i, a); break;
            case "--fb-wb-rect": opts["fb-wb-rect"] = Next(args, ref i, a); break;
            case "--fb-roll": opts["fb-roll"] = Next(args, ref i, a); break;
            case "--highlight-policy": opts["highlight-policy"] = Next(args, ref i, a); break;
            case "--value-domain": opts["value-domain"] = Next(args, ref i, a); break;
            case "--lut-input": opts["lut-input"] = Next(args, ref i, a); break;
            case "--fb-roll-values": opts["fb-roll-values"] = Next(args, ref i, a); break;
            case "--fb-sprocket-threshold": opts["fb-sprocket-threshold"] = Next(args, ref i, a); break;
            case "--print-film-base-calib": flags.Add("print-film-base-calib"); break;
            case "--print-wb-calib": flags.Add("print-wb-calib"); break;
            case "--print-trc-calib": flags.Add("print-trc-calib"); break;
            case "--auto-wb": flags.Add("auto-wb"); break;
            case "--install-deep-wb": flags.Add("install-deep-wb"); break;
            case "--awb-model": opts["awb-model"] = Next(args, ref i, a); break;
            case "--print-awb": flags.Add("print-awb"); break;
            case "--dump-preinv": flags.Add("dump-preinv"); break;
            case "--wb-target": opts["wb-target"] = Next(args, ref i, a); break;
            case "--color-space": opts["color-space"] = Next(args, ref i, a); break;
            case "--cinema-branch": case "--drt": case "--print-stock": case "--lut-peak-nits":
                opts[a[2..]] = Next(args, ref i, a); break;
            case "--report-placement": case "--derive-sdr": flags.Add(a[2..]); break;
            case "--print-lut": opts["print-lut"] = Next(args, ref i, a); break;
            case "--lut-output": opts["lut-output"] = Next(args, ref i, a); break;
            case "--description": opts["description"] = Next(args, ref i, a); break;
            case "--sprocket": opts["sprocket"] = Next(args, ref i, a); break;
            case "-h": case "--help": PrintUsage(); return 0;
            default:
                Console.Error.WriteLine($"unknown argument: {a}");
                PrintUsage();
                return 2;
        }
    }

    ColorPipelineVersion version = ManagedCliPipeline.PipelineVersion;
    if (opts.TryGetValue("pipeline-version", out var pipeline))
    {
        switch (pipeline.ToLowerInvariant())
        {
            case "2": case "v2": case "managedv2": version = ColorPipelineVersion.ManagedV2; break;
            case "3": case "v3": case "div3": version = ColorPipelineVersion.DiV3; break;
            default:
                Console.Error.WriteLine($"error: --pipeline-version expects v2 or v3, got '{pipeline}'.");
                return 2;
        }
    }

    static int UsageError(string message)
    {
        Console.Error.WriteLine("error: " + message);
        return 2;
    }

    if (opts.GetValueOrDefault("value-domain") is not (null or "path-a" or "broad"))
        return UsageError("--value-domain expects path-a or broad.");
    if (opts.GetValueOrDefault("highlight-policy") is not (null or "auto" or "co-sited" or "protect"))
        return UsageError("--highlight-policy expects auto, co-sited or protect.");
    if (opts.TryGetValue("lut-input", out var inputToken) && (inputToken != "cineon-print-density" || !opts.ContainsKey("print-lut")))
        return UsageError("--lut-input cineon-print-density requires --print-lut.");
    if (opts.TryGetValue("print-stock", out var stockId))
    {
        if (stockId.EndsWith("@1", StringComparison.Ordinal)) stockId = stockId[..^2];
        if (PrintStockCatalog.Find(stockId) == null || opts.ContainsKey("print-lut") || opts.ContainsKey("lut-output"))
            return UsageError("Select one catalog --print-stock ID without LUT overrides.");
        opts["print-lut"] = stockId;
    }
    if (opts.GetValueOrDefault("cinema-branch") is not (null or "digital" or "digital-cinema" or "film-print" or "print"))
        return UsageError("--cinema-branch expects digital or film-print.");
    bool newCinema = opts.ContainsKey("cinema-branch") || opts.ContainsKey("drt") || opts.ContainsKey("print-stock")
        || opts.ContainsKey("lut-peak-nits") || flags.Contains("derive-sdr");
    if ((newCinema || flags.Contains("report-placement")) && (version != ColorPipelineVersion.DiV3 || flags.Contains("positive")))
        return UsageError("Cinema branch and placement options require a v3 negative.");
    bool print = opts.GetValueOrDefault("cinema-branch") is "film-print" or "print" ||
        !opts.ContainsKey("cinema-branch") && opts.ContainsKey("print-lut");
    if (print && opts.ContainsKey("drt") || !print && opts.ContainsKey("print-lut"))
        return UsageError("Conflicting Cinema DI branch and rendering options.");
    if (opts.GetValueOrDefault("drt") is not (null or "aces2" or "aces2_v1" or "classic" or "classic_v1"))
        return UsageError("--drt expects aces2 or classic.");
    if ((flags.Contains("derive-sdr") || opts.ContainsKey("lut-peak-nits")) &&
        (!opts.ContainsKey("print-lut") || PrintLuts.IsBuiltin(opts["print-lut"])))
        return UsageError("--derive-sdr and --lut-peak-nits require an HDR-only external --print-lut.");
    bool hasDiFlags = opts.ContainsKey("cinema-branch") || opts.ContainsKey("drt") || flags.Contains("report-placement")
        || opts.ContainsKey("print-lut") || opts.ContainsKey("print-exposure")
        || opts.ContainsKey("printer-lights") || opts.ContainsKey("print-contrast");
    bool hasDarkroomFlags = darkroomOptions.Any(opts.ContainsKey);
    var workflow = hasDarkroomFlags ? RenderWorkflowMode.Darkroom
        : hasDiFlags ? RenderWorkflowMode.CinemaDi : RenderWorkflowMode.Modern;
    if (opts.TryGetValue("workflow", out var mode))
    {
        if (!RenderWorkflowModes.TryParseCli(mode, out workflow))
            return UsageError($"--workflow expects modern, native, di, or darkroom, got '{mode}'.");
        if (workflow == RenderWorkflowMode.Modern && hasDiFlags)
            return UsageError($"--workflow {mode} does not allow DI print options. Use --workflow di.");
    }
    if (hasDarkroomFlags && workflow != RenderWorkflowMode.Darkroom)
        return UsageError("Paper and enlarger options require --workflow darkroom.");
    if (workflow == RenderWorkflowMode.Darkroom)
    {
        if (version != ColorPipelineVersion.DiV3 || flags.Contains("positive"))
            return UsageError("--workflow darkroom requires a v3 negative.");
        if (hasDiFlags || opts.ContainsKey("lut-output") || flags.Contains("include-di-grade"))
            return UsageError("--workflow darkroom excludes DI print options and --include-di-grade.");
        if (opts.ContainsKey("wb-gains") || opts.ContainsKey("exposure") || opts.ContainsKey("contrast"))
            return UsageError("--workflow darkroom excludes --wb-gains, --exposure and --contrast.");
    }
    if (workflow != RenderWorkflowMode.Modern && opts.ContainsKey("vibrance"))
        return UsageError("--vibrance requires --workflow modern.");
    bool scene = flags.Contains("dng-scene-linear");
    bool raw = flags.Contains("raw-handoff");
    bool gradeRequested = flags.Contains("include-di-grade");
    bool noGrade = flags.Contains("no-include-di-grade");
    string? outputExtension = Path.GetExtension(opts.GetValueOrDefault("output"))?.ToLowerInvariant();
    string intent = opts.GetValueOrDefault("intent", "basic").ToLowerInvariant();
    if (intent is not ("basic" or "none")) return UsageError("--intent expects basic or none.");
    if (scene && (outputExtension != ".dng" || raw || gradeRequested || noGrade || intent == "none"))
        return UsageError("--dng-scene-linear requires .dng and excludes --intent none, --raw-handoff and DI grade switches.");
    if ((scene || raw || gradeRequested || noGrade || opts.ContainsKey("print-contrast") || opts.ContainsKey("vibrance"))
        && (version != ColorPipelineVersion.DiV3 || flags.Contains("positive")))
        return UsageError("Scene-linear DNG, DI handoff options, --print-contrast and --vibrance require a v3 negative.");
    if ((gradeRequested && (noGrade || raw)) || ((gradeRequested || noGrade) && !raw && intent != "none"))
        return UsageError("Use one --include-di-grade or --no-include-di-grade switch with --intent none. --raw-handoff excludes --include-di-grade.");
    if (raw && opts.ContainsKey("intent") && intent != "none")
        return UsageError("--raw-handoff conflicts with --intent basic.");
    if ((raw || intent == "none") && version == ColorPipelineVersion.DiV3 && !flags.Contains("positive")
        && outputExtension is not (".tif" or ".tiff"))
        return UsageError("--raw-handoff or --intent none produces DI Cineon printing density log and requires .tif or .tiff.");

    static bool TryFinite(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    var darkroom = new DarkroomModeSettings();
    if (workflow == RenderWorkflowMode.Darkroom)
    {
        if (opts.TryGetValue("paper", out var paper))
        {
            string? id = DarkroomPaperCatalog.FindPaperId(paper);
            if (id is null) return UsageError($"Unknown --paper '{paper}'.");
            darkroom.PaperStock = id;
        }
        double Number(string key, double fallback, double min, double max)
        {
            if (!opts.TryGetValue(key, out var text)) return fallback;
            if (!TryFinite(text, out double number) || number < min || number > max)
                throw new ArgumentException($"--{key} requires a finite number in [{min}, {max}].");
            return number;
        }
        darkroom.BlackPointMode = opts.GetValueOrDefault("paper-black") switch
        {
            null or "proof" or "paper-proof" => DarkroomBlackPointMode.PaperProof,
            "balanced" or "display-balanced" => DarkroomBlackPointMode.DisplayBalanced,
            _ => throw new ArgumentException("--paper-black expects proof or balanced.")
        };
        darkroom.PrePaperContrast = Number("pre-paper-contrast", 1, .5, 3);
        if ((opts.ContainsKey("meter-grey") || opts.ContainsKey("meter-shadow") || opts.ContainsKey("fit-paper")
            || opts.ContainsKey("shadow-density-fraction")) && !(opts.ContainsKey("meter-grey") && opts.ContainsKey("meter-shadow")))
            return UsageError("Supply both --meter-grey and --meter-shadow rectangles.");
        darkroom.PaperSurfaceMatte = Number("paper-matte", 0, 0, 1);
        darkroom.PaperGrade = Number("paper-grade", 2, -1, 5);
        darkroom.PaperPreflash = Number("paper-preflash", 0, 0, .1);
        double stops = 0;
        if (opts.TryGetValue("enlarger-exposure", out var timer) && !TryFinite(timer, out stops))
            return UsageError("--enlarger-exposure requires a finite number of stops.");
        double yellow = 0, magenta = 0, cyan = 0;
        if (opts.TryGetValue("enlarger-ymc", out var filters))
        {
            var parts = filters.Split(',');
            if (parts.Length != 3 || !TryFinite(parts[0], out yellow) || !TryFinite(parts[1], out magenta)
                || !TryFinite(parts[2], out cyan))
                return UsageError("--enlarger-ymc requires three finite CC values (y,m,c).");
        }
        darkroom.EnlargerLogExposure = DarkroomEnlargerMath.FromSubtractiveYmc(stops, yellow, magenta, cyan);
        if (opts.TryGetValue("bw-toning", out var toning))
        {
            darkroom.BwToning = toning.ToLowerInvariant();
            if (darkroom.BwToning is not ("neutral" or "warm" or "selenium"))
                return UsageError("--bw-toning requires neutral, warm or selenium.");
        }
    }

    double printContrast = 0, vibrance = 0;
    if (opts.TryGetValue("print-contrast", out var contrastValue)
        && (!TryFinite(contrastValue, out printContrast) || printContrast is < -1 or > 1))
        return UsageError("--print-contrast requires a finite number in [-1, 1].");
    if (opts.TryGetValue("vibrance", out var vibranceValue)
        && (!TryFinite(vibranceValue, out vibrance) || vibrance is < -1 or > 1))
        return UsageError("--vibrance requires a finite number in [-1, 1].");

    double printExposure = 0;
    if (opts.TryGetValue("print-exposure", out var ev) && !TryFinite(ev, out printExposure))
    {
        Console.Error.WriteLine("error: --print-exposure requires a finite number of stops.");
        return 2;
    }
    var printerLights = new double[3];
    if (opts.TryGetValue("printer-lights", out var lights))
    {
        string[] rgb = lights.Split(',');
        if (rgb.Length != 3 || !TryFinite(rgb[0], out printerLights[0])
            || !TryFinite(rgb[1], out printerLights[1]) || !TryFinite(rgb[2], out printerLights[2]))
        {
            Console.Error.WriteLine("error: --printer-lights requires three comma-separated finite numbers (r,g,b).");
            return 2;
        }
    }

    double peakNits = 0;
    if (opts.TryGetValue("hdr-peak-nits", out var peak))
    {
        try { peakNits = ParseD(peak); }
        catch (FormatException) { peakNits = double.NaN; }
        if (!double.IsFinite(peakNits) || peakNits < 0)
        {
            Console.Error.WriteLine("error: --hdr-peak-nits requires a finite number greater than or equal to zero.");
            return 2;
        }
    }

    if (flags.Contains("install-deep-wb"))
    {
        Console.WriteLine("Deep-WB by Mahmoud Afifi et al., CVPR 2020; CC BY-NC-SA 4.0 (non-commercial).\nhttps://creativecommons.org/licenses/by-nc-sa/4.0/");
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += cancel;
        try
        {
            OpenRevelare.DeepWb.Onnx.DeepWbModel.InstallAsync(cancellationToken: cancellation.Token).GetAwaiter().GetResult();
            Console.WriteLine("Installed: " + OpenRevelare.DeepWb.Onnx.DeepWbModel.InstalledPath);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine("Deep-WB installation failed: " + ex.Message); return 1; }
        finally { Console.CancelKeyPress -= cancel; }
    }

    if (!opts.ContainsKey("input") || !opts.ContainsKey("output"))
    {
        Console.Error.WriteLine("error: --input and --output are required");
        PrintUsage();
        return 2;
    }

    TiffInputAssumption tiffInputAssumption;
    try
    {
        tiffInputAssumption = TiffInputAssumptionPolicy.FromExplicitChoice(
            flags.Contains("input-linear"),
            flags.Contains("input-srgb"));
    }
    catch (ArgumentException ex)
    {
        Console.Error.WriteLine("error: " + ex.Message);
        return 2;
    }

    var cal = new FrameParams
    {
        Monochrome = flags.Contains("monochrome"),
        IsPositiveFilm = flags.Contains("positive"),
        RenderWorkflow = version == ColorPipelineVersion.DiV3 && !flags.Contains("positive")
            ? workflow : RenderWorkflowMode.Modern,
        PrintExposureEv = printExposure,
        DarkroomSettings = darkroom,
        PrinterLights = printerLights,
        PrintContrast = printContrast,
        Vibrance = vibrance,
        HdrPeakNits = peakNits
    };
    if (workflow == RenderWorkflowMode.CinemaDi && version == ColorPipelineVersion.DiV3)
    {
        cal.CinemaDiSettings.DigitalDrt = !newCinema || opts.GetValueOrDefault("drt") is "classic" or "classic_v1"
            ? DigitalCinemaDrt.ClassicV1 : DigitalCinemaDrt.Aces2V1;
        if (print && newCinema) cal.CinemaDiSettings.SwitchBranch(CinemaDiRenderBranch.FilmPrint);
    }
    if (workflow == RenderWorkflowMode.Darkroom && peakNits > 203 &&
        darkroomOptions.Skip(7).Any(opts.ContainsKey)) return UsageError("Paper requires SDR. Remove --hdr-peak-nits.");
    if (opts.TryGetValue("t-base", out var tb)) cal.TBase = ParseTriple(tb);
    // --grade / --pivot / --d-max / --scan-exposure-ev are accepted and ignored. The inversion
    // is two endpoints and a constant output range now, so none of them names a parameter that
    // still exists; kept as no-ops so existing parity scripts still run. --d-max in particular
    // was the output range, which is FrameParams.OutputRange and no longer per-roll.
    opts.Remove("grade"); opts.Remove("pivot");
    opts.Remove("d-max"); opts.Remove("scan-exposure-ev");
    if (opts.TryGetValue("d-max-per-channel", out var dmc)) cal.DMaxPerChannel = ParseTriple(dmc);
    if (opts.TryGetValue("d-min-per-channel", out var dmn)) cal.DMinPerChannel = ParseTriple(dmn);
    if (opts.TryGetValue("wb-gains", out var wg)) cal.WbGains = ParseTriple(wg);
    if (opts.TryGetValue("exposure", out var exv)) cal.ExposureEv = ParseD(exv);
    if (opts.TryGetValue("black", out var bk)) cal.BlackPoint = ParseD(bk);
    if (opts.TryGetValue("white", out var wt)) cal.WhitePoint = ParseD(wt);
    if (opts.TryGetValue("contrast", out var ct)) cal.Contrast = ParseD(ct);
    if (opts.TryGetValue("highlights", out var hl)) cal.Highlights = ParseD(hl);
    if (opts.TryGetValue("shadows", out var sd)) cal.Shadows = ParseD(sd);
    if (opts.TryGetValue("saturation", out var sat)) cal.Saturation = ParseD(sat);
    if (opts.TryGetValue("curve-m", out var cm2)) cal.CurvePointsM = ParseCurve(cm2);
    if (opts.TryGetValue("curve-r", out var cr2)) cal.CurvePointsR = ParseCurve(cr2);
    if (opts.TryGetValue("curve-g", out var cg2)) cal.CurvePointsG = ParseCurve(cg2);
    if (opts.TryGetValue("curve-b", out var cb2)) cal.CurvePointsB = ParseCurve(cb2);
    if (flags.Contains("no-preserve-hue")) cal.CurvePreserveHue = false;
    if (opts.TryGetValue("crop", out var cp))
    {
        var q = ParseTriple4(cp);
        cal.CropRect = (q[0], q[1], q[2], q[3]);
    }
    if (opts.TryGetValue("rotate", out var rot)) cal.Rotation = ParseD(rot);
    if (opts.TryGetValue("quarter-turns", out var qt)) cal.QuarterTurns = int.Parse(qt);
    if (flags.Contains("flip-h")) cal.FlipH = true;
    if (flags.Contains("flip-v")) cal.FlipV = true;
    if (opts.TryGetValue("distortion", out var dk)) cal.DistortionK1 = ParseD(dk);
    if (opts.TryGetValue("vignette", out var vg)) cal.VignetteAmount = ParseD(vg);
    if (opts.TryGetValue("vignette-falloff", out var vf)) cal.VignetteFalloff = ParseD(vf);
    if (opts.TryGetValue("decouple-matrix", out var dcm)) cal.DecoupleMatrix = ParseMatrix3(dcm);
    if (opts.TryGetValue("decouple-mode", out var dcmode))
        cal.DecoupleMode = dcmode.Equals("density", StringComparison.OrdinalIgnoreCase)
            ? DecoupleMode.Density : DecoupleMode.Linear;
    if (opts.TryGetValue("decouple-chroma-matrix", out var dccm)) cal.DecoupleChromaMatrix = ParseMatrix3(dccm);
    if (opts.TryGetValue("decouple-chroma-amp", out var dca)) cal.DecoupleChromaAmp = ParseTriple(dca);
    if (opts.TryGetValue("sprocket", out var sp))
    {
        cal.SprocketEnabled = true;
        cal.SprocketThreshold = ParseD(sp);
    }
    cal.OutputIntent = raw || intent == "none"
        ? OutputIntent.None
        : OutputIntent.Basic;

    // --color-space is a RENDER parameter now, not a post-conversion: it names the Cineon step-4
    // target, so it must be set before the typed render runs — Stage 2 executes inside that space.
    if (opts.TryGetValue("color-space", out var csName))
    {
        if (!ColorSpaces.All.TryGetValue(csName, out var target))
        {
            Console.Error.WriteLine($"unknown --color-space '{csName}'. known: "
                + string.Join(", ", ColorSpaces.All.Keys));
            return 2;
        }
        if (!OutputRender.IsDisplayReferred(target))
        {
            Console.Error.WriteLine($"--color-space '{csName}' is scene-referred; it is the "
                + "working space, not an output space.");
            return 2;
        }
        cal.OutputSpace = target.Name;
    }

    // --print-lut names a print-film cube applied between the inversion and the output space.
    // Validated here rather than left to the render path, which deliberately degrades a bad LUT
    // to pass-through: silently exporting an un-emulated file would be the wrong answer for a
    // batch run that asked for one.
    if (!scene && cal.OutputIntent != OutputIntent.None && opts.TryGetValue("print-lut", out var lutPath))
    {
        try
        {
            var stock = PrintStockCatalog.Find(lutPath);
            CubeLut lut = stock != null && cal.ResolvedOutputTarget.IsExtended
                ? PrintStockCatalog.Load(stock.Hdr) : PrintLuts.Validate(lutPath);
            cal.PrintLut = lutPath;
            // The contract (D-033): --lut-output declares what the cube emits, the way a Resolve
            // user puts a colour space transform after it (the input is always Cineon). Omitted,
            // the cube's own header decides; a cube that declares no output anywhere is refused by
            // the render, so say so here where the operator can act on it.
            if (opts.TryGetValue("lut-output", out var lutOut))
            {
                if (!Enum.TryParse(lutOut, ignoreCase: true, out LutOutputEncoding parsedOut)
                    || !Enum.IsDefined(parsedOut) || parsedOut == LutOutputEncoding.Unknown
                    || !parsedOut.ToString().Equals(lutOut, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException($"--lut-output: unknown encoding '{lutOut}' (Rec709, DciP3, Srgb, Rec2020Pq).");
                cal.PrintLutOutput = parsedOut.ToString();
            }
            LutContract contract = cal.LutContractFor(lut, version);
            if (version == ColorPipelineVersion.DiV3 && !PrintLuts.IsBuiltin(lutPath))
            {
                cal.CinemaDiSettings.ExternalContract = PrintLuts.ConfirmImport(lut, opts.ContainsKey("lut-input"), contract.Output)
                    with { DeriveSdr = flags.Contains("derive-sdr"), MasterPeakNits = ParseD(opts.GetValueOrDefault("lut-peak-nits","1000")) };
                // Legacy CLI PQ imports keep the original analytic companion and carrier bound.
                if (!newCinema && contract.IsExtendedOutput) cal.CinemaDiSettings.ExternalContract = null;
                cal.PrintLutOutput = contract.Output.ToString();
                if (!contract.IsExtendedOutput && (flags.Contains("derive-sdr") || opts.ContainsKey("lut-peak-nits")))
                    throw new ArgumentException("Only PQ imports accept --derive-sdr or --lut-peak-nits.");
                cal.CinemaDiSettings.ExternalContract?.Verify(lut, lutPath, cal.PrintLutOutput);
            }
            // Say WHERE each half came from, not just what it is: "assumed" is the one case a
            // batch operator can act on, by checking the cube before trusting a few hundred
            // exports to it.
            string inSource = lut.HasDeclaredInput ? "header" : opts.ContainsKey("lut-input") ? "--lut-input" : "assumed";
            string outSource = opts.ContainsKey("lut-output") ? "--lut-output" : "header";
            Console.WriteLine(
                $"print LUT: {lut.Title} ({lut.Size}^3, {contract.Input} in [{inSource}, {contract.InputSpace}] -> {contract.Output} out [{outSource}])");
            if (!contract.AppliesTo(cal.ResolvedOutputTarget) && !flags.Contains("derive-sdr"))
                Console.Error.WriteLine("warning: HDR-only LUT does not participate in SDR output.");
            if (inSource == "assumed")
                Console.Error.WriteLine(contract.InputSpace == LutInputSpace.PrintingDensity
                    ? "warning: external LUT does not declare input encoding; assuming Cineon printing density"
                    : "warning: external LUT does not declare input encoding; assuming legacy Rec.709 Cineon");
            if (contract.Output == LutOutputEncoding.Unknown)
                throw new ArgumentException("the cube's header declares no output colour space; pass --lut-output (Rec709, DciP3, Srgb, Rec2020Pq).");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"--print-lut: {ex.Message}");
            return 2;
        }
    }

    try { cal.Validate(); }
    catch (ArgumentException ex) { return UsageError(ex.Message); }

    try
    {

        if (opts.TryGetValue("lcc", out var lccPath))
        {
            // A RAW flat is camera-native RGB, while a TIFF flat may already have a camera
            // matrix / ICC transform baked in.  A per-channel divide is meaningful only when
            // both operands describe the same channels, so fail closed just like the GUI.
            bool inputIsRaw = RawDecode.IsRawExtension(opts["input"]);
            bool lccIsRaw = RawDecode.IsRawExtension(lccPath);
            if (inputIsRaw != lccIsRaw)
                throw new ArgumentException(inputIsRaw
                    ? "--lcc: a RAW input requires a RAW flat-field reference; a TIFF flat may already be colour transformed."
                    : "--lcc: a TIFF input requires a TIFF flat-field reference; a RAW flat is still camera-native RGB.");
            cal.LccFlatField = Lcc.LoadFlatField(lccPath, flags.Contains("lcc-linear"));
        }

        // Path-A decouple calibration diagnostic: compute M_linear / M_density /
        // chroma_amp / chroma_matrix from R/G/B cal frames (+ content = -i) and print.
        if (flags.Contains("print-decouple-calib"))
        {
            ImageBuffer calR = LoadDiagnosticLinear(opts["decouple-cal-r"]);
            ImageBuffer calG = LoadDiagnosticLinear(opts["decouple-cal-g"]);
            ImageBuffer calB = LoadDiagnosticLinear(opts["decouple-cal-b"]);
            ImageBuffer content = LoadDiagnosticLinear(opts["input"]);

            // The production pipeline is LCC -> Path A.  These diagnostics are often used to
            // generate the matrix that will later be installed in that pipeline, so measuring
            // uncorrected frames here would calibrate a different optical domain.  Applying the
            // same smooth field to all four buffers also makes both matrix alternatives and the
            // content-derived chroma compensation obey the same ordering.
            if (cal.LccFlatField is not null)
            {
                Lcc.Apply(calR.Data, calR.Width, calR.Height, cal.LccFlatField);
                Lcc.Apply(calG.Data, calG.Width, calG.Height, cal.LccFlatField);
                Lcc.Apply(calB.Data, calB.Width, calB.Height, cal.LccFlatField);
                Lcc.Apply(content.Data, content.Width, content.Height, cal.LccFlatField);
            }

            double[,] mLin = DecoupleCalibration.ComputeDecoupleMatrix(calR, calG, calB);
            double[,] mDen = DecoupleCalibration.ComputeDensityMatrix(calR, calG, calB);

            ImageBuffer post = DecoupleCalibration.ApplyMatrixClip(content, mLin);
            double[] amp = DecoupleCalibration.ChromaAmplificationPerChannel(content, post);
            double[,] cMat = DecoupleCalibration.ChromaAxisCompensationMatrix(content, post);

            Console.WriteLine("M_linear " + Fmt9(mLin));
            Console.WriteLine("M_density " + Fmt9(mDen));
            Console.WriteLine("chroma_amp " + string.Join(",", amp.Select(x => x.ToString("R", CultureInfo.InvariantCulture))));
            Console.WriteLine("chroma_matrix " + Fmt9(cMat));

            var pd = DecoupleCalibration.ComputeDecoupleParams(mDen, content);
            Console.WriteLine("params_density " + Fmt3(new[] { pd.Alpha, pd.ChromaAmp }));
            var pl = DecoupleCalibration.ComputeDecoupleParamsLinear(mLin, content);
            Console.WriteLine("params_linear " + Fmt3(new[] { pl.Alpha, pl.ChromaAmp }));
            Console.WriteLine("params_linear_amp " + Fmt3(pl.AmpPerChannel));

            // Content-based R/G/B assignment: argmax over each file's centre-ROI mean.
            // Fed the cal frames in R,G,B order, so a correct identify returns 0,1,2.
            var (ir, ig, ib) = DecoupleCalibration.IdentifyRgbIndices(
                new[] { DecoupleCalibration.RoiMean(calR), DecoupleCalibration.RoiMean(calG),
                        DecoupleCalibration.RoiMean(calB) });
            Console.WriteLine("identify_rgb " + Fmt3(new double[] { ir, ig, ib }));
            return 0;
        }

        // Transfer-function diagnostic. Probes the TRCs on an exact ramp rather than
        // through an exported file: AdobeRGB's power curve is so steep near 0 that ONE
        // linear 16-bit LSB is ~137 encoded levels, so a file-level comparison drowns the
        // TRC in the input's own quantisation and can prove nothing.
        if (flags.Contains("print-trc-calib"))
        {
            const int N = 4096;
            var probe = new float[N];
            for (int k = 0; k < N; k++) probe[k] = k / (N - 1.0f);

            var adobe = (float[])probe.Clone();
            Srgb.ApplyAdobeRgbInPlace(adobe);
            var srgbEnc = (float[])probe.Clone();
            Srgb.ApplyForwardInPlace(srgbEnc);
            var linear = (float[])probe.Clone();
            Srgb.ApplyInverseInPlace(linear);

            Console.WriteLine("trc_adobe " + string.Join(",", adobe.Select(x => x.ToString("R", CultureInfo.InvariantCulture))));
            Console.WriteLine("trc_srgb " + string.Join(",", srgbEnc.Select(x => x.ToString("R", CultureInfo.InvariantCulture))));
            Console.WriteLine("trc_srgb_inv " + string.Join(",", linear.Select(x => x.ToString("R", CultureInfo.InvariantCulture))));
            return 0;
        }

        // Deep-WB (ONNX) diagnostic: run the REAL net through the same iterative affine
        // solve the stub is parity-tested against. Not bit-comparable with Python (the net
        // depends on the onnxruntime build and the pre-resize on PIL vs ImageSharp); the
        // bar is that the converged wb_high lands in the same ballpark — see ref_awb.py.
        if (flags.Contains("print-awb"))
        {
            ImageBuffer srgb = LoadAwbInput(opts["input"], version);
            using var onnx = new OpenRevelare.DeepWb.Onnx.OnnxDeepWbCorrector(
                opts.TryGetValue("awb-model", out var mp) ? mp : null);

            var (inp, outp) = onnx.CorrectOnce(srgb);
            Console.WriteLine("resized " + Fmt3(new double[] { inp.Width, inp.Height }));
            Console.WriteLine("net_in_mean " + Fmt3(MeanPixels(inp)));
            Console.WriteLine("net_out_mean " + Fmt3(MeanPixels(outp)));

            var g = onnx.AutoWbGains(srgb);
            Console.WriteLine("auto_gains " + Fmt3(g.Gains));
            Console.WriteLine("auto_converged " + Fmt1(g.Converged ? 1 : 0));

            var ai = WhiteBalance.AutoWbAffineIterative(srgb, onnx, 1.0, 0.0, FrameParams.OutputRange);
            Console.WriteLine("affine_iter_high " + Fmt3(ai.WbHigh));
            Console.WriteLine("affine_iter_offset " + Fmt3(ai.WbOffset));
            Console.WriteLine("affine_iter_flags " + Fmt3(new double[] { ai.Converged ? 1 : 0, ReasonCode(ai.Reason) }));
            return 0;
        }

        // white_balance.py diagnostic: the runtime-independent half — density round-trip,
        // affine solve, and the full iterative loop driven by GreyWorldCorrector (the same
        // deterministic stub tools/parity/ref_wb.py monkeypatches in, so the loop's
        // composition / gm-normalisation / plateau logic is verifiable without ONNX).
        if (flags.Contains("print-wb-calib"))
        {
            ImageBuffer inSrgb = LoadDiagnosticLinear(opts["input"]);
            ImageBuffer targetSrgb = LoadDiagnosticLinear(opts["wb-target"]);
            double grade = 1.0, pivot = 0.0, dMax = FrameParams.OutputRange;
            double cgrade = grade;   // the retired chroma split; kept neutral for the harness
            double[] ccs = cal.ChromaChannelScale;

            double[][] dSimple = WhiteBalance.SrgbToPreStep4Density(inSrgb, grade, pivot, dMax);
            double[][] dChroma = WhiteBalance.SrgbToPreStep4Density(inSrgb, grade, pivot, dMax, cgrade, ccs);
            Console.WriteLine("d_simple_mean " + Fmt3(MeanRows(dSimple)));
            Console.WriteLine("d_chroma_mean " + Fmt3(MeanRows(dChroma)));

            // Round-trip both paths back to sRGB: exercises PreStep4DensityToSrgb.
            ImageBuffer rtS = WhiteBalance.PreStep4DensityToSrgb(dSimple, inSrgb.Width, inSrgb.Height, grade, pivot, dMax);
            ImageBuffer rtC = WhiteBalance.PreStep4DensityToSrgb(dChroma, inSrgb.Width, inSrgb.Height, grade, pivot, dMax, cgrade, ccs);
            Console.WriteLine("roundtrip_simple_mean " + Fmt3(MeanPixels(rtS)));
            Console.WriteLine("roundtrip_chroma_mean " + Fmt3(MeanPixels(rtC)));

            var s1 = WhiteBalance.SolveWbAffineFromPositive(inSrgb, targetSrgb, grade, pivot, dMax);
            Console.WriteLine("affine_high " + Fmt3(s1.WbHigh));
            Console.WriteLine("affine_offset " + Fmt3(s1.WbOffset));
            Console.WriteLine("affine_ok " + Fmt1(s1.Ok ? 1 : 0));

            var s2 = WhiteBalance.SolveWbAffineFromPositive(inSrgb, targetSrgb, grade, pivot, dMax, cgrade, ccs);
            Console.WriteLine("affine_chroma_high " + Fmt3(s2.WbHigh));
            Console.WriteLine("affine_chroma_offset " + Fmt3(s2.WbOffset));
            Console.WriteLine("affine_chroma_ok " + Fmt1(s2.Ok ? 1 : 0));

            var corrector = new GreyWorldCorrector();
            var it1 = WhiteBalance.AutoWbAffineIterative(inSrgb, corrector, grade, pivot, dMax);
            Console.WriteLine("iter_high " + Fmt3(it1.WbHigh));
            Console.WriteLine("iter_offset " + Fmt3(it1.WbOffset));
            Console.WriteLine("iter_flags " + Fmt3(new double[] { it1.Converged ? 1 : 0, ReasonCode(it1.Reason) }));

            var it2 = WhiteBalance.AutoWbAffineIterative(inSrgb, corrector, grade, pivot, dMax,
                                                         wbOffsetEnabled: true);
            Console.WriteLine("iter_off_high " + Fmt3(it2.WbHigh));
            Console.WriteLine("iter_off_offset " + Fmt3(it2.WbOffset));
            Console.WriteLine("iter_off_flags " + Fmt3(new double[] { it2.Converged ? 1 : 0, ReasonCode(it2.Reason) }));

            Console.WriteLine("gains_mean " + Fmt3(MeanPixels(WhiteBalance.ApplyWbGains(inSrgb, new[] { 1.1, 0.95, 1.3 }))));
            return 0;
        }

        // film_base.py diagnostic: sample T_base / D_max / wb_offset / wb_high from
        // rects on -i, and optionally T_base across a roll. Sampling order below is
        // the mandated one (offset before high) — see FilmBase's class remarks.
        if (flags.Contains("print-film-base-calib"))
        {
            ImageBuffer content = LoadDiagnosticLinear(opts["input"]);
            ImageBuffer measuredContent = content;
            if (flags.Contains("monochrome"))
            {
                measuredContent = new ImageBuffer(
                    content.Width, content.Height, (float[])content.Data.Clone())
                    .InheritSourceFrom(content);
                OpenRevelare.Core.Monochrome.FoldInPlace(measuredContent.Data);
            }
            double[]? tBase = null;

            if (opts.TryGetValue("fb-base-rect", out var br))
            {
                tBase = FilmBase.SampleTBase(measuredContent, ParseRect(br));
                Console.WriteLine("t_base " + Fmt3(tBase));
            }
            if (opts.TryGetValue("fb-roll", out var roll))
            {
                var frames = roll.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(LoadDiagnosticLinear).ToList();
                bool pathAValues = false;
                List<ImageBuffer>? vals = null;
                if (opts.TryGetValue("fb-roll-values", out var rv))
                {
                    pathAValues = true;
                    vals = rv.Split(';', StringSplitOptions.RemoveEmptyEntries)
                        .Select(LoadDiagnosticLinear).ToList();
                }
                if (flags.Contains("monochrome"))
                {
                    // Match the GUI's two-buffer contract: board/dark masks stay in the raw
                    // input domain, while measured values are folded to the single silver-image
                    // signal after any caller-supplied linear optical / Path-A correction.
                    IReadOnlyList<ImageBuffer> sources = vals ?? frames;
                    vals = sources.Select(source =>
                    {
                        var folded = new ImageBuffer(
                            source.Width, source.Height, (float[])source.Data.Clone())
                            .InheritSourceFrom(source);
                        OpenRevelare.Core.Monochrome.FoldInPlace(folded.Data);
                        return folded;
                    }).ToList();
                }
                if (frames.Count == 0 || vals is { Count: 0 })
                {
                    Console.Error.WriteLine("fb-roll requires at least one decodable frame");
                    return 2;
                }
                if (vals != null && (vals.Count != frames.Count || vals.Where((v, i) =>
                    v.Width != frames[i].Width || v.Height != frames[i].Height).Any()))
                    return UsageError("--fb-roll-values must match --fb-roll frame count and dimensions.");
                double? thr = opts.TryGetValue("fb-sprocket-threshold", out var ft) ? ParseD(ft) : null;
                // ⚠ Both t_base_roll lines are NO LONGER a Python parity check: the per-frame
                // pick is now co-sited (one physical patch supplies all three channels), which
                // the reference's three independent per-channel percentiles are not. Treat them
                // as regression baselines against a previous OpenRevelare build instead — the
                // reasoning is on FilmBase.EstimateTBaseFromRoll.
                FilmBaseEstimate baseEstimate =
                    FilmBase.EstimateTBaseFromRollDetailed(
                        frames, thr, vals, allowNeutralCarrier: flags.Contains("monochrome") || flags.Contains("positive"));
                Console.WriteLine("t_base_roll " + Fmt3(baseEstimate.TBase));
                Console.WriteLine("t_base_roll_evidence " + FormatEvidence(baseEstimate.Evidence));
                Console.WriteLine("t_base_roll_confidence " + Fmt1(baseEstimate.Confidence));
                Console.WriteLine($"t_base_roll_support {baseEstimate.SupportingFrames}/{baseEstimate.TotalFrames}");
                Console.WriteLine("t_base_roll_log_dispersion " + Fmt1(baseEstimate.LogDispersion));
                Console.WriteLine("t_base_roll_quantization_risk " + Bool01(baseEstimate.QuantizationRisk));

                // D_max is unavailable in an unattended scan.  Report the scene-derived proxy
                // explicitly instead of letting a bare triple masquerade as a physical endpoint.
                // Values stay in the post-decouple domain while luma masks remain co-sited in the
                // original frames, matching automatic roll analysis in the GUI.
                IReadOnlyList<ImageBuffer> endpointValues = vals ?? frames;
                var domain = opts.GetValueOrDefault("value-domain", pathAValues ? "path-a" : "broad") == "path-a"
                    ? CaptureValueDomain.DecoupledPathA : CaptureValueDomain.BroadSpectrum;
                HighlightEndpointPolicyMode? policy = opts.GetValueOrDefault("highlight-policy") switch
                {
                    "co-sited" => HighlightEndpointPolicyMode.CoSitedOnly,
                    "protect" => HighlightEndpointPolicyMode.ProtectIndependent,
                    _ => null,
                };
                bool protect = HighlightEndpointPolicy.Resolve(domain, flags.Contains("positive"), policy);
                Console.WriteLine($"highlight_policy {domain} {(protect ? "protect" : "co-sited")}");
                HighlightEndpointEstimate? highlight =
                    FilmBase.DetectDMaxPerChannelResolvingBorderInset(
                        endpointValues, baseEstimate.TBase, masks: frames,
                        sprocketThreshold: thr,
                        protectIndependentChannelExtrema: protect, positiveFilm: flags.Contains("positive"));
                if (highlight is not null)
                {
                    Console.WriteLine("highlight_proxy_endpoint " + Fmt3(highlight.Density));
                    Console.WriteLine("highlight_proxy_confidence " + Fmt1(highlight.Confidence));
                    Console.WriteLine($"highlight_proxy_candidates {highlight.CandidateFrames}/{highlight.TotalFrames}");
                    Console.WriteLine("highlight_proxy_effective_frames " + Fmt1(highlight.EffectiveFrames));
                    Console.WriteLine("highlight_proxy_representative_frame " + Fmt1(highlight.RepresentativeFrame));
                    Console.WriteLine("highlight_proxy_log_chroma_dispersion " + Fmt1(highlight.LogChromaDispersion));
                    Console.WriteLine("highlight_proxy_headroom_percentile " + Fmt1(highlight.HeadroomPercentile));
                    Console.WriteLine("highlight_proxy_clipping_risk " + Bool01(highlight.ClippingRisk));
                    Console.WriteLine("highlight_proxy_quantization_risk " + Bool01(highlight.QuantizationRisk));
                }
                else
                {
                    Console.WriteLine("highlight_proxy_unavailable 1");
                }
                // No threshold → the pure-brightness branch (p99.99). Keep the same value
                // domain as the evidence-aware result; only the mask decision changes.
                Console.WriteLine("t_base_roll_nomask " + Fmt3(
                    FilmBase.EstimateTBaseFromRoll(frames, valueImages: vals)));

                // Per-frame histogram estimators (sprocket.py), then [FB-AUTO] auto-WB.
                Console.WriteLine("sprocket_threshold " +
                    Fmt3(frames.Select(Sprocket.EstimateSprocketThreshold).ToArray()));
                Console.WriteLine("dark_valley " +
                    Fmt3(frames.Select(Sprocket.EstimateDarkValley).ToArray()));
                Console.WriteLine("board_level " +
                    Fmt3(frames.Select(f2 => Sprocket.MeasureBoardAndFilmbase(f2).BoardLevel).ToArray()));
                Console.WriteLine("filmbase_hi " +
                    Fmt3(frames.Select(f2 => Sprocket.MeasureBoardAndFilmbase(f2).FilmbaseHighlight).ToArray()));
                Console.WriteLine("brightest_frame " + Fmt1(Sprocket.BrightestFilmbaseFrame(frames)));

                if (tBase != null)
                {
                    Console.WriteLine("auto_wb_high " +
                        Fmt3(FilmBase.AutoWbHighFromRoll(frames, tBase, thr, vals)));
                    Console.WriteLine("auto_wb_high_nomask " +
                        Fmt3(FilmBase.AutoWbHighFromRoll(
                            frames, tBase, sprocketThreshold: null, valueImages: vals)));
                }
            }
            if (tBase != null)
            {
                double[] tbase = tBase;
                var tNorm = new ImageBuffer(measuredContent.Width, measuredContent.Height);
                for (int p = 0; p < measuredContent.PixelCount; p++)
                    for (int c = 0; c < 3; c++)
                        tNorm.Data[p * 3 + c] = (float)(measuredContent.Data[p * 3 + c] / Math.Max(tbase[c], 1e-10));
                Console.WriteLine("d_max_detect " + Fmt1(FilmBase.DetectDMax(tNorm)));

                if (opts.TryGetValue("fb-dmax-rect", out var dr))
                    Console.WriteLine("d_max_rect " + Fmt1(FilmBase.SampleDMaxFromRect(measuredContent, ParseRect(dr), tbase)));
                if (opts.TryGetValue("fb-wb-rect", out var wr))
                {
                    var rect = ParseRect(wr);
                    // Both ends of the rect, each as three absolute densities. The old
                    // wb_high_solo key is gone with the solve it exercised: wb_high was a
                    // multiplier solved AGAINST wb_offset, so it needed a second offset-free
                    // call to cover the unpaired branch. Two independent measurements have no
                    // such branch — sampling either end alone gives the same numbers.
                    Console.WriteLine("wb_offset " + Fmt3(FilmBase.SampleWbOffsetFromRect(measuredContent, rect, tbase)));
                    Console.WriteLine("wb_high " + Fmt3(FilmBase.SampleWbHighFromRect(measuredContent, rect, tbase)));
                }
            }
            return 0;
        }

        // Dump the pre-inversion chain only (distortion -> lcc -> vignette), so a
        // pre-inversion operator can be compared in the LINEAR domain. The inversion
        // amplifies sub-LSB pre-inversion differences to 13-40 LSB in the highlights, so a
        // full-chain max says NOTHING about whether such an operator is correct — the
        // isolated linear-domain diff is the only real verdict (HANDOFF §4). Kept as a
        // permanent flag rather than the throwaway branch §4 suggests: it has been needed
        // twice now (B batch, then distortion), and re-adding it each time invites getting
        // the stage order subtly wrong.
        if (flags.Contains("dump-preinv"))
        {
            if (tiffInputAssumption == TiffInputAssumption.Linear)
                throw new ArgumentException(
                    "--input-linear cannot be combined with --dump-preinv; this diagnostic preserves the frozen legacy TIFF decoder. Use the normal managed route for an explicit linear admission.");
            ImageBuffer pre = RasterInput.LoadLinear(opts["input"], flags.Contains("input-srgb"));
            if (cal.DistortionK1 != 0.0) pre = LensCorrections.ApplyDistortion(pre, cal.DistortionK1);
            if (cal.LccFlatField is not null) Lcc.Apply(pre.Data, pre.Width, pre.Height, cal.LccFlatField);
            if (cal.VignetteAmount != 0.0)
                LensCorrections.ApplyVignette(pre.Data, pre.Width, pre.Height, cal.VignetteAmount, cal.VignetteFalloff);
            TiffIO.ExportTiff16(pre, opts["output"], TiffIO.CompressionMode.None);
            Console.WriteLine($"wrote pre-inversion dump {opts["output"]}");
            return 0;
        }

        // Decode-only is an explicit diagnostic dump, not a rendered/exported image. Preserve the
        // frozen camera-native / legacy TIFF numbers and deliberately do not attach an ICC profile.
        if (flags.Contains("decode-only"))
        {
            if (tiffInputAssumption == TiffInputAssumption.Linear)
                throw new ArgumentException(
                    "--input-linear cannot be combined with --decode-only; this diagnostic preserves the frozen legacy TIFF decoder. Use the normal managed route for an explicit linear admission.");
            var decodeTimer = Stopwatch.StartNew();
            bool rawDiagnostic = RawDecode.IsRawExtension(opts["input"]);
            ImageBuffer decoded = LoadDiagnosticInput(
                opts["input"], flags.Contains("input-srgb"));
            Console.WriteLine($"loaded {(rawDiagnostic ? "RAW" : "raster")} {decoded.Width}×{decoded.Height} "
                            + $"({decoded.PixelCount / 1e6:F1} MP) in {decodeTimer.Elapsed.TotalMilliseconds:F1} ms");
            TiffIO.ExportTiff16(decoded, opts["output"], TiffIO.CompressionMode.None);
            Console.WriteLine($"wrote decoded linear {opts["output"]}");
            return 0;
        }

        return ExportPhoto(opts, flags, cal, tiffInputAssumption, version);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"error: {ex.Message}");
        return 1;
    }
}

static int ExportPhoto(Dictionary<string, string> opts, HashSet<string> flags,
    FrameParams cal, TiffInputAssumption tiffInputAssumption, ColorPipelineVersion version)
{
    using var cancellation = new CancellationTokenSource();
    CancellationToken ct = cancellation.Token;
    ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
    Console.CancelKeyPress += cancel;
    try
    {
        using var colorManagement = new LittleCmsEngine();
        var sw = Stopwatch.StartNew();
        if (version == ColorPipelineVersion.DiV3 && !cal.IsPositiveFilm)
            Console.WriteLine(cal.RenderWorkflow switch
            {
                RenderWorkflowMode.Darkroom => "workflow: darkroom (Darkroom)",
                RenderWorkflowMode.CinemaDi => "workflow: di (CinemaDi)",
                _ => "workflow: modern (Modern)"
            });
        bool isRaw = RawDecode.IsRawExtension(opts["input"]);
        WorkingFrame working = ManagedCliPipeline.LoadWorking(
            opts["input"], tiffInputAssumption, colorManagement, version);
        double tLoad = sw.Elapsed.TotalMilliseconds;
        Console.WriteLine($"loaded {(isRaw ? "RAW" : "raster")} {working.Pixels.Width}×{working.Pixels.Height} "
                        + $"({working.Pixels.PixelCount / 1e6:F1} MP) in {tLoad:F1} ms");

        if (flags.Contains("report-placement") || opts.ContainsKey("meter-grey"))
        {
            var film = Pipeline.PrepareFilm(working, cal, version);
            if (flags.Contains("report-placement"))
            {
                foreach (var grade in new FrameParams?[] { null, cal })
                {
                    var report = CineonPlacement.Histogram(film,grade);
                    Console.WriteLine($"placement {(grade == null ? "base" : "graded")} p0.1,1,50,99,99.9={Fmt3(report.Percentiles)} outside={Fmt1(report.OutsideFraction)} n={report.Count}");
                }
            }
            if (opts.TryGetValue("meter-grey", out var grey))
            {
                var darkroom = cal.DarkroomSettings;
                var paper = DarkroomPaperCatalog.Resolve(darkroom.PaperStock,cal.Monochrome);
                MeterPatch Patch(string rect) => CineonPlacement.Meter(film,ParseRect(rect),paper.IsMonochrome,cal.Monochrome);
                var policy = opts.GetValueOrDefault("fit-paper") switch
                {
                    "exposure" or "exposure-only" => PaperFitPolicy.ExposureOnly,
                    null or "report" or "grade" or "physical" => PaperFitPolicy.PreferPhysicalGrade,
                    "slope" or "digital" => PaperFitPolicy.AllowDigitalSlope,
                    _ => throw new ArgumentException("--fit-paper expects exposure, grade or slope.")
                };
                double fraction = ParseD(opts.GetValueOrDefault("shadow-density-fraction","0.95"));
                var fit = DarkroomEnlargerMath.SolveGreyShadow(new PaperFitRequest(Patch(grey),Patch(opts["meter-shadow"]),
                    .18,fraction,policy,cal.Monochrome,2) { ProofSamples = CineonPlacement.ProofSamples(film) },paper,darkroom);
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { paper_fit = fit }));
                if (opts.GetValueOrDefault("fit-paper") is not (null or "report"))
                {
                    if (!fit.CanApply) throw new ArgumentException("Paper fit is infeasible. No exposure was applied.");
                    darkroom.PaperGrade = fit.Grade;
                    darkroom.PrePaperContrast = fit.Slope;
                    darkroom.EnlargerLogExposure = fit.U;
                }
            }
        }
        string outPath = opts["output"];
        string ext = Path.GetExtension(outPath).ToLowerInvariant();
        var container = ext switch
        {
            ".dng" => PhotoExportContainer.Dng,
            ".jpg" or ".jpeg" => PhotoExportContainer.Jpeg,
            ".heic" or ".heif" => PhotoExportContainer.Heic,
            _ => PhotoExportContainer.Tiff,
        };
        bool includeGrade = !flags.Contains("raw-handoff") && !flags.Contains("no-include-di-grade");
        ExportDeliveryIntent? delivery = flags.Contains("dng-scene-linear") ? ExportDeliveryIntent.SceneLinearDng
            : version != ColorPipelineVersion.DiV3 || cal.IsPositiveFilm || cal.OutputIntent != OutputIntent.None ? null
            : includeGrade && cal.RenderWorkflow == RenderWorkflowMode.CinemaDi
                ? ExportDeliveryIntent.CineonGraded : ExportDeliveryIntent.CineonBase;
        RenderedFrame? benchmarkMaster = null;
        if (opts.TryGetValue("bench", out var bn) && int.TryParse(bn, out int iters) && iters > 0)
        {
            ct.ThrowIfCancellationRequested();
            // Warm-up (JIT + first-touch), then N timed in-process runs; report min/median.
            ManagedCliPipeline.Render(working, cal, colorManagement, version, delivery);
            var times = new double[iters];
            for (int k = 0; k < iters; k++)
            {
                ct.ThrowIfCancellationRequested();
                var s = Stopwatch.StartNew();
                benchmarkMaster = ManagedCliPipeline.Render(working, cal, colorManagement, version, delivery);
                times[k] = s.Elapsed.TotalMilliseconds;
            }
            Array.Sort(times);
            double median = times[iters / 2];
            Console.WriteLine($"process x{iters}: min {times[0]:F1} ms | median {median:F1} ms | max {times[iters - 1]:F1} ms");
        }
        var compress = opts.TryGetValue("compress", out var cv)
            ? cv.ToLowerInvariant() switch
            {
                "none" => TiffIO.CompressionMode.None,
                "deflate" => TiffIO.CompressionMode.Deflate,
                _ => TiffIO.CompressionMode.Lzw,
            }
            : TiffIO.CompressionMode.Lzw;

        int quality = container != PhotoExportContainer.Tiff && opts.TryGetValue("quality", out var qv)
            ? int.Parse(qv)
            : container == PhotoExportContainer.Heic ? 90 : 95;
        opts.TryGetValue("description", out var desc);
        SourceExif? sourceExif = flags.Contains("no-source-exif") ? null : SourceExif.Read(opts["input"]);
        var request = new PhotoExportRequest
        {
            Working = working,
            Parameters = cal,
            OutputPath = outPath,
            Container = container,
            DeliveryIntent = delivery,
            IncludeDiPrintGradeInHandoff = includeGrade,
            TiffCompression = compress,
            JpegQuality = quality,
            HeicQuality = quality,
            HeicAdaptiveHdr = flags.Contains("heic-adaptive"),
            Description = desc,
            SourceExif = sourceExif,
            PreRenderedMaster = benchmarkMaster,
        };

        sw.Restart();
        PhotoExportResult result = ManagedCliPipeline.Export(request, colorManagement, ct, version);
        string sampleStorage = result.Master.Encoding.Range == NumericRange.Extended ? "32-bit float" : "16-bit unsigned";
        string format = container switch
        {
            PhotoExportContainer.Dng => delivery == ExportDeliveryIntent.SceneLinearDng
                ? "scene-linear positive DNG 1.4, 32-bit float" : "finished linear DNG, 16-bit unsigned",
            PhotoExportContainer.Jpeg => result.SdrBase is null ? $"JPEG q{quality}" : $"gain-map JPEG q{quality}",
            PhotoExportContainer.Heic => $"10-bit HEIC q{quality}",
            _ when result.Master.Recipe.OmitIccOnExport =>
                result.Master.Recipe.DeliveryIntent == ExportDeliveryIntent.CineonGraded
                    ? "DI Cineon printing-density log (95..1023, 0.002 D/code, untagged float32 TIFF)"
                    : "ungraded base Cineon density log (95..1023, 0.002 D/code, untagged float32 TIFF)",
            _ => $"TIFF {sampleStorage}, {compress}, exact ICC {result.Master.OutputProfile.Description}",
        };
        Console.WriteLine($"wrote {outPath} ({format}) in {sw.Elapsed.TotalMilliseconds:F1} ms");
        if (opts.ContainsKey("bench"))
        {
            using var process = Process.GetCurrentProcess();
            Console.WriteLine($"peak working set: {process.PeakWorkingSet64 / 1048576.0:F1} MiB");
        }
        return 0;
    }
    finally { Console.CancelKeyPress -= cancel; }
}

// Diagnostics and calibration probes intentionally consume naked legacy pixels: their output is
// a numeric parity signature or an explicitly unprofiled dump, never a standard image export.
static ImageBuffer LoadDiagnosticLinear(string path) => LoadDiagnosticInput(path, inputIsSrgb: false);

static ImageBuffer LoadAwbInput(string path, ColorPipelineVersion version)
{
    // The AWB diagnostic's TIFF input is already encoded sRGB.
    if (!RasterInput.IsPhoto(path)) return TiffIO.LoadTiff(path, inputIsSrgb: false);

    using var engine = new LittleCmsEngine();
    ImageBuffer pixels = RasterInput.LoadWorkingFrame(path, TiffInputAssumption.Unspecified,
        version, engine).Pixels;
    using var transform = engine.Lease(new ColorTransformRequest(BuiltInColorProfiles.LinearAcesCg(),
        BuiltInColorProfiles.Srgb(), TransformPurpose.WorkingToOutput));
    transform.Apply(pixels.Data, pixels.Data, pixels.PixelCount);
    return pixels;
}

static ImageBuffer LoadDiagnosticInput(string path, bool inputIsSrgb)
    => RawDecode.IsRawExtension(path) ? RawDecode.DecodeRaw(path) : RasterInput.LoadLinear(path, inputIsSrgb);

// '' → 0, 'guard' → 1, 'maxiter' → 2 (compare_calib.py compares numbers, not strings).
static double ReasonCode(string reason) => reason switch { "" => 0, "guard" => 1, _ => 2 };

// Per-channel mean of an (N,3) density array / an image — compact parity signatures for
// arrays too big to print in full.
static double[] MeanRows(double[][] rows)
{
    var s = new double[3];
    foreach (var r in rows) { s[0] += r[0]; s[1] += r[1]; s[2] += r[2]; }
    return new[] { s[0] / rows.Length, s[1] / rows.Length, s[2] / rows.Length };
}

static double[] MeanPixels(ImageBuffer img)
{
    var s = new double[3];
    for (int p = 0; p < img.PixelCount; p++)
        for (int c = 0; c < 3; c++) s[c] += img.Data[p * 3 + c];
    return new[] { s[0] / img.PixelCount, s[1] / img.PixelCount, s[2] / img.PixelCount };
}

// Normalised sampling rect "x,y,w,h" → tuple.
static (double X, double Y, double W, double H) ParseRect(string s)
{
    var q = ParseTriple4(s);
    return (q[0], q[1], q[2], q[3]);
}

static string Fmt3(double[] v) => string.Join(",", v.Select(x => x.ToString("R", CultureInfo.InvariantCulture)));

static string Fmt1(double v) => v.ToString("R", CultureInfo.InvariantCulture);

static string Bool01(bool value) => value ? "1" : "0";

static string FormatEvidence(FilmBaseEvidence evidence) => evidence switch
{
    FilmBaseEvidence.PhysicalMode => "physical_mode",
    FilmBaseEvidence.PhysicalEdgeSliver => "physical_edge_sliver",
    _ => "content_inference",
};

// Row-major 3×3 → "m00,m01,...,m22" round-trippable doubles.
static string Fmt9(double[,] m)
{
    var sb = new System.Text.StringBuilder();
    for (int r = 0; r < 3; r++)
        for (int c = 0; c < 3; c++)
        {
            if (r + c > 0) sb.Append(',');
            sb.Append(m[r, c].ToString("R", CultureInfo.InvariantCulture));
        }
    return sb.ToString();
}

static string Next(string[] args, ref int i, string flag)
{
    if (i + 1 >= args.Length) throw new ArgumentException($"missing value for {flag}");
    return args[++i];
}

static double ParseD(string s) => double.Parse(s, CultureInfo.InvariantCulture);

static double[] ParseTriple(string s)
{
    var parts = s.Split(',');
    if (parts.Length != 3) throw new ArgumentException($"expected 3 comma-separated numbers, got {parts.Length}");
    return new[] { ParseD(parts[0].Trim()), ParseD(parts[1].Trim()), ParseD(parts[2].Trim()) };
}

// 3×3 row-major matrix: "m00,m01,m02,m10,m11,m12,m20,m21,m22" → double[3,3].
static double[,] ParseMatrix3(string s)
{
    var parts = s.Split(',');
    if (parts.Length != 9) throw new ArgumentException($"expected 9 comma-separated numbers, got {parts.Length}");
    var m = new double[3, 3];
    for (int r = 0; r < 3; r++)
        for (int c = 0; c < 3; c++)
            m[r, c] = ParseD(parts[r * 3 + c].Trim());
    return m;
}

static double[] ParseTriple4(string s)
{
    var parts = s.Split(',');
    if (parts.Length != 4) throw new ArgumentException($"expected 4 comma-separated numbers, got {parts.Length}");
    return new[] { ParseD(parts[0].Trim()), ParseD(parts[1].Trim()), ParseD(parts[2].Trim()), ParseD(parts[3].Trim()) };
}

// Curve control points: "x1,y1;x2,y2;..." → list of (x,y).
static List<(double X, double Y)> ParseCurve(string s)
{
    var pts = new List<(double, double)>();
    foreach (var pair in s.Split(';', StringSplitOptions.RemoveEmptyEntries))
    {
        var xy = pair.Split(',');
        if (xy.Length != 2) throw new ArgumentException($"bad curve point '{pair}' (want x,y)");
        pts.Add((ParseD(xy[0].Trim()), ParseD(xy[1].Trim())));
    }
    return pts;
}

static void PrintUsage()
{
    Console.WriteLine(
        "Usage: OpenRevelare.Cli -i <in.tiff> -o <out.tiff> [options]\n" +
        "  audit-input --input FILE_OR_FOLDER --output REPORT.json [--compare-full] [--repeat 3] [--workers 1]\n" +
        "  --install-deep-wb          install optional CC BY-NC-SA 4.0 model (non-commercial); no input/output needed\n" +
        "  --awb-model <path>         use an offline model for --print-awb\n" +
        "  -i, --input <path>          RAW, TIFF (RGB uint8/uint16/float32), or 8-bit JPEG, BMP, PNG\n" +
        "  -o, --output <path>         output TIFF, JPEG, or HEIC (.heic/.heif)\n" +
        "  --heic-adaptive            ISO gain-map HDR HEIC instead of direct PQ\n" +
        $"  --hdr-peak-nits <nits>      target peak above {OutputTarget.ReferenceWhiteNits:0} nits enables extended HDR (default: SDR)\n" +
        "  --no-source-exif           omit source capture EXIF (preserved by default)\n" +
        "  --quality <1-100>           JPEG/HEIC quality (defaults: JPEG 95, HEIC 90)\n" +
        "  --input-linear              OVERRIDE the detected untagged/unusable-ICC TIFF input:\n" +
        "                              samples are linear\n" +
        "  --input-srgb                OVERRIDE it with the exact sRGB profile\n" +
        "                              (mutually exclusive, both optional; omitting them detects\n" +
        "                              from SampleFormat / TIFF 6.0 chromaticity / Exif / Software,\n" +
        "                              and a usable embedded ICC always wins outright)\n" +
        "                              --decode-only/--dump-preinv keep the legacy decoder\n" +
        "                              and reject --input-linear\n" +
        "  --monochrome                fold linear RGB to one silver-image signal and allow\n" +
        "                              colourless physical-carrier detection\n" +
        "  --positive                  positive (slide / reversal) film mode: D_min maps to white,\n" +
        "                              D_max maps to black\n" +
        "  --pipeline-version <v2|v3>  managed v2 or DI v3 (default: v3)\n" +
        "  --workflow <modern|native|standard|di|cinema-di|darkroom>  default modern.\n" +
        "                              Print LUT, exposure, lights or contrast imply di (also cinemadi, cinema_di).\n" +
        "  Darkroom options imply --workflow darkroom (v3 negatives, reflective SDR only).\n" +
        "  --paper <id>                kodak-endura-premier (color default), kodak-portra-endura,\n" +
        "                              kodak-supra-endura, kodak-ultra-endura, kodak-ektacolor-edge,\n" +
        "                              neutral-ra4 or ilford-mgfb (monochrome default)\n" +
        "  --cinema-branch digital|film-print   --drt aces2|classic   --print-stock <pack ID>\n" +
        "  --report-placement         print base and graded Cineon percentiles\n" +
        "  --derive-sdr               allow derived SDR for an imported PQ stock\n" +
        "  --lut-peak-nits <nits>     declared PQ master peak (default 1000)\n" +
        "  --paper-black proof|balanced    --pre-paper-contrast 0.5..3\n" +
        "  --meter-grey x,y,w,h --meter-shadow x,y,w,h  normalized positive image rectangles\n" +
        "  --shadow-density-fraction 0.95  --fit-paper report|exposure|grade|slope\n" +
        "  --paper-matte <0..1>        glossy to matte\n" +
        "  --paper-grade <-1..5>       MGFB grade (-1 means 00, default 2, fractions allowed)\n" +
        "  --paper-preflash <0..0.1>   fraction of toe exposure\n" +
        "  --enlarger-exposure <stops> timer relative to 10 seconds\n" +
        "  --enlarger-ymc <y,m,c>      yellow, magenta, cyan filtration in CC units\n" +
        "  --bw-toning <neutral|warm|selenium>  MGFB print tone\n" +
        "  --vibrance <-1..1>          Modern OKLCh vibrance (v3 negatives)\n" +
        "  --print-contrast <-1..1>    DI contrast around code 470 after exposure and printer lights\n" +
        "  --dng-scene-linear          v3 negative to scene-linear float32 DNG 1.4 (.dng)\n" +
        "  --raw-handoff               v3 ungraded Cineon float32 TIFF, implies --intent none\n" +
        "  --include-di-grade [true|false] / --no-include-di-grade  include pre-LUT grade with --intent none (default true)\n" +
        "  --print-exposure <ev>       pre-LUT print exposure in stops (v3 negatives)\n" +
        "  --printer-lights <r,g,b>    pre-LUT RGB printer points (v3 colour negatives, 12 per stop)\n" +
        "  --intent <basic|none>       output intent (default: basic). none writes float32 TIFF:\n" +
        "                              v3 negatives: Cineon density log (95..1023,\n" +
        "                              0.002 D/code, untagged float32 TIFF), otherwise scene-linear ACEScg with ICC\n" +
        "  --t-base <r,g,b>            film base transmittance (e.g. 0.82,0.51,0.29)\n" +
        "  --d-max <v>                 accepted for legacy scripts; no-op in the endpoint model\n" +
        "  --d-max-per-channel <r,g,b> per-channel highlight endpoints; selects the endpoint\n" +
        "                              model, where grade/pivot are not consulted\n" +
        "  --grade <v>                 accepted for legacy scripts; no-op\n" +
        "  --pivot <v>                 accepted for legacy scripts; no-op\n" +
        "  --scan-exposure-ev <v>      accepted for legacy scripts; no-op\n" +
        "  --color-space <name>        step-4 target / output space (default: sRGB)\n" +
        "  --print-lut <path.cube>     print-film emulation / look; a 3D LUT taking Cineon log in.\n" +
        "  --lut-input cineon-print-density   confirm an unmarked DiV3 input\n" +
        "  --lut-output <enc>          what the cube emits: Rec709 | DciP3 | Srgb | Rec2020Pq\n" +
        "                              (default: the cube's header; required if it has none).\n" +
        "                              Built in: or.vision2383.d65, or.eterna3513di.d65\n" +
        "  --lcc <path>                LCC flat-field reference; must match input family\n" +
        "                              (RAW+RAW or TIFF+TIFF), applied before Path A\n" +
        "  --lcc-linear                treat the LCC TIFF as linear (default: sRGB gamma)\n" +
        "  --decouple-matrix <9 vals>  Path-A decouple 3×3 (row-major m00,m01,...,m22)\n" +
        "  --decouple-mode <linear|density>  decouple domain (default: linear)\n" +
        "  --decouple-chroma-matrix <9 vals> chroma-compensation 3×3 fed into inversion\n" +
        "  --decouple-chroma-amp <r,g,b>     per-channel chroma amp fed into inversion\n" +
        "  --decouple-cal-r/-g/-b <path>     R/G/B light-source calibration frames\n" +
        "  --print-decouple-calib            compute+print Path-A matrices from cal frames, exit\n" +
        "  --print-film-base-calib           sample+print film_base params from -i, exit\n" +
        "  --fb-base-rect <x,y,w,h>          T_base rect (normalised); enables d_max/wb output\n" +
        "  --fb-dmax-rect <x,y,w,h>          D_max rect (a fully-exposed / shadow area)\n" +
        "  --fb-wb-rect <x,y,w,h>            neutral rect → wb_offset then wb_high\n" +
        "  --fb-roll <p1;p2;...>             roll frames → evidence-aware base and highlight proxy\n" +
        "  --value-domain path-a|broad        domain of sampled values before monochrome folding\n" +
        "  --highlight-policy auto|co-sited|protect   highlight endpoint protection\n" +
        "  --fb-roll-values <p1;p2;...>      post-decouple values for the roll (masks stay on --fb-roll)\n" +
        "  --fb-sprocket-threshold <v>       board↔base luma cut for --fb-roll");
}

/// <summary>
/// Deterministic stand-in for the Deep-WB net: grey-world gains, no resize. Exists so the
/// AutoWbAffineIterative loop can be parity-checked against Python — the real ONNX net can
/// never be bit-matched across onnxruntime/PIL and C#, but the loop around it is pure
/// arithmetic and must be. tools/parity/ref_wb.py monkeypatches the identical function over
/// deep_wb_correct_once.
/// </summary>
sealed class GreyWorldCorrector : IDeepWbCorrector
{
    public (ImageBuffer Input, ImageBuffer Output) CorrectOnce(ImageBuffer srgbPositive)
    {
        int n = srgbPositive.PixelCount;
        var inp = new ImageBuffer(srgbPositive.Width, srgbPositive.Height);
        for (int i = 0; i < inp.Data.Length; i++)
            inp.Data[i] = Math.Clamp(srgbPositive.Data[i], 0.0f, 1.0f);

        // float32 sequential accumulation — matches numpy's mean(axis=0) on (N,3) float32.
        float m0 = 0, m1 = 0, m2 = 0;
        for (int p = 0; p < n; p++) { m0 += inp.Data[p * 3]; m1 += inp.Data[p * 3 + 1]; m2 += inp.Data[p * 3 + 2]; }
        m0 /= (float)n; m1 /= (float)n; m2 /= (float)n;
        float grey = (m0 + m1 + m2) / 3.0f;
        float g0 = grey / MathF.Max(m0, 1e-6f), g1 = grey / MathF.Max(m1, 1e-6f), g2 = grey / MathF.Max(m2, 1e-6f);

        var outp = new ImageBuffer(srgbPositive.Width, srgbPositive.Height);
        for (int p = 0; p < n; p++)
        {
            outp.Data[p * 3] = Math.Clamp(inp.Data[p * 3] * g0, 0.0f, 1.0f);
            outp.Data[p * 3 + 1] = Math.Clamp(inp.Data[p * 3 + 1] * g1, 0.0f, 1.0f);
            outp.Data[p * 3 + 2] = Math.Clamp(inp.Data[p * 3 + 2] * g2, 0.0f, 1.0f);
        }
        return (inp, outp);
    }
}
