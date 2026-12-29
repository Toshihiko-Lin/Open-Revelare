using CommunityToolkit.Mvvm.ComponentModel;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.ViewModels;

public enum DarkroomHeadMode { SubtractiveYmc, AdditiveRgb }

public partial class MainViewModel
{
    private DarkroomModeSettings LiveDarkroomSettings()
    {
        var copy = _darkroomSettings.Clone();
        if (IsDarkroomWorkflow) copy.Finish = LiveFinish();
        return copy;
    }

    private DarkroomPaperStock ActivePaper => DarkroomPaperCatalog.Resolve(_darkroomSettings.PaperStock, Monochrome);
    public IReadOnlyList<DarkroomPaperInfo> AvailableDarkroomPapers => Monochrome
        ? DarkroomPaperCatalog.MonochromePapers : DarkroomPaperCatalog.AllPapers;
    public string ActiveDarkroomPaperName => ActivePaper.Info.DisplayName;
    public string ApplyPaperLabel => HasFrameSelection ? Loc.T("应用到所选帧") : Loc.T("应用到整卷");
    public string DarkroomCarrierText => Loc.F($"片夹 #{CurrentFramePosition} · {CurrentFrame?.FileName}");
    public string DarkroomPaperStock
    {
        get => ActivePaper.Id;
        set
        {
            var id = DarkroomPaperCatalog.FindPaperId(value);
            if (id == null || id == DarkroomPaperStock || !AvailableDarkroomPapers.Any(p => p.Id == id)) return;
            ChangePaper(p => p.PaperStock = id);
        }
    }
    public int DarkroomPaperIndex
    {
        get => AvailableDarkroomPapers.ToList().FindIndex(p => p.Id == DarkroomPaperStock);
        set { if ((uint)value < AvailableDarkroomPapers.Count) DarkroomPaperStock = AvailableDarkroomPapers[value].Id; }
    }
    public bool DisplayBalanced => _darkroomSettings.BlackPointMode == DarkroomBlackPointMode.DisplayBalanced;
    public void SetPaperAppearance(bool balanced)
    {
        if (balanced != DisplayBalanced)
            DarkroomAction(() => ChangePaper(p => p.BlackPointMode = balanced
                ? DarkroomBlackPointMode.DisplayBalanced : DarkroomBlackPointMode.PaperProof));
    }

    public double PrePaperContrast
    {
        get => _darkroomSettings.PrePaperContrast;
        set => PaperValue(value, PrePaperContrast, .5, 3, v => _darkroomSettings.PrePaperContrast = v);
    }

    public double DarkroomPaperMatte
    {
        get => _darkroomSettings.PaperSurfaceMatte;
        set => PaperValue(value, DarkroomPaperMatte, 0, 1, v => _darkroomSettings.PaperSurfaceMatte = v);
    }
    public double DarkroomPaperGrade
    {
        get => _darkroomSettings.PaperGrade;
        set => SetDarkroomPaperGrade(value);
    }
    public void SetDarkroomPaperGrade(double grade) => PaperValue(Math.Round(grade * 2) / 2,
        DarkroomPaperGrade, -1, 5, v => _darkroomSettings.PaperGrade = v);
    public string DarkroomPaperGradeText => DarkroomToolsCoordinator.GradeLabel(DarkroomPaperGrade);
    public double DarkroomPaperPreflash
    {
        get => _darkroomSettings.PaperPreflash;
        set => PaperValue(value, DarkroomPaperPreflash, 0, .1, v => _darkroomSettings.PaperPreflash = v);
    }
    public double DarkroomPaperPreflashPercent
    {
        get => DarkroomPaperPreflash * 100;
        set => DarkroomPaperPreflash = value / 100;
    }
    private static readonly string[] Tones = ["", "warm", "selenium"];
    public string DarkroomBwToning
    {
        get => _darkroomSettings.BwToning;
        set
        {
            if (value == "neutral") value = "";
            if (value != DarkroomBwToning && Tones.Contains(value)) ChangePaper(p => p.BwToning = value);
        }
    }
    public int DarkroomBwToningIndex
    {
        get => Math.Max(0, Array.IndexOf(Tones, DarkroomBwToning));
        set { if ((uint)value < Tones.Length) DarkroomBwToning = Tones[value]; }
    }

    private void PaperValue(double value, double old, double min, double max, Action<double> set)
    {
        value = Math.Clamp(value, min, max);
        if (double.IsFinite(value) && Math.Abs(old - value) > 1e-12) ChangePaper(_ => set(value));
    }

