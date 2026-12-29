using System.Collections.Concurrent;

using System.Runtime.CompilerServices;

namespace OpenRevelare.Core;

public readonly record struct LutFileEntry(string FullPath, string Category);

/// <summary>A new external import binds both the exact file and the parsed lattice to its contract.</summary>
public sealed record ExternalPrintContract(string FileSha256, string LatticeSha256, string InputOrigin,
    string OutputOrigin, string Output)
{
    public bool DeriveSdr { get; init; }
    public double MasterPeakNits { get; init; } = 1000;

    internal void Validate(string path, string output)
    {
        static bool Digest(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
        if (MasterPeakNits is not (> 203 and <= 10000) || DeriveSdr && Output != nameof(LutOutputEncoding.Rec2020Pq)
            || string.IsNullOrWhiteSpace(path) || PrintLuts.IsBuiltin(path) || !Digest(FileSha256) || !Digest(LatticeSha256)
            || InputOrigin is not ("header" or "user") || OutputOrigin is not ("header" or "user")
            || Output != output || !Enum.TryParse<LutOutputEncoding>(Output, out var encoding)
            || !Enum.IsDefined(encoding) || encoding == LutOutputEncoding.Unknown || encoding.ToString() != Output)
            throw new InvalidDataException("Invalid external LUT contract.");
    }

    public void Verify(CubeLut lut, string path, string output)
    {
        PrintLuts.RequireCineon(lut);
        Validate(path, output);
        if (Output == nameof(LutOutputEncoding.Rec2020Pq) &&
            (lut.MinimumCode < 0 || lut.MaximumCode > Pq.FromNits((float)MasterPeakNits) + 1e-5f))
            throw new InvalidDataException("PQ lattice exceeds its declared mastering range.");
        if (lut.FileSha256 != FileSha256 || lut.ContentIdentity != LatticeSha256 || lut.ImportError != null
            || (InputOrigin == "header") != lut.HasDeclaredInput
            || (OutputOrigin == "header") != (lut.OutputEncoding != LutOutputEncoding.Unknown)
            || OutputOrigin == "header" && Output != lut.OutputEncoding.ToString())
            throw new InvalidDataException("LUT revision or declaration changed. Relink or import the file again.");
    }
}

/// <summary>A creative transform operates on display codes after the digital rendering transform.</summary>
public sealed record ExternalCreativeLutContract(string FileSha256, string LatticeSha256, string InputOrigin,
    string Input, string OutputOrigin, string Output, double MasterPeakNits = 1000)
{
    public bool AppliesTo(bool hdr) => hdr == (Input == nameof(LutInputEncoding.Rec2020Pq));

    public void Validate(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || PrintLuts.IsBuiltin(path))
            throw new InvalidDataException("Expected an external creative LUT file.");
        ValidateFields();
    }

    private void ValidateFields()
    {
        static bool Digest(string? s) => s is { Length: 64 } && s.All(Uri.IsHexDigit);
        if (!Digest(FileSha256) || !Digest(LatticeSha256)
            || InputOrigin is not ("header" or "user") || OutputOrigin is not ("header" or "user")
            || Input is not ("Rec709" or "Srgb" or "Rec2020Pq")
            || Output is not ("Rec709" or "DciP3" or "Srgb" or "Rec2020Pq"))
            throw new InvalidDataException(CoreText.T("数字电影需要 Rec.709、sRGB 或 Rec.2020 PQ 显示域 LUT。"));
        if ((Input == "Rec2020Pq") != (Output == "Rec2020Pq"))
            throw new InvalidDataException(CoreText.T("创意 LUT 的输入与输出必须同为 SDR 或同为 PQ。"));
        if (Output == "Rec2020Pq" && MasterPeakNits is not (> 203 and <= 10000))
            throw new InvalidDataException("203 < PQ ≤ 10000 nits");
    }

    public void Verify(CubeLut lut, string path)
    {
        Validate(path);
        VerifySnapshot(lut);
    }

    internal void VerifyImport(CubeLut lut)
    {
        ValidateFields();
        VerifySnapshot(lut);
    }

    internal void VerifySnapshot(CubeLut lut)
    {
        if (Output == "Rec2020Pq" && (lut.MinimumCode < 0 || lut.MaximumCode > 1))
            throw new InvalidDataException(CoreText.T("PQ 码值必须在 0 到 1 之间。"));
        if (lut.FileSha256 != FileSha256 || lut.ContentIdentity != LatticeSha256 || lut.ImportError != null
            || (InputOrigin == "header") != lut.HasDeclaredInput
            || lut.HasDeclaredInput && CubeLut.ParseInput(lut.DeclaredInputText!)?.ToString() != Input
            || lut.InputEncodingSource == LutInputEncodingSource.CallerSpecified && lut.InputEncoding.ToString() != Input
            || (OutputOrigin == "header") != (lut.DeclaredOutput != LutOutputEncoding.Unknown)
            || lut.DeclaredOutput != LutOutputEncoding.Unknown && lut.DeclaredOutput.ToString() != Output
            || lut.OutputEncoding != LutOutputEncoding.Unknown && lut.OutputEncoding.ToString() != Output)
            throw new InvalidDataException(CoreText.T("LUT 文件或声明已更改，请重新链接或导入。"));
    }
}

