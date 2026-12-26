using CommunityToolkit.Mvvm.ComponentModel;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.ViewModels;

public partial class MainViewModel
{
    public const int CurrentOnboardingVersion = 2;
    [ObservableProperty] private bool _showWelcome20;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanGoBackOnboarding), nameof(IsLastOnboardingStep))]
    private bool _isOnboardingActive;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanGoBackOnboarding), nameof(IsLastOnboardingStep))]
    private int _onboardingStep;
    public int TotalOnboardingSteps => 5;
    public bool CanGoBackOnboarding => IsOnboardingActive && OnboardingStep > 1;
    public bool IsLastOnboardingStep => IsOnboardingActive && OnboardingStep >= TotalOnboardingSteps;
    public void CheckOnboardingOnStartup() => ShowWelcome20 = Settings.Current.OnboardingVersion < CurrentOnboardingVersion;
    private bool _rememberWelcome = true;
    public void StartOnboardingTour(bool remember = true)
    {
        ShowWelcome20 = false;
        _rememberWelcome = remember;
        IsOnboardingActive = true;
        OnboardingStep = 1;
    }
    public void NextOnboardingStep()
    {
        if (IsLastOnboardingStep) CompleteOnboarding();
        else if (IsOnboardingActive) OnboardingStep++;
    }
    public void PreviousOnboardingStep() { if (CanGoBackOnboarding) OnboardingStep--; }
    public void CompleteOnboarding()
    {
        ShowWelcome20 = IsOnboardingActive = false;
        OnboardingStep = 0;
        if (!_rememberWelcome) return;
        Settings.Current.OnboardingVersion = CurrentOnboardingVersion;
        Settings.Save();
    }
    public void DismissWelcome20(bool remember = true)
    {
        _rememberWelcome = remember;
        CompleteOnboarding();
    }
}
