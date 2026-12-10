using OpenRevelare.Gui.Services;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class UpdateInstallerTests
{
    [Theory]
    [InlineData(false, @"C:\Program Files\OpenRevelare\", null)]
    [InlineData(true, @" C:\Users\Install Here\OpenRevelare\ ", @"/DIR=C:\Users\Install Here\OpenRevelare")]
    [InlineData(true, @"\server\share\OpenRevelare\", @"/DIR=\server\share\OpenRevelare")]
    [InlineData(true, @"D:\", "/DIR=D:/")]
    [InlineData(true, " ", null)]
    public void Windows_arguments_apply_to_silent_overlay_and_only_pin_per_user_install_dir(
        bool perUser, string? installDir, string? expectedDir)
    {
        var args = UpdateInstaller.BuildWindowsInstallerArguments(perUser, installDir);
        Assert.Equal(new[] { "/SILENT", "/SUPPRESSMSGBOXES", "/CLOSEAPPLICATIONS", "/FORCECLOSEAPPLICATIONS",
            "/NORESTART", "/SP-", "/AUTOUPDATE=1" }, args.Take(7));
        Assert.Equal(perUser, args.Contains("/CURRENTUSER"));
        Assert.Equal(expectedDir, args.SingleOrDefault(argument => argument.StartsWith("/DIR=", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(@"/DIR=C:\Program Files\OpenRevelare", "\"/DIR=C:\\Program Files\\OpenRevelare\"")]
    [InlineData(@"C:\a b\", "\"C:\\a b\\\\\"")]
    [InlineData("a\\\"b", "\"a\\\\\\\"b\"")]
    [InlineData(@"C:\plain\", @"C:\plain\")]
    [InlineData("", "\"\"")]
    [InlineData("value\twith-tab", "\"value\twith-tab\"")]
    public void Windows_argument_formatting_handles_quotes_whitespace_and_trailing_separators(string arg, string formatted)
    {
        Assert.Equal($"/SILENT {formatted} /AUTOUPDATE=1", UpdateInstaller.FormatWindowsArguments(["/SILENT", arg, "/AUTOUPDATE=1"]));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\OpenRevelare\\\"", "c:/program files/openrevelare/", true)]
    [InlineData("C:/openrevelare/old", @"C:\OpenRevelare", false)]
    [InlineData("", @"C:\OpenRevelare", false)]
    public void Registry_install_location_comparison_is_case_and_separator_insensitive(string registered, string running, bool match)
    {
        Assert.Equal(match, UpdateInstaller.WindowsInstallPathMatches(registered, running));
    }

    [Theory]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, true, true, true)]
    public void Linux_replacement_requires_an_existing_appimage_in_a_writable_directory(
        bool appImageEnvironment, bool exists, bool writable, bool applicable)
    {
        string directory = Path.GetFullPath(Path.GetTempPath());
        string appImage = Path.Combine(directory, "Open Revelare's $build.AppImage");
        string? target = UpdateInstaller.GetLinuxReplacementTarget(appImageEnvironment ? appImage : null,
            path => path == appImage && exists,
            path => path == Path.GetDirectoryName(appImage) && writable);
        Assert.Equal(applicable ? appImage : null, target);
    }

    [Fact]
    public void Linux_helper_waits_for_old_pid_and_relaunches_with_a_clean_environment()
    {
        string script = UpdateInstaller.BuildLinuxRelaunchScript();
        Assert.DoesNotContain('\r', script);
        AssertInOrder(script, "kill -0 \"$OPENREVELARE_OLD_PID\"", "-lt 75", "sleep 0.2",
            "unset APPIMAGE APPDIR ARGV0 OWD LD_LIBRARY_PATH",
            "nohup \"$OPENREVELARE_TARGET_APP\" >/dev/null 2>&1 </dev/null &");
    }

    [Theory]
    [InlineData("/Applications/Open Revelare.app/Contents/MacOS/", "/Applications/Open Revelare.app")]
    [InlineData("/OpenRevelare.app/Contents/MacOS", "/OpenRevelare.app")]
    [InlineData("/Applications/OpenRevelare.app/Contents/Resources", null)]
    [InlineData("/tmp/OpenRevelare/Contents/MacOS", null)]
    [InlineData("/tmp/bin/osx-arm64/publish/", null)]
    public void Mac_bundle_resolution_requires_contents_macos(string directory, string? bundle)
    {
        Assert.Equal(bundle, UpdateInstaller.TryResolveMacAppBundlePath(directory));
    }

    [Theory]
    [InlineData("/Applications/OpenRevelare.app", true, true, true)]
    [InlineData("/Applications/OpenRevelare.app", false, true, false)]
    [InlineData("/Applications/OpenRevelare.app", true, false, false)]
    [InlineData("/Volumes/Update/OpenRevelare.app", true, true, false)]
    [InlineData("/volumes/Update/OpenRevelare.app", true, true, false)]
    [InlineData("/private/var/folders/a/apptRanslocation/123/d/OpenRevelare.app", true, true, false)]
    [InlineData("/Applications/not-a-bundle", true, true, false)]
    [InlineData(null, true, true, false)]
    public void Mac_replacement_requires_a_real_bundle_and_two_writable_directories(
        string? bundle, bool parentWritable, bool bundleWritable, bool applicable)
    {
        Assert.Equal(applicable, UpdateInstaller.CanAutoReplaceMacApp(bundle, path => path == bundle ? bundleWritable : parentWritable));
    }

    [Fact]
    public void Mac_helper_mounts_backs_up_rolls_back_and_relaunches_using_quoted_environment_paths()
    {
        string script = UpdateInstaller.BuildMacOsUpdateScript();
        Assert.DoesNotContain('\r', script);
        Assert.Contains("trap cleanup EXIT", script);
        Assert.Contains("hdiutil detach \"$MOUNT_DIR\" -quiet", script);
        Assert.Contains("open \"$OPENREVELARE_DMG_PATH\"", script);
        Assert.Contains("rm -rf \"$OPENREVELARE_TARGET_APP\" && mv \"$BACKUP_APP\" \"$OPENREVELARE_TARGET_APP\"", script);
        AssertInOrder(script, "kill -0 \"$OPENREVELARE_OLD_PID\"", "-lt 100", "sleep 0.2", "mktemp -d",
            "hdiutil attach \"$OPENREVELARE_DMG_PATH\" -nobrowse -readonly -mountpoint \"$MOUNT_DIR\"",
            "${OPENREVELARE_APP_NAME:-OpenRevelare.app}", "\"$MOUNT_DIR\"/*.app",
            "mv \"$OPENREVELARE_TARGET_APP\" \"$BACKUP_APP\"", "ditto \"$SOURCE_APP\" \"$OPENREVELARE_TARGET_APP\"",
            "restore\n    manual_install", "rm -rf \"$BACKUP_APP\"", "xattr -dr com.apple.quarantine", "unmount\nopen -n",
            "\"$OPENREVELARE_TARGET_APP\"");
    }

    private static void AssertInOrder(string script, params string[] steps)
    {
        int start = 0;
        foreach (string step in steps)
        {
            int index = script.IndexOf(step, start, StringComparison.Ordinal);
            Assert.True(index >= start, $"Missing step after index {start}: {step}");
            start = index + step.Length;
        }
    }
}