/// <summary>
/// Resolves <see cref="FrameParams.PrintLut"/> paths to loaded cubes, once each.
///
/// A cube is a few hundred kilobytes of text that parses into ~100k floats, and the render path
/// touches it for every frame, every preview and every thumbnail — reloading per call would put
/// file I/O and parsing inside the render loop. Cubes are immutable once loaded and
/// <see cref="CubeLut.Apply"/> only reads, so one instance is safely shared across the parallel
/// render.
///
/// A FAILED LOAD IS CACHED TOO, as a null. Without that, a missing or malformed file would be
/// retried on every frame of a roll — thousands of failed opens, and the same error surfaced
/// thousands of times. The user gets told once, by whoever chose the file.
/// </summary>
public static class PrintLuts
{
    private static readonly ConcurrentDictionary<string, CubeLut?> Cache = new();
    private sealed record Revision(string Path, long Length, long Modified, long Created);
    private static readonly ConditionalWeakTable<CubeLut, Revision> Revisions = new();

    private static Revision RevisionOf(string path)
    {
        var file = new FileInfo(path);
        return new Revision(file.FullName, file.Length, file.LastWriteTimeUtc.Ticks, file.CreationTimeUtc.Ticks);
    }

    /// <summary>Validate a candidate without changing the active render cache. Recovery can be
    /// cancelled or fail later, so parsing must not itself publish a different colour basis.</summary>
    public static CubeLut ReadDetached(string path)
    {
        if (IsBuiltin(path)) return LoadBuiltin(path);
        Revision before = RevisionOf(path);
        CubeLut lut = CubeLut.Load(path);
        if (before != RevisionOf(path)) throw new IOException(CoreText.T("读取期间 LUT 已更改，请重试。"));
        Revisions.Add(lut, before);
        return lut;
    }

    public static LutProbeResult Inspect(string path)
    {
        if (!IsBuiltin(path)) return CubeLut.Inspect(path);
        var stock = PrintStockCatalog.Find(path);
        var result = CubeLut.Probe(path, () => (ResolveRaw(path) ?? LoadBuiltin(path)).Describe());
        return result with { IsBuiltin = true, IsPairedStock = stock != null, Title = stock?.Name ?? result.Title };
    }