    private void ChangePaper(Action<DarkroomModeSettings> change, bool exposureOnly = false)
    {
        if (!IsDarkroomWorkflow || !_paramsLoaded || _suppressRender || _notifyingPaper) return;
        CancelRingAroundSession();
        CancelMeter();
        change(_darkroomSettings);
        if (exposureOnly) NotifyExposure();
        else
        {
            if (!IsDarkroomMonochromePaper) IsGradeStripOpen = false;
            NotifyPaper();
        }
        ScheduleRender(singleFrameEdit: true);
    }

    private static void CopyPaper(DarkroomModeSettings source, DarkroomModeSettings target)
    {
        target.BlackPointMode = source.BlackPointMode;
        target.PaperBorderPercent = source.PaperBorderPercent;
        target.PaperStock = source.PaperStock;
        target.PaperGrade = source.PaperGrade;
        target.PaperSurfaceMatte = source.PaperSurfaceMatte;
        target.PaperPreflash = source.PaperPreflash;
        target.BwToning = source.BwToning;
    }

    public void ApplyDarkroomPaperToRoll()
    {
        if (!IsDarkroomWorkflow || CurrentFrame == null) return;
        var targets = FrameScope.OtherFrames(Frames, CurrentFrame, HasFrameSelection).Where(f =>
        {
            var p = f.Params.DarkroomSettings;
            return p.BlackPointMode != _darkroomSettings.BlackPointMode ||
                p.PaperBorderPercent != DarkroomBorderPercent || p.PaperStock != _darkroomSettings.PaperStock || p.PaperSurfaceMatte != DarkroomPaperMatte ||
                p.PaperGrade != DarkroomPaperGrade || p.PaperPreflash != DarkroomPaperPreflash || p.BwToning != DarkroomBwToning;
        }).ToArray();
        if (targets.Length == 0 || !TryApplyBatch(targets, p => CopyPaper(_darkroomSettings, p.DarkroomSettings), CurrentFrame)) return;
        RestartThumbnails();
        StatusText = Loc.F($"已将相纸设置应用到 {targets.Length} 帧。");
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsSubtractiveHeadMode), nameof(IsAdditiveHeadMode), nameof(ExposureTrackLabel))]
    private DarkroomHeadMode _enlargerHeadMode;
    public bool IsSubtractiveHeadMode => !IsAdditiveHeadMode;
    public bool IsAdditiveHeadMode => IsDarkroomColorPaper && EnlargerHeadMode == DarkroomHeadMode.AdditiveRgb;
    public string ExposureTrackLabel => IsAdditiveHeadMode ? Loc.T("总曝光 (f)") : Loc.T("曝光 (f)");
    [ObservableProperty] private bool _showEaselBlades = true;
    public int DarkroomBorderPercent
    {
        get => _darkroomSettings.PaperBorderPercent;
        set
        {
            if (value is 0 or 3 or 6 or 10 && value != DarkroomBorderPercent)
                DarkroomAction(() => ChangePaper(p => p.PaperBorderPercent = value));
        }
    }

    public string EnlargerAdditiveSecondsText
    {
        get
        {
            var s = LampSeconds;
            return FormattableString.Invariant($"R {s[0]:0.0}s · G {s[1]:0.0}s · B {s[2]:0.0}s");
        }
    }

    private double[] LampSeconds => DarkroomEnlargerMath.ToAdditiveRgb(ExposureU).Seconds;
    public string RedLampSecondsText => FormattableString.Invariant($"{LampSeconds[0]:0.0}s");
    public string GreenLampSecondsText => FormattableString.Invariant($"{LampSeconds[1]:0.0}s");
    public string BlueLampSecondsText => FormattableString.Invariant($"{LampSeconds[2]:0.0}s");

    public string DichroicPackText
    {
        get
        {
            var h = Head;
            // Common filter density cancels in the renderer. Leave one physical dial at zero.
            double min = Math.Min(h.YellowCc, Math.Min(h.MagentaCc, h.CyanCc));
            return FormattableString.Invariant($"Y {h.YellowCc - min:00} · M {h.MagentaCc - min:00} · C {h.CyanCc - min:00}");
        }
    }

    public void SetTimerSeconds(double seconds)
    {
        if (!double.IsFinite(seconds)) return;
        const double baseline = DarkroomEnlargerMath.BaseExposureSeconds;
        double stops = Math.Log2(Math.Clamp(seconds, baseline / 16, baseline * 16) / baseline);
        DarkroomAction(() => EnlargerExposureStops = stops);
    }

    public void ResetTimer() => SetTimerSeconds(DarkroomEnlargerMath.BaseExposureSeconds);
    public double EnlargerTimerSeconds => Head.TimerSeconds;
    public float[] DarkroomPaperBaseDisplayRgb => DarkroomPreviewHelpers.PaperBaseDisplayRgb(_darkroomSettings, Monochrome, CurrentOutputSpace);

    private double[] ExposureU => _darkroomSettings.EnlargerLogExposure;
    private SubtractiveYmc Head => DarkroomEnlargerMath.ToSubtractiveYmc(ExposureU);
    private double[] Additive => DarkroomEnlargerMath.ToAdditiveRgb(ExposureU).Stops;
    // A balanced master move can take a lamp beyond ±4 f. Keep zero centered and
    // all three scales identical even when a lamp is outside the nominal range.
    public double LampStopMaximum => Math.Max(4, Additive.Max(Math.Abs));
    public double LampStopMinimum => -LampStopMaximum;
    public string EnlargerTimerSecondsText => FormattableString.Invariant($"{Head.TimerSeconds:0.0} s");
    public string EnlargerStopsReadoutText => FormattableString.Invariant($"{EnlargerExposureStops:+0.00;-0.00;+0.00} f");
    public double EnlargerExposureStops { get => Head.ExposureStops; set => SetYmc(Head with { ExposureStops = Math.Clamp(value, -4, 4) }); }
    public double EnlargerYellowCc { get => Head.YellowCc; set => SetYmc(Head with { YellowCc = Math.Clamp(value, -100, 100) }); }
    public double EnlargerMagentaCc { get => Head.MagentaCc; set => SetYmc(Head with { MagentaCc = Math.Clamp(value, -100, 100) }); }
    public double EnlargerCyanCc { get => Head.CyanCc; set => SetYmc(Head with { CyanCc = Math.Clamp(value, -100, 100) }); }
    public double EnlargerAdditiveR { get => Additive[0]; set => SetAdditive(0, value); }
    public double EnlargerAdditiveG { get => Additive[1]; set => SetAdditive(1, value); }
    public double EnlargerAdditiveB { get => Additive[2]; set => SetAdditive(2, value); }

    private static double[] FromHead(SubtractiveYmc h) => DarkroomEnlargerMath.FromSubtractiveYmc(
        h.ExposureStops, h.YellowCc, h.MagentaCc, h.CyanCc);
    private void SetYmc(SubtractiveYmc h) => SetExposure(FromHead(h));
    private void SetAdditive(int channel, double value)
    {
        if (!double.IsFinite(value)) return;
        var stops = Additive;
        double limit = LampStopMaximum;
        double others = stops.Sum() - stops[channel];
        // The master is the mean of the lamp stops and must stay within ±4 f.
        stops[channel] = Math.Clamp(Math.Clamp(value, -limit, limit), -12 - others, 12 - others);
        SetExposure(DarkroomEnlargerMath.FromAdditiveRgb(stops));
    }
    private void SetExposure(double[] next)
    {
        if (next.All(double.IsFinite) && !next.SequenceEqual(ExposureU))
            ChangePaper(p => p.EnlargerLogExposure = next, exposureOnly: true);
    }
    private void DarkroomAction(Action change)
    {
        if (!IsDarkroomWorkflow) return;
        CancelRingAroundSession();
        CommitUndo();
        change();
        CommitUndo();
    }
    public void StepEnlargerStops(double deltaStops) => DarkroomAction(() => EnlargerExposureStops += deltaStops);
    public void StepFilter(char filter, int cc) => DarkroomAction(() =>
    {
        switch (filter)
        {
            case 'Y': EnlargerYellowCc += cc; break;
            case 'M': EnlargerMagentaCc += cc; break;
            case 'C': EnlargerCyanCc += cc; break;
        }
    });

    public void StepLamp(int channel, double stops) => DarkroomAction(() => SetAdditive(channel, Additive[channel] + stops));

    public int DarkroomFinishingCount =>
        (Black != 0 ? 1 : 0) + (Shadows != 0 ? 1 : 0) + (Highlights != 0 ? 1 : 0) +
        (White != 0 ? 1 : 0) + (Saturation != 0 ? 1 : 0);

    public bool HasDarkroomFinishing => DarkroomFinishingCount > 0;

    public void ResetDarkroomFinishing() => DarkroomAction(() =>
    {
        Black = Shadows = Highlights = White = Saturation = 0;
    });

    public void ResetDarkroomEnlarger() => DarkroomAction(() =>
    {
        if (ExposureU.Any(v => v != 0) || DarkroomPaperPreflash != 0 || PrePaperContrast != 1)
            ChangePaper(p => { p.EnlargerLogExposure = [0, 0, 0]; p.PaperPreflash = 0; p.PrePaperContrast = 1; });
    });

    private void NotifyDarkroomWorkflow()
    {
        OnPropertyChanged(nameof(IsDarkroomWorkflow));
        OnPropertyChanged(nameof(ShowStandardFinish));
        OnPropertyChanged(nameof(IsEffectiveHdrEnabled));
        OnPropertyChanged(nameof(HdrQuickToggleLabel));
        OnPropertyChanged(nameof(CanToggleHdr));
        OnPropertyChanged(nameof(CanToggleHdrInWorkspace));
        OnPropertyChanged(nameof(HdrLimitHint));
        OnPropertyChanged(nameof(HdrToggleTooltip));
        OnPropertyChanged(nameof(DisplayHdrHeadroom));
        OnPropertyChanged(nameof(CanChooseOutputSpace));
        OnPropertyChanged(nameof(AvailableDarkroomPapers));
        NotifyPaper();
    }

    // A ComboBox or bounded fader may coerce its value while its items/range change.
    private bool _notifyingPaper;
    private void NotifyPaper() => NotifyExposure(includePaper: true);

    private void NotifyExposure(bool includePaper = false)
    {
        _notifyingPaper = true;
        try
        {
            OnPropertyChanged(nameof(EnlargerAdditiveSecondsText));
            OnPropertyChanged(nameof(RedLampSecondsText));
            OnPropertyChanged(nameof(GreenLampSecondsText));
            OnPropertyChanged(nameof(BlueLampSecondsText));
            OnPropertyChanged(nameof(DichroicPackText));
            if (includePaper)
            {
                OnPropertyChanged(nameof(IsSubtractiveHeadMode));
                OnPropertyChanged(nameof(IsAdditiveHeadMode));
                OnPropertyChanged(nameof(ExposureTrackLabel));
                OnPropertyChanged(nameof(DarkroomBorderPercent));
                OnPropertyChanged(nameof(DarkroomPaperStock));
                OnPropertyChanged(nameof(DarkroomPaperIndex));
                OnPropertyChanged(nameof(ActiveDarkroomPaperName));
                OnPropertyChanged(nameof(IsDarkroomColorPaper));
                OnPropertyChanged(nameof(IsDarkroomMonochromePaper));
                OnPropertyChanged(nameof(DisplayBalanced));
                OnPropertyChanged(nameof(PrePaperContrast));
                OnPropertyChanged(nameof(DarkroomPaperMatte));
                OnPropertyChanged(nameof(DarkroomPaperGrade));
                OnPropertyChanged(nameof(DarkroomPaperGradeText));
                OnPropertyChanged(nameof(DarkroomPaperPreflash));
                OnPropertyChanged(nameof(DarkroomPaperPreflashPercent));
                OnPropertyChanged(nameof(DarkroomBwToning));
                OnPropertyChanged(nameof(DarkroomBwToningIndex));
                OnPropertyChanged(nameof(DarkroomPaperBaseDisplayRgb));
            }
            OnPropertyChanged(nameof(RenderSettingsSummary));
            OnPropertyChanged(nameof(EnlargerTimerSecondsText));
            OnPropertyChanged(nameof(EnlargerTimerSeconds));
            OnPropertyChanged(nameof(EnlargerStopsReadoutText));
            OnPropertyChanged(nameof(EnlargerExposureStops));
            OnPropertyChanged(nameof(EnlargerYellowCc));
            OnPropertyChanged(nameof(EnlargerMagentaCc));
            OnPropertyChanged(nameof(EnlargerCyanCc));
            OnPropertyChanged(nameof(LampStopMinimum));
            OnPropertyChanged(nameof(LampStopMaximum));
            OnPropertyChanged(nameof(EnlargerAdditiveR));
            OnPropertyChanged(nameof(EnlargerAdditiveG));
            OnPropertyChanged(nameof(EnlargerAdditiveB));
        }
        finally { _notifyingPaper = false; }
        RefreshDarkroomTools();
    }
}
