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
    public void StartOnboardingTour()
    {
        ShowWelcome20 = false;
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
        Settings.Current.OnboardingVersion = CurrentOnboardingVersion;
        Settings.Save();
    }
    public void DismissWelcome20() => CompleteOnboarding();
}
