using OpenRevelare.Core;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.ViewModels;

public partial class MainViewModel
{
    public string CompareBeforeHint => Loc.T("查看调色前 / 调色后（\\ 切换，按住 \\ 临时预览）");

    public string StandardContextSummary
    {
        get
        {
            string stock = Notes.FilmStock.Trim();
            if (stock.Length == 0) stock = FilmTypeIndex switch
            {
                1 => Loc.T("彩色正片"),
                2 => Loc.T("黑白负片"),
                3 => Loc.T("黑白正片"),
                _ => Loc.T("彩色负片"),
            };
            string space = CurrentOutputSpace.Name == "DisplayP3" ? "Display P3" : CurrentOutputSpace.Name;
            bool calibrated = !NeedsRecalibration && (IsPositiveFilm ? _positiveCalibrated : HasAnalyzedCalibration);
            string[] parts = [stock, Notes.Format.Trim(), calibrated ? Loc.T("已校准") : "", space];
            return string.Join(" · ", parts.Where(part => part.Length > 0));
        }
    }

    private enum BalanceZone { Shadows, Midtones, Highlights }
    private BalanceZone _balanceZone;
    private double[] ActiveBalance => _balanceZone switch
    {
        BalanceZone.Shadows => _modernSettings.ColorBalanceShadows,
        BalanceZone.Midtones => _modernSettings.ColorBalanceMidtones,
        _ => _modernSettings.ColorBalanceHighlights,
    };

    public bool BalanceShadowsSelected { get => _balanceZone == BalanceZone.Shadows; set { if (value) SelectBalanceZone(BalanceZone.Shadows); } }
    public bool BalanceMidtonesSelected { get => _balanceZone == BalanceZone.Midtones; set { if (value) SelectBalanceZone(BalanceZone.Midtones); } }
    public bool BalanceHighlightsSelected { get => _balanceZone == BalanceZone.Highlights; set { if (value) SelectBalanceZone(BalanceZone.Highlights); } }
    public bool HasShadowsBalance => ModernModeSettings.HasShift(_modernSettings.ColorBalanceShadows);
    public bool HasMidtonesBalance => ModernModeSettings.HasShift(_modernSettings.ColorBalanceMidtones);
    public bool HasHighlightsBalance => ModernModeSettings.HasShift(_modernSettings.ColorBalanceHighlights);
    public bool HasColorBalance => _modernSettings.HasColorBalance;
    public bool HasActiveBalance => ModernModeSettings.HasShift(ActiveBalance);
    public double BalanceWarmth { get => ActiveBalance[0] * 100; set => SetBalance(0, value); }
    public double BalanceTint { get => ActiveBalance[1] * 100; set => SetBalance(1, value); }

    private void SelectBalanceZone(BalanceZone zone)
    {
        if (_balanceZone == zone) return;
        CommitUndo();
        _balanceZone = zone;
        OnPropertyChanged(nameof(BalanceShadowsSelected));
        OnPropertyChanged(nameof(BalanceMidtonesSelected));
        OnPropertyChanged(nameof(BalanceHighlightsSelected));
        NotifyBalance();
    }

    private void NotifyBalance()
    {
        OnPropertyChanged(nameof(BalanceWarmth));
        OnPropertyChanged(nameof(BalanceTint));
        OnPropertyChanged(nameof(HasActiveBalance));
        OnPropertyChanged(nameof(HasColorBalance));
        OnPropertyChanged(nameof(HasShadowsBalance));
        OnPropertyChanged(nameof(HasMidtonesBalance));
        OnPropertyChanged(nameof(HasHighlightsBalance));
    }

    private void SetBalance(int axis, double value)
    {
        if (!double.IsFinite(value) || !ShowStandardFinish || Monochrome) return;
        double amount = Math.Clamp(value / 100, -1, 1);
        if (ActiveBalance[axis] == amount) return;
        ActiveBalance[axis] = amount;
        NotifyBalance();
        ScheduleRender(singleFrameEdit: true);
    }

    public void ResetColorBalance(bool activeOnly = false)
    {
        if (!ShowStandardFinish || Monochrome || !(activeOnly ? HasActiveBalance : HasColorBalance)) return;
        CommitUndo();
        if (activeOnly) Array.Clear(ActiveBalance);
        else _modernSettings.ResetColorBalance();
        NotifyBalance();
        ScheduleRender(singleFrameEdit: true);
        CommitUndo();
    }
}
