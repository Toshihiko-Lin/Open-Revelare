using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.Views;

internal sealed partial class UpdateDialog : Window
{
    private readonly Updater.UpdateInfo _info;
    private readonly Func<UpdateDialog, string, Task<UpdateInstallResult?>> _install;
    private CancellationTokenSource? _download;
    private bool _installing;
    private bool _closeAfterDownload;
    private bool _preferMirror;
    private string? _packagePath;

    public UpdateDialog(Updater.UpdateInfo info, string currentVersion,
        Func<UpdateDialog, string, Task<UpdateInstallResult?>> install)
    {
        InitializeComponent();
        _info = info;
        _install = install;
        VersionText.Text = string.IsNullOrWhiteSpace(info.ReleaseDate)
            ? Loc.F($"OpenRevelare {info.Version} · 当前 {currentVersion}")
            : Loc.F($"OpenRevelare {info.Version}（{info.ReleaseDate}） · 当前 {currentVersion}");
        ChangelogScroll.IsVisible = !string.IsNullOrWhiteSpace(info.Changelog);
        ChangelogText.Text = info.Changelog;
        ShowReady();
    }

    private void ShowReady()
    {
        _preferMirror = false;
        if (_info.CanAutoUpdate) SetStatus("");
        else SetStatus(new[] { _info.PrimarySource, _info.MirrorSource }.Any(source => !string.IsNullOrEmpty(source?.AssetUrl))
            ? Loc.T("此版本未附带 SHA-256 校验文件，请前往浏览器手动下载。")
            : Loc.T("发布中没有适用于此平台的安装包，请在浏览器中查看发布页面。"));

        CloseButton.Content = Loc.T("稍后再说");
        PrimaryButton.Content = _info.CanAutoUpdate ? Loc.T("立即更新") : Loc.T("前往下载");
        MirrorButton.Content = _info.CanAutoUpdate ? Loc.T("国内镜像更新") : Loc.T("国内镜像下载");
        SetActions(close: true, browser: _info.CanAutoUpdate, primary: true, mirror:
            _info.CanAutoUpdate ? _info.HasMirrorAutoUpdate : _info.MirrorDownloadUrl.Length > 0);
    }

    private void ShowRetry(string message)
    {
        SetStatus(message);
        CloseButton.Content = Loc.T("关闭");
        PrimaryButton.Content = Loc.T("重试");
        SetActions(close: true, browser: true, primary: true, mirror: _info.HasMirrorAutoUpdate);
        PrimaryButton.Focus();
    }

    private void SetActions(bool close = false, bool browser = false, bool primary = false,
        bool mirror = false, bool cancel = false, bool folder = false)
    {
        CloseButton.IsVisible = CloseButton.IsCancel = close;
        BrowserButton.IsVisible = browser;
        PrimaryButton.IsVisible = primary;
        MirrorButton.IsVisible = mirror;
        CancelButton.IsVisible = cancel || _installing;
        CancelButton.IsEnabled = CancelButton.IsCancel = cancel;
        FolderButton.IsVisible = folder;
    }

    private void SetStatus(string message, bool progress = false, double? percent = null)
    {
        StatusPanel.IsVisible = message.Length > 0;
        StatusText.Text = message;
        DownloadProgress.IsVisible = progress;
        DownloadProgress.IsIndeterminate = progress && percent is null;
        DownloadProgress.Value = percent ?? 0;
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    private void OnCancelClick(object? sender, RoutedEventArgs e) => _download?.Cancel();
    private void OnBrowserClick(object? sender, RoutedEventArgs e) => Updater.OpenUrl(_info.DownloadUrl);

    private async void OnPrimaryClick(object? sender, RoutedEventArgs e)
    {
        if (_info.CanAutoUpdate) await UpdateAsync(_preferMirror);
        else { Updater.OpenUrl(_info.DownloadUrl); Close(); }
    }

    private async void OnMirrorClick(object? sender, RoutedEventArgs e)
    {
        if (_info.CanAutoUpdate) await UpdateAsync(preferMirror: true);
        else { Updater.OpenUrl(_info.MirrorDownloadUrl); Close(); }
    }

    private void OnFolderClick(object? sender, RoutedEventArgs e)
    {
        if (Path.GetDirectoryName(_packagePath) is not { } directory) return;
        try { using var process = Process.Start(ShellFolderLauncher.Create(directory)); }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            SetStatus(Loc.T("无法打开安装包所在的文件夹。"));
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_installing) e.Cancel = true;
        else if (_download is { } active)
        {
            e.Cancel = true;
            _closeAfterDownload = true;
            active.Cancel();
        }
        base.OnClosing(e);
    }

