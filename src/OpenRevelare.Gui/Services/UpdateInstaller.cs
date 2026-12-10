using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Security;
using System.Text;
using Microsoft.Win32;

namespace OpenRevelare.Gui.Services;

public enum UpdateInstallOutcome
{
    /// <summary>The caller should exit so the update can complete.</summary>
    LaunchedAndShouldExit,
    /// <summary>The OS elevation prompt was cancelled.</summary>
    UserCancelled,
    /// <summary>The verified package is available for manual installation.</summary>
    ManualActionRequired,
}

public sealed record UpdateInstallResult(UpdateInstallOutcome Outcome, string Message, string PackagePath);

internal static class UpdateInstaller
{
    private const int ErrorCancelled = 1223;
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{D6F99E4A-7603-4982-AEA8-11133A9F94AE}_is1";
    private static Mutex? _windowsExitGate;

    /// <summary>Hands off a package already verified by the updater after the project has been saved.</summary>
    internal static UpdateInstallResult Launch(string verifiedPackagePath)
    {
        if (OperatingSystem.IsWindows()) return LaunchWindows(verifiedPackagePath);
        if (OperatingSystem.IsLinux()) return LaunchLinux(verifiedPackagePath);
        if (OperatingSystem.IsMacOS()) return LaunchMacOs(verifiedPackagePath);
        return Manual(verifiedPackagePath, Loc.T("已下载并校验安装包，请手动安装。"));
    }

    internal static IReadOnlyList<string> BuildWindowsInstallerArguments(bool isPerUserInstall, string? currentInstallDir)
    {
        var args = new List<string>
        {
            "/SILENT", "/SUPPRESSMSGBOXES", "/CLOSEAPPLICATIONS", "/FORCECLOSEAPPLICATIONS",
            "/NORESTART", "/SP-", "/AUTOUPDATE=1",
        };
        if (isPerUserInstall)
        {
            args.Add("/CURRENTUSER");
            if (!string.IsNullOrWhiteSpace(currentInstallDir))
            {
                string dir = currentInstallDir.Trim().TrimEnd('\\', '/');
                // A drive root needs its separator to remain an absolute path.
                if (dir.Length == 2 && dir[1] == ':') dir += '/';
                if (dir.Length > 0) args.Add("/DIR=" + dir);
            }
        }
        return args;
    }

    internal static string FormatWindowsArguments(IEnumerable<string> args) => string.Join(' ', args.Select(Quote));

