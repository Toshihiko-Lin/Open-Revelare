using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using OpenRevelare.Core;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;

namespace OpenRevelare.Gui;

public partial class App : Avalonia.Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Services.WindowLayout.Register();
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
            window.Classes.Set("reducedMotion", MotionPreferences.IsReducedMotionEnabled()));
    }

    /// <summary>Apply the persisted light/dark theme preference to the whole app.</summary>
    public static void ApplyTheme(string? theme = null)
    {
        theme ??= Services.Settings.Current.Theme;
        if (Current is not null)
            Current.RequestedThemeVariant = theme == "light"
                ? Avalonia.Styling.ThemeVariant.Light
                : Avalonia.Styling.ThemeVariant.Dark;
    }

    /// <summary>
    /// Repaint the photo backdrop (预览区右键 → 背景色). Unlike every other colour this one is
    /// NOT in the theme dictionaries — the surround a negative is judged against is a viewing
    /// condition the user picks, so it must survive a light/dark switch. Overwriting the
    /// app-level <c>ViewerBrush</c> works because the preview binds it with DynamicResource.
    /// </summary>
    public static void ApplyViewerBackground(string? hex = null)
    {
        hex ??= Services.Settings.Current.ViewerBackground;
        if (Current is null) return;
        try
        {
            Current.Resources["ViewerBrush"] =
                new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(hex));
        }
        catch (FormatException) { /* a hand-edited settings.json → keep the current backdrop */ }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Services.Loc.Apply();       // language first: the main window resolves its text as it loads
        ApplyTheme();               // honour the saved theme before the window shows
        ApplyViewerBackground();    // …and the saved photo backdrop
        if (Environment.GetEnvironmentVariable("OPENREVELARE_GPU") is null)
            OpenRevelare.Core.GpuAcceleration.Mode = Services.Settings.Current.GpuMode;
        // Supply the session DNG cache and temporary storage to Core. Caching pays for the
        // Adobe round trip once per frame and makes region decoding possible on that backend.
        RawDecode.ConfigureHost(new RawDecodeHostOptions(new GuiLinearDngCache(), new GuiRawTempDirectoryProvider()));
        _ = Task.Run(Services.DngCache.SweepConfiguredRoot);
        _ = Task.Run(Services.AppTempStorage.Default.SweepOrphans);
        _ = Task.Run(() => Services.PureNegComponent.CleanupOldVersions());
        Services.PureNegComponent.RegisterMaskRepair();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // A requested shutdown can be cancelled by a failed save. Dispose session resources
            // only at Exit, after the window's asynchronous save/recovery flow has approved it.
            var vm = new MainViewModel();
            desktop.ShutdownRequested += (_, e) =>
            {
                if (desktop.MainWindow is MainWindow { CloseApproved: false } window)
                {
                    e.Cancel = true;
                    window.Close();
                }
            };
            desktop.Exit += (_, _) =>
            {
                vm.Dispose();
                OpenRevelare.Core.GpuAcceleration.ReleaseResources();
                Services.DngCache.Cleanup();
            };
            desktop.MainWindow = new MainWindow { DataContext = vm };

            // Optional startup files: `OpenRevelare.Gui <path> [<path> …]` opens them as a roll
            // (double-click association, or headless verification). Deferred so the window shows first.
            // A .ncproj argument REOPENS that roll instead — it is a project, not a negative, and
            // handing it to the decoder would just fail.
            var startFiles = (desktop.Args ?? Array.Empty<string>()).Where(File.Exists).ToList();
            string? startProject = startFiles.FirstOrDefault(
                f => string.Equals(Path.GetExtension(f), ".ncproj", StringComparison.OrdinalIgnoreCase));
            // A roll named on the command line goes straight to 修片; otherwise the session starts
            // on the wall (the view model's default), which only needs its cards loaded.
            if (startProject is not null)
                Dispatcher.UIThread.Post(async () =>
                {
                    await vm.OpenProjectAsync(startProject);
                    vm.EnterDevelop();
                });
            else if (startFiles.Count > 0)
                Dispatcher.UIThread.Post(async () =>
                {
                    // Straight in, no dialog. The roll-level TIFF question that used to have to
                    // be answered first is gone: TiffInputDetector reads what the file declares,
                    // and the preview offers a correction if it had to fall back on convention.
                    await vm.LoadRollAsync(startFiles);
                    vm.EnterDevelop();
                });
            else
                Dispatcher.UIThread.Post(async () => await vm.EnterLibraryAsync());
        }

        base.OnFrameworkInitializationCompleted();
    }

    private sealed class GuiLinearDngCache : ILinearDngCache
    {
        public string? GetOrConvert(string sourcePath, Action<string> convert)
            => Services.DngCache.GetOrConvert(sourcePath, convert);
    }

    private sealed class GuiRawTempDirectoryProvider : IRawTempDirectoryProvider
    {
        public DirectoryInfo CreateWorkspace(string prefix)
            => Services.AppTempStorage.Default.CreateWorkspace(prefix);
    }
}

public static class MotionPreferences
{
    private const uint SpiGetClientAreaAnimation = 0x1042;

    public static bool IsReducedMotionEnabled()
    {
        if (Environment.GetEnvironmentVariable("OPENREVELARE_REDUCED_MOTION") == "1") return true;
        bool animationsEnabled = true;
        return OperatingSystem.IsWindows() &&
               SystemParametersInfo(SpiGetClientAreaAnimation, 0, ref animationsEnabled, 0) && !animationsEnabled;
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static extern bool SystemParametersInfo(uint action, uint param, ref bool value, uint flags);
}