    public static bool IsCurrent(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        CubeLut? lut = ResolveRaw(path);
        if (lut is null) return false;
        if (IsBuiltin(path)) return true;
        try { return Revisions.TryGetValue(lut, out var revision) && revision == RevisionOf(path); }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public static void RequireCurrent(string? path)
    {
        if (!IsCurrent(path)) throw new IOException(CoreText.T("LUT 不可用或已更改，请显式重载后重试：") + path);
    }

    /// <summary>
    /// The two stocks embedded in the assembly, keyed by the sentinel projects written before
    /// D-033 store. Kept so those projects open unchanged; new picks come from
    /// <see cref="Bundled"/>, which combines these resources with the shipped folder.
    ///
    /// WHY A SENTINEL AND NOT A PATH. A built-in has no stable path: it lives inside the
    /// assembly, and the assembly moves with the install. Storing one would make a project
    /// unopenable on another machine — exactly the failure the picker already works around for
    /// user cubes ("文件缺失"). A sentinel names the stock rather than a location, so a roll
    /// calibrated here renders the same anywhere the app is installed.
    ///
    /// The leading ':' cannot begin a real path on either platform, so a sentinel can never
    /// collide with a file the user picked, and older projects — which only ever stored real
    /// paths — are unaffected.
    /// </summary>
    public static readonly IReadOnlyList<(string Id, string Name)> Builtins = new[]
    {
        (":kodak-2383",      "Rec709 Kodak 2383 D65"),
        (":fujifilm-3513di", "Rec709 Fujifilm 3513DI D65"),
    };

    /// <summary>
    /// Prefix of the sentinel a project stores for a cube in the shipped folder:
    /// <c>:luts/Rec709 Kodak 2383 D65.cube</c>. Same reasoning as the embedded sentinels — the
    /// folder moves with the install, so the project names the file, not the location.
    /// </summary>
    public const string BundledPrefix = ":luts/";

    /// <summary>
    /// The LUT folder shipped beside the executable — <c>luts/</c> under the application base
    /// directory, filled from <c>Assets/Luts</c> at build time. Read-only in practice (Program
    /// Files, a signed .app, an AppImage mount); the user's own cubes go in the per-user drop-in
    /// folder the GUI owns.
    /// </summary>
    public static readonly string BundledDir = Path.Combine(AppContext.BaseDirectory, "luts");

    /// <summary>
    /// The shipped cubes, as (sentinel, display name) in name order. The two embedded D65
    /// stocks are offered even without the folder; they need no duplicate external files.
    /// </summary>
    public static IReadOnlyList<(string Id, string Name)> Bundled()
    {
        var list = new List<(string Id, string Name)>();
        foreach ((string id, string name) in Builtins)
            if (typeof(PrintLuts).Assembly.GetManifestResourceInfo($"OpenRevelare.Core.Assets.Luts.{id[1..]}.cube") != null)
                list.Add((BundledPrefix + name + ".cube", name));
        foreach (string file in InFolder(BundledDir))
        {
            string name = Path.GetFileName(file);
            // Older installations/build directories may still contain the external copies.
            if (list.Any(stock => string.Equals(stock.Id, BundledPrefix + name, StringComparison.OrdinalIgnoreCase))) continue;
            list.Add((BundledPrefix + name, Path.GetFileNameWithoutExtension(name)));
        }
        list.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        return list;
    }

    /// <summary>Whether <paramref name="path"/> names a built-in or bundled cube rather than a file the user picked.</summary>
    public static bool IsBuiltin(string? path) =>
        PrintStockCatalog.Find(path) != null || !string.IsNullOrWhiteSpace(path) && path[0] == ':'
        && (FindBuiltin(path) is not null || IsBundledSentinel(path));

    private static bool IsBundledSentinel(string path) =>
        path.StartsWith(BundledPrefix, StringComparison.OrdinalIgnoreCase)
        && path.Length > BundledPrefix.Length
        && path.IndexOfAny(new[] { '/', '\\' }, BundledPrefix.Length) < 0;   // a file name, never a path

    private static string? FindBuiltin(string path)
    {
        foreach ((string id, _) in Builtins)
            if (id.Equals(path, StringComparison.OrdinalIgnoreCase)) return id;
        return null;
    }

    private static string? FindEmbeddedBundled(string fileName)
    {
        foreach ((string id, string name) in Builtins)
            if (fileName.Equals(name + ".cube", StringComparison.OrdinalIgnoreCase)) return id;
        return null;
    }

    /// <summary>
    /// Loads a built-in from the embedded resource named after its sentinel. Throws like
    /// <see cref="CubeLut.Load"/> does, so <see cref="Validate"/> can report a broken build the
    /// same way it reports a broken file.
    /// </summary>
    private static CubeLut LoadBuiltin(string id)
    {
        if (PrintStockCatalog.Find(id) is { } stock) return PrintStockCatalog.Load(stock.Sdr);
        if (IsBundledSentinel(id))
        {
            string fileName = id[BundledPrefix.Length..];
            string? embeddedId = FindEmbeddedBundled(fileName);
            if (embeddedId is null || typeof(PrintLuts).Assembly.GetManifestResourceInfo(
                $"OpenRevelare.Core.Assets.Luts.{embeddedId[1..]}.cube") == null)
                return CubeLut.Load(Path.Combine(BundledDir, fileName));
            id = embeddedId;
        }

        id = FindBuiltin(id) ?? id;
        string name = $"OpenRevelare.Core.Assets.Luts.{id[1..]}.cube";
        var asm = typeof(PrintLuts).Assembly;
        using Stream? stream = asm.GetManifestResourceStream(name)
            ?? throw new InvalidDataException($"内置 LUT 缺失：{name}");
        using var reader = new StreamReader(stream);
        string fallback = Builtins.First(b => b.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).Name;
        // No out-of-band characterization passed on purpose, on EITHER end. These two assets
        // declare "Input: Cineon Log" and "Display: ITU-Rec.709, Gamma 2.4" in their own headers,
        // and CubeLut now reads both, so hard-coding either answer here would make the built-ins a
        // whitelist the parser never exercises — and would let a parsing regression go unnoticed
        // until a user's cube hit it. BuiltIns_declare_their_own_Rec709_output and
        // BuiltIns_declare_their_own_Cineon_input pin that these files really do say it.
        return CubeLut.Parse(reader, fallback);
    }

    /// <summary>
    /// The .cube files in <paramref name="dir"/>, sorted by name, as full paths.
    ///
    /// This is the drop-in folder: anything the user copies here shows up in the picker on the
    /// next start, without picking it file by file. It lives under the per-user data directory
    /// rather than beside the executable, because the install location is not writable on any of
    /// the three platforms — Program Files needs admin, a signed .app must not be modified, and
    /// an AppImage is a read-only mount whose path changes every run.
    ///
    /// NEVER THROWS. A missing folder is the normal case (nobody has added a LUT yet) and an
    /// unreadable one must not take the picker down with it: the built-ins and the recents are
    /// still perfectly usable, so a failure here returns nothing rather than propagating.
    /// Individual files are NOT parsed here — a folder of 50 cubes would mean 50 parses on every
    /// start, and the picker only needs the names until one is actually selected.
    /// </summary>
    public static IReadOnlyList<string> InFolder(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return Array.Empty<string>();
            var files = Directory.GetFiles(dir, "*.cube", SearchOption.TopDirectoryOnly);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            return files;
        }
        catch { return Array.Empty<string>(); }
    }