    private async Task UpdateAsync(bool preferMirror)
    {
        if (_download is not null || _installing) return;
        _preferMirror = preferMirror;
        string packagePath;
        using (var download = new CancellationTokenSource())
        {
            _download = download;
            SetStatus(Loc.T("正在获取 SHA-256 校验文件…"), progress: true);
            SetActions(cancel: true);
            CancelButton.Focus();
            var progress = new Progress<UpdateDownloadProgress>(report =>
            {
                if (_download == download && !download.IsCancellationRequested) ShowProgress(report);
            });
            try
            {
                packagePath = await Updater.DownloadAndVerifyAsync(_info, preferMirror, progress, download.Token);
                download.Token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (download.IsCancellationRequested)
            {
                if (!_closeAfterDownload) ShowReady();
                return;
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                if (!_closeAfterDownload) ShowRetry(DownloadError(ex));
                return;
            }
            finally
            {
                _download = null;
                if (_closeAfterDownload) Close();
            }
        }

        _installing = true;
        SetStatus(Loc.T("校验通过，正在准备安装…"), progress: true);
        SetActions();
        UpdateInstallResult? result;
        try { result = await _install(this, packagePath); }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            ShowRetry(Loc.F($"无法启动安装程序。{ex.Message}"));
            return;
        }
        finally
        {
            _installing = false;
            CancelButton.IsVisible = false;
        }

        if (result is null) ShowRetry(Loc.T("已暂停更新。请保存工程后重试。"));
        else if (result.Outcome == UpdateInstallOutcome.LaunchedAndShouldExit) Close();
        else if (result.Outcome == UpdateInstallOutcome.UserCancelled) ShowRetry(result.Message);
        else
        {
            _packagePath = result.PackagePath;
            PackagePathText.Text = _packagePath;
            PackagePathText.IsVisible = true;
            SetStatus(result.Message);
            CloseButton.Content = Loc.T("关闭");
            SetActions(close: true, folder: true);
            FolderButton.Focus();
        }
    }

    private static string DownloadError(Exception ex)
    {
        if (ex.InnerException is AggregateException errors && errors.InnerExceptions
            .Select(failure => failure.InnerException).OfType<InvalidDataException>().FirstOrDefault() is { } invalid)
            return invalid.Message;
        return Loc.T("无法下载并校验更新。请重试或使用浏览器下载。");
    }

    private void ShowProgress(UpdateDownloadProgress progress)
    {
        switch (progress.Stage)
        {
            case UpdateDownloadStage.FetchingChecksum:
                SetStatus(Loc.F($"正在从 {progress.SourceName} 获取 SHA-256 校验文件…"), progress: true);
                break;
            case UpdateDownloadStage.Verifying:
                SetStatus(Loc.T("正在校验 SHA-256 完整性…"), progress: true);
                break;
            case UpdateDownloadStage.Downloading:
                const double mb = 1024 * 1024;
                double downloaded = progress.BytesDownloaded / mb;
                string amount = progress.TotalBytes is > 0
                    ? Loc.F($"{downloaded:F1} / {progress.TotalBytes.Value / mb:F1} MB")
                    : Loc.F($"{downloaded:F1} MB");
                string message = progress.BytesPerSecond is double speed
                    ? Loc.F($"正在从 {progress.SourceName} 下载（{amount}，{speed / mb:F1} MB/s）…")
                    : Loc.F($"正在从 {progress.SourceName} 下载（{amount}）…");
                SetStatus(message, progress: true, percent: progress.TotalBytes is > 0
                    ? Math.Min(100, 100.0 * progress.BytesDownloaded / progress.TotalBytes.Value) : null);
                break;
        }
    }
}