    private static string Quote(string arg)
    {
        if (arg.Length > 0 && !arg.Any(c => char.IsWhiteSpace(c) || c == '"')) return arg;
        var quoted = new StringBuilder().Append('"');
        int backslashes = 0;
        foreach (char c in arg)
        {
            if (c == '\\') { backslashes++; continue; }
            // Backslashes are literal except immediately before a quote.
            quoted.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes).Append(c);
            backslashes = 0;
        }
        return quoted.Append('\\', backslashes * 2).Append('"').ToString();
    }

    [SupportedOSPlatform("windows")]
    private static UpdateInstallResult LaunchWindows(string packagePath)
    {
        string installDir = AppContext.BaseDirectory;
        bool perUser = RegistryMatches(RegistryHive.CurrentUser, installDir) &&
            !RegistryMatches(RegistryHive.LocalMachine, installDir);
        var args = BuildWindowsInstallerArguments(perUser, installDir).ToList();
        if (!perUser) args.Add("/ALLUSERS");

        // SetupLdr can start before Inno asks for elevation. The script signals readiness after
        // elevation and waits on this gate until Windows closes the app's handles at process exit.
        string gateName = $"OpenRevelare.Update.{Guid.NewGuid():N}";
        args.Add("/AUTOUPDATEGATE=" + gateName);
        var gate = new Mutex(false, gateName);
        try
        {
            using var process = Start(new ProcessStartInfo(packagePath)
            {
                UseShellExecute = true,
                Arguments = FormatWindowsArguments(args),
            });
            var clock = Stopwatch.StartNew();
            do
            {
                if (process.WaitForExit(100))
                {
                    // Inno itself returns code 2 when its internal elevation prompt is cancelled.
                    if (process.ExitCode is 2 or ErrorCancelled) return WindowsCancelled(packagePath);
                    throw new IOException(Loc.F($"安装程序未能启动（退出代码 {process.ExitCode}）。"));
                }
                if (WindowsInstallerReady(gateName + ".Ready"))
                {
                    _windowsExitGate = gate;
                    return Launched(packagePath);
                }
            } while (clock.Elapsed < TimeSpan.FromMinutes(3));

            throw new IOException(Loc.T("等待安装程序启动超时。"));
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return WindowsCancelled(packagePath);
        }
        finally
        {
            if (!ReferenceEquals(_windowsExitGate, gate)) gate.Dispose();
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool WindowsInstallerReady(string name)
    {
        try
        {
            if (!Mutex.TryOpenExisting(name, out var ready)) return false;
            ready.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            // The mutex exists even when the UAC prompt was approved with another account.
            return true;
        }
    }

    private static UpdateInstallResult WindowsCancelled(string packagePath) => new(UpdateInstallOutcome.UserCancelled,
        Loc.T("已取消安装授权。校验通过的安装包可供重试。"), packagePath);

    [SupportedOSPlatform("windows")]
    private static bool RegistryMatches(RegistryHive hive, string installDir)
    {
        foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var key = root.OpenSubKey(UninstallKey);
                if (key?.GetValue("InstallLocation") is string location && WindowsInstallPathMatches(location, installDir))
                    return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException) { }
        }
        return false;
    }

    internal static bool WindowsInstallPathMatches(string location, string installDir) =>
        !string.IsNullOrWhiteSpace(location) && Normalize(location).Equals(Normalize(installDir), StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string path) => path.Trim().Trim('"').Replace('/', '\\').TrimEnd('\\');

    internal static string? GetLinuxReplacementTarget(string? appImage, Func<string, bool> fileExists,
        Func<string, bool> isDirectoryWritable) =>
        appImage is { Length: > 0 } && Path.IsPathFullyQualified(appImage) && fileExists(appImage) &&
        Path.GetDirectoryName(appImage) is { } directory && isDirectoryWritable(directory) ? appImage : null;

    [SupportedOSPlatform("linux")]
    private static UpdateInstallResult LaunchLinux(string packagePath)
    {
        string? target = GetLinuxReplacementTarget(Environment.GetEnvironmentVariable("APPIMAGE"), File.Exists, CanWriteDirectory);
        if (target is null) return ManualAppImage(packagePath);
        string directory = Path.GetDirectoryName(target)!;
        string staged = Path.Combine(directory, $".{Path.GetFileName(target)}.update.{Guid.NewGuid():N}.tmp");
        try
        {
            try
            {
                File.Copy(packagePath, staged);
                File.SetUnixFileMode(staged, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { return ManualAppImage(packagePath); }

            var start = UnixHelper(directory, target, "-c", BuildLinuxRelaunchScript());
            foreach (string name in new[] { "APPIMAGE", "APPDIR", "ARGV0", "OWD", "LD_LIBRARY_PATH" })
                start.Environment.Remove(name);
            // The helper waits for our PID. Start it before replacing the image so a launch
            // failure leaves the installed file intact.
            using var helper = Start(start);
            try { File.Move(staged, target, overwrite: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                try { helper.Kill(); }
                catch (Exception stopError) when (stopError is InvalidOperationException or Win32Exception) { }
                return ManualAppImage(packagePath);
            }
            return Launched(packagePath);
        }
        finally { DeleteTemporaryFile(staged); }
    }

    private static UpdateInstallResult ManualAppImage(string packagePath) => Manual(packagePath,
        Loc.T("已下载并校验 AppImage。请为新文件添加可执行权限，然后手动替换旧文件。"));

    internal static string BuildLinuxRelaunchScript() => """
        trap '' HUP
        exec </dev/null >/dev/null 2>&1
        i=0
        while kill -0 "$OPENREVELARE_OLD_PID" 2>/dev/null; do
            [ "$i" -lt 75 ] || exit 1
            sleep 0.2
            i=$((i + 1))
        done
        unset APPIMAGE APPDIR ARGV0 OWD LD_LIBRARY_PATH
        nohup "$OPENREVELARE_TARGET_APP" >/dev/null 2>&1 </dev/null &
        """.ReplaceLineEndings("\n");

    internal static string? TryResolveMacAppBundlePath(string baseDirectory)
    {
        const string suffix = "/Contents/MacOS";
        string directory = baseDirectory.TrimEnd('/');
        if (!directory.EndsWith(suffix, StringComparison.Ordinal)) return null;
        string bundle = directory[..^suffix.Length];
        return bundle.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ? bundle : null;
    }

    internal static bool CanAutoReplaceMacApp(string? appBundlePath, Func<string, bool> isDirectoryWritable)
    {
        if (appBundlePath is null || !appBundlePath.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ||
            appBundlePath.Contains("/AppTranslocation/", StringComparison.OrdinalIgnoreCase) ||
            appBundlePath.StartsWith("/Volumes/", StringComparison.OrdinalIgnoreCase)) return false;
        int separator = appBundlePath.LastIndexOf('/');
        return separator >= 0 && isDirectoryWritable(appBundlePath[..Math.Max(separator, 1)]) &&
            isDirectoryWritable(appBundlePath);
    }

    [SupportedOSPlatform("macos")]
    private static UpdateInstallResult LaunchMacOs(string packagePath)
    {
        string? bundle = TryResolveMacAppBundlePath(AppContext.BaseDirectory);
        if (bundle is null || !CanAutoReplaceMacApp(bundle, CanWriteDirectory)) return OpenDmg(packagePath);

        string updates = Path.Combine(Settings.DataDir, "updates");
        Directory.CreateDirectory(updates);
        string scriptPath = Path.Combine(updates, "apply-macos-update.sh");
        string staged = Path.Combine(updates, $".apply-macos-update.{Guid.NewGuid():N}.part");
        try
        {
            File.WriteAllText(staged, BuildMacOsUpdateScript());
            File.SetUnixFileMode(staged, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.Move(staged, scriptPath, overwrite: true);
        }
        finally { DeleteTemporaryFile(staged); }

        var start = UnixHelper(updates, bundle, scriptPath);
        start.Environment["OPENREVELARE_DMG_PATH"] = packagePath;
        start.Environment["OPENREVELARE_APP_NAME"] = "OpenRevelare.app";
        using var helper = Start(start);
        return Launched(packagePath);
    }

    private static UpdateInstallResult OpenDmg(string packagePath)
    {
        string message = Loc.T("已下载并校验安装包，请打开磁盘映像，然后将 OpenRevelare 拖入「应用程序」覆盖旧版。");
        try
        {
            using var opened = Start(new ProcessStartInfo("/usr/bin/open")
            {
                UseShellExecute = false,
                ArgumentList = { packagePath },
            });
        }
        catch (Exception ex) when (ex is Win32Exception or IOException) { }
        return Manual(packagePath, message);
    }

    internal static string BuildMacOsUpdateScript() => """
        trap '' HUP
        exec </dev/null >/dev/null 2>&1
        PATH=/usr/bin:/bin:/usr/sbin:/sbin
        export PATH
        i=0
        while kill -0 "$OPENREVELARE_OLD_PID" 2>/dev/null; do
            [ "$i" -lt 100 ] || exit 1
            sleep 0.2
            i=$((i + 1))
        done

        MOUNT_DIR=
        BACKUP_APP="${OPENREVELARE_TARGET_APP}.old.$$"
        MOUNTED=0
        RESTORE=0
        unmount() {
            [ -n "$MOUNT_DIR" ] || return 0
            if [ "$MOUNTED" = 1 ] && hdiutil detach "$MOUNT_DIR" -quiet; then MOUNTED=0; fi
            rmdir "$MOUNT_DIR" 2>/dev/null || true
        }
        restore() {
            if [ "$RESTORE" = 1 ] && [ -e "$BACKUP_APP" ]; then
                rm -rf "$OPENREVELARE_TARGET_APP" && mv "$BACKUP_APP" "$OPENREVELARE_TARGET_APP" && RESTORE=0
            fi
        }
        cleanup() {
            restore
            unmount
        }
        manual_install() {
            unmount
            open "$OPENREVELARE_DMG_PATH"
            exit 1
        }
        trap cleanup EXIT
        trap 'exit 1' INT TERM
        MOUNT_DIR=$(mktemp -d "${TMPDIR:-/tmp}/openrevelare-update.XXXXXX") || manual_install
        hdiutil attach "$OPENREVELARE_DMG_PATH" -nobrowse -readonly -mountpoint "$MOUNT_DIR" >/dev/null || manual_install
        MOUNTED=1

        SOURCE_APP="$MOUNT_DIR/${OPENREVELARE_APP_NAME:-OpenRevelare.app}"
        if [ ! -d "$SOURCE_APP" ]; then
            for candidate in "$MOUNT_DIR"/*.app; do
                if [ -d "$candidate" ]; then SOURCE_APP="$candidate"; break; fi
            done
        fi
        [ -d "$SOURCE_APP" ] || manual_install

        if [ -e "$BACKUP_APP" ] || [ -L "$BACKUP_APP" ]; then manual_install; fi
        RESTORE=1
        mv "$OPENREVELARE_TARGET_APP" "$BACKUP_APP" || manual_install
        if ! ditto "$SOURCE_APP" "$OPENREVELARE_TARGET_APP"; then
            restore
            manual_install
        fi
        RESTORE=0
        rm -rf "$BACKUP_APP"
        xattr -dr com.apple.quarantine "$OPENREVELARE_TARGET_APP" 2>/dev/null || true
        unmount
        open -n "$OPENREVELARE_TARGET_APP"
        """.ReplaceLineEndings("\n");

    private static bool CanWriteDirectory(string directory)
    {
        string probe = Path.Combine(directory, $".openrevelare-write-{Guid.NewGuid():N}");
        try
        {
            using (File.Open(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static void DeleteTemporaryFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static ProcessStartInfo UnixHelper(string directory, string target, params string[] args)
    {
        var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, WorkingDirectory = directory };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        start.Environment["OPENREVELARE_OLD_PID"] = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        start.Environment["OPENREVELARE_TARGET_APP"] = target;
        return start;
    }

    private static Process Start(ProcessStartInfo startInfo) => Process.Start(startInfo) ??
        throw new IOException(Loc.T("无法启动更新程序。"));

    private static UpdateInstallResult Launched(string path) => new(UpdateInstallOutcome.LaunchedAndShouldExit, "", path);
    private static UpdateInstallResult Manual(string path, string message) => new(UpdateInstallOutcome.ManualActionRequired, message, path);
}