    public static IReadOnlyList<LutFileEntry> ScanUserFolder(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return Array.Empty<LutFileEntry>();
        var entries = new List<LutFileEntry>();
        try
        {
            if (!Directory.Exists(dir)) return Array.Empty<LutFileEntry>();
            string root = Path.GetFullPath(dir);
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                string current = pending.Pop();
                try
                {
                    var currentInfo = new DirectoryInfo(current);
                    if ((currentInfo.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0
                        || currentInfo.Name.StartsWith(".", StringComparison.Ordinal)) continue;
                    foreach (string file in Directory.EnumerateFiles(current, "*", SearchOption.TopDirectoryOnly))
                    {
                        try
                        {
                            if (!Path.GetExtension(file).Equals(".cube", StringComparison.OrdinalIgnoreCase)) continue;
                            var info = new FileInfo(file);
                            if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0)
                                continue;
                            string rel = Path.GetRelativePath(root, Path.GetDirectoryName(file) ?? root);
                            string category = rel is "" or "." ? "" : string.Join(" / ",
                                rel.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries));
                            entries.Add(new(info.FullName, category));
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                            or NotSupportedException or System.Security.SecurityException) { }
                    }

                    foreach (string child in Directory.EnumerateDirectories(current, "*", SearchOption.TopDirectoryOnly))
                    {
                        try
                        {
                            string name = Path.GetFileName(child);
                            var info = new DirectoryInfo(child);
                            if (name.StartsWith(".", StringComparison.Ordinal)
                                || (info.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0)
                                continue;
                            pending.Push(info.FullName);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                            or NotSupportedException or System.Security.SecurityException) { }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                    or NotSupportedException or System.Security.SecurityException) { }
            }
        }
        catch { }

        try
        {
            return entries.OrderBy(e => e.Category, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => Path.GetFileName(e.FullPath), StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.FullPath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.FullPath, StringComparer.Ordinal).ToArray();
        }
        catch { return entries.ToArray(); }
    }

    public static IReadOnlyList<string> ScanUserFolders(string dir)
    {
        var folders = new List<string>();
        try
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return Array.Empty<string>();
            string root = Path.GetFullPath(dir);
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.TryPop(out string? current))
            {
                try
                {
                    var info = new DirectoryInfo(current);
                    if (info.Name.StartsWith(".", StringComparison.Ordinal)
                        || (info.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0)
                        continue;
                    if (current != root)
                        folders.Add(string.Join(" / ", Path.GetRelativePath(root, current)
                            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar])));
                    foreach (string child in Directory.EnumerateDirectories(current)) pending.Push(child);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                    or NotSupportedException or System.Security.SecurityException) { }
            }
        }
        catch { }
        folders.Sort(StringComparer.OrdinalIgnoreCase);
        return folders;
    }

    public static string NormalizeCategoryName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException(CoreText.T("文件夹名称无效。"));
        string[] segments = name.Trim().Split(['/', '\\']).Select(s => s.Trim()).ToArray();
        if (segments.Any(s => s.Length == 0 || s.StartsWith('.') || s.EndsWith('.')
            || s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || s.IndexOfAny(['<', '>', ':', '"', '|', '?', '*']) >= 0))
            throw new ArgumentException(CoreText.T("文件夹名称无效。"));
        return string.Join(" / ", segments);
    }

    public static string ResolveCategoryDirectory(string rootDir, string category)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDir));
        string dest = string.IsNullOrEmpty(category) ? root
            : Path.GetFullPath(Path.Combine(root, Path.Combine(NormalizeCategoryName(category).Split(" / "))));
        string prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        if (dest != root && !dest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(CoreText.T("文件夹名称无效。"));
        // Existing links/junctions must never redirect a category operation outside the library.
        for (string? current = dest; current != null; current = Path.GetDirectoryName(current))
        {
            if (Path.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException(CoreText.T("文件夹名称无效。"));
            if (string.Equals(current, root, StringComparison.OrdinalIgnoreCase)) break;
        }
        return dest;
    }

    public static string CreateCategoryFolder(string rootDir, string name)
    {
        string category = NormalizeCategoryName(name);
        Directory.CreateDirectory(ResolveCategoryDirectory(rootDir, category));
        return category;
    }

    public static (string NewCategory, string OldDir, string NewDir) RenameCategoryFolder(
        string rootDir, string oldCategory, string newName)
    {
        string oldDir = ResolveCategoryDirectory(rootDir, NormalizeCategoryName(oldCategory));
        string category = NormalizeCategoryName(newName);
        string newDir = ResolveCategoryDirectory(rootDir, category);
        if (!Directory.Exists(oldDir)) throw new DirectoryNotFoundException(oldDir);
        if (string.Equals(oldDir, newDir, StringComparison.OrdinalIgnoreCase))
            return (NormalizeCategoryName(oldCategory), oldDir, oldDir);
        if (newDir.StartsWith(oldDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(CoreText.T("文件夹名称无效。"));
        if (Directory.Exists(newDir)) throw new IOException(CoreText.T("目标文件夹已存在。"));
        Directory.CreateDirectory(Path.GetDirectoryName(newDir)!);
        Directory.Move(oldDir, newDir);
        foreach (string path in Cache.Keys.Where(p => p.StartsWith(oldDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            Forget(path);
        return (category, oldDir, newDir);
    }

    public static void DeleteEmptyCategoryFolder(string rootDir, string category)
    {
        string dir = ResolveCategoryDirectory(rootDir, NormalizeCategoryName(category));
        if (!Directory.Exists(dir)) return;
        if (Directory.EnumerateFileSystemEntries(dir).Any())
            throw new IOException(CoreText.T("文件夹非空，请先移走或删除其中的文件。"));
        Directory.Delete(dir, recursive: false);
    }

    public static string PlaceLutInCategory(string rootDir, string sourcePath, string targetCategory, bool copy)
    {
        string source = Path.GetFullPath(sourcePath);
        if (!File.Exists(source)) throw new FileNotFoundException(CoreText.T("LUT 文件不存在。"), source);
        if (!Path.GetExtension(source).Equals(".cube", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(CoreText.T("请选择 .cube 文件。"));
        if (!copy)
        {
            string relative = Path.GetRelativePath(Path.GetFullPath(rootDir), Path.GetDirectoryName(source)!);
            ResolveCategoryDirectory(rootDir, relative == "." ? "" : relative);
            if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException(CoreText.T("文件夹名称无效。"));
        }
        string destDir = ResolveCategoryDirectory(rootDir, targetCategory);
        Directory.CreateDirectory(destDir);
        string dest = Path.Combine(destDir, Path.GetFileName(source));
        if (string.Equals(source, dest, StringComparison.OrdinalIgnoreCase)) return source;
        string stem = Path.GetFileNameWithoutExtension(source);
        string extension = Path.GetExtension(source);
        int suffix = 2;
        while (true)
        {
            try
            {
                if (copy) File.Copy(source, dest, overwrite: false);
                else File.Move(source, dest);
                if (!copy) Forget(sourcePath);
                return Path.GetFullPath(dest);
            }
            catch (IOException) when (Path.Exists(dest))
            {
                dest = Path.Combine(destDir, $"{stem} ({suffix++}){extension}");
            }
        }
    }

    /// <summary>
    /// The cube for <paramref name="path"/>, or null when the path is empty (pass-through) or the
    /// file cannot be read.
    ///
    /// Never throws: the render path has no way to present an error, and a roll whose LUT went
    /// missing should still render — as a pass-through, which is what it did before the LUT was
    /// chosen — rather than fail to open. <see cref="Validate"/> is the call that reports why.
    /// </summary>
    public static CubeLut? Resolve(string? path) =>
        ResolveRaw(path) is { InputEncoding: LutInputEncoding.Cineon } lut ? lut : null;

    internal static CubeLut? ResolveForPrint(string path)
    {
        var lut = ResolveRaw(path);
        if (lut != null) RequireCineon(lut);
        return lut;
    }

    private static CubeLut? ResolveRaw(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        return Cache.GetOrAdd(path, static p =>
        {
            try { return ReadDetached(p); }
            catch { return null; }
        });
    }

    /// <summary>
    /// Loads <paramref name="path"/> for the UI, letting the failure through so it can be shown.
    /// Call this when the user PICKS a file; the render path calls <see cref="Resolve"/>.
    /// </summary>
    public static CubeLut Validate(string path)
    {
        var lut = ReadDetached(path);
        RequireCineon(lut);
        if (lut.ImportError is { } error) throw new InvalidDataException(error);
        Cache[path] = lut;
        return lut;
    }

    public static ExternalPrintContract ConfirmImport(CubeLut lut, bool confirmCineon, LutOutputEncoding output)
    {
        RequireCineon(lut);
        if (lut.ImportError is { } error) throw new InvalidDataException(error);
        if (!lut.HasDeclaredInput && !confirmCineon)
            throw new InvalidDataException("Confirm full-range Cineon printing density with --lut-input cineon-print-density.");
        if (!Enum.IsDefined(output) || output == LutOutputEncoding.Unknown)
            throw new InvalidDataException("Select the LUT output encoding (--lut-output).");
        if (lut.OutputEncoding != LutOutputEncoding.Unknown && lut.OutputEncoding != output)
            throw new InvalidDataException("The selected output conflicts with the LUT header.");
        return new(lut.FileSha256 ?? throw new InvalidDataException("Missing LUT file identity."), lut.ContentIdentity,
            lut.HasDeclaredInput ? "header" : "user", lut.OutputEncoding == LutOutputEncoding.Unknown ? "user" : "header",
            output.ToString());
    }

    internal static void RequireCineon(CubeLut lut)
    {
        if (lut.InputEncoding != LutInputEncoding.Cineon ||
            lut.DeclaredInputText is { } declared && CubeLut.ParseInput(declared) != LutInputEncoding.Cineon)
            throw new InvalidDataException(CoreText.T("模拟拷贝片仅支持 Cineon 输入，请切至「现代数字电影」使用显示域 LUT。"));
    }

    public static ExternalCreativeLutContract ConfirmCreativeImport(CubeLut lut, LutInputEncoding input,
        LutOutputEncoding output, double masterPeakNits = 1000)
    {
        if (lut.ImportError is { } error) throw new InvalidDataException(error);
        if (output == LutOutputEncoding.Unknown) throw new InvalidDataException(CoreText.T("请选择输出编码"));
        if (lut.HasDeclaredInput && lut.InputEncoding == LutInputEncoding.Cineon)
            throw new InvalidDataException(CoreText.T("Cineon 拷贝片 LUT，请切至「模拟拷贝片」分支使用"));
        var contract = new ExternalCreativeLutContract(
            lut.FileSha256 ?? throw new InvalidDataException("Missing LUT file identity."), lut.ContentIdentity,
            lut.HasDeclaredInput ? "header" : "user", input.ToString(),
            lut.DeclaredOutput == LutOutputEncoding.Unknown ? "user" : "header", output.ToString(), masterPeakNits);
        contract.VerifyImport(lut);
        return contract;
    }

    public static ExternalCreativeLutContract? DeclaredCreativeContract(string path)
    {
        var lut = ResolveRaw(path);
        return lut is { HasDeclaredInput: true, ImportError: null, OutputEncoding: not LutOutputEncoding.Unknown }
            ? ConfirmCreativeImport(lut, lut.InputEncoding, lut.OutputEncoding) : null;
    }

    public static bool IsCreativeCurrent(string path, ExternalCreativeLutContract? contract)
    {
        if (contract == null || !IsCurrent(path) || ResolveRaw(path) is not { } lut) return false;
        try { contract.Verify(lut, path); return true; }
        catch (InvalidDataException) { return false; }
    }

    public static CubeLut? ResolveCreative(string? path, ExternalCreativeLutContract? contract)
    {
        if (string.IsNullOrWhiteSpace(path) && contract == null) return null;
        if (contract == null || string.IsNullOrWhiteSpace(path)) throw new InvalidDataException("Missing creative LUT contract or path.");
        contract.Validate(path);
        var lut = ResolveRaw(path) ?? throw new IOException(CoreText.T("LUT 不可用：") + path);
        RequireCurrent(path);
        contract.VerifySnapshot(lut);
        return lut.WithCreativeEncoding(Enum.Parse<LutInputEncoding>(contract.Input), Enum.Parse<LutOutputEncoding>(contract.Output));
    }

    public static void PublishImport(string path, CubeLut lut)
    {
        if (!Revisions.TryGetValue(lut, out var revision) || revision != RevisionOf(path))
            throw new IOException("LUT changed during import.");
        Cache[path] = lut;
    }

    /// <summary>Drops a cached entry so an edited file is picked up again.</summary>
    public static void Forget(string path) => Cache.TryRemove(path, out _);
}
