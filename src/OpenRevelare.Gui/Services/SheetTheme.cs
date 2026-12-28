using System.Collections.Concurrent;
using Avalonia.Media;

namespace OpenRevelare.Gui.Services;

/// <summary>Paper palette for the archival contact print.</summary>
public enum SheetStyle
{
    /// <summary>Neutral charcoal for judging colour on screen.</summary>
    Dark,

    /// <summary>Warm off-white paper — the lab print.</summary>
    Light,
}

/// <summary>Approximate pixel count of the finished sheet, including its surround.</summary>
public enum SheetExportSize
{
    Small,
    Medium,
    Large,
}

/// <summary>
/// What proportion the FINISHED sheet — paper, header and info strip included, not just the
/// thumbnail grid — should come out at. The column count is solved for the target rather than
/// fixed at ceil(sqrt(n)), which is why a 36-frame roll of 3:2 frames no longer has to print
/// as a 3:2 sheet.
/// </summary>
public enum SheetAspect
{
    /// <summary>Whatever lands inside the square…4:3 band with the least surrounding paper — the
    /// shape a sheet gets pinned to a wall or dropped into a post at.</summary>
    Auto,

    /// <summary>1:1.</summary>
    Square,

    /// <summary>4:3.</summary>
    FourThree,

    /// <summary>3:2, the shape of the frames themselves.</summary>
    ThreeTwo,
}

/// <summary>
/// Which way round <see cref="SheetAspect"/>'s proportion is read — 4:3 wide, or 4:3 tall.
///
/// No effect on <see cref="SheetAspect.Square"/>, which is the same page either way round; the
/// dialog greys the choice out there rather than pretending it does something.
/// </summary>
public enum SheetOrientation
{
    /// <summary>Wide — the long side runs across the page.</summary>
    Landscape,

    /// <summary>Tall — the long side runs down the page.</summary>
    Portrait,
}

/// <summary>
/// Every colour the sheet is printed with. One record so the composer and the info bar cannot
/// drift apart, and so adding a third look later is a matter of adding a preset, not of hunting
/// literals through two files.
///
/// The palette is stored as plain 0xRRGGBB numbers and the brushes are made ON DEMAND. A
/// <see cref="SolidColorBrush"/> is an AvaloniaObject and can only be CONSTRUCTED on the UI
/// thread, so building them in the static initialiser made the whole type unusable from a worker
/// — and the sheet's grid pass is a worker that only needs <see cref="GapRgb"/>, a plain array.
/// Brushes are still touched exclusively by the composing pass, which is on the UI thread.
/// </summary>
public sealed record SheetTheme
{
    public required uint PaperRgb { get; init; }         // the sheet's ground
    public required uint KeylineRgb { get; init; }       // hairline around a frame
    public required uint FrameNumberRgb { get; init; }   // 1, 2, 3 … under each frame
    public required uint RuleRgb { get; init; }          // structural hairlines
    public required uint BarBgRgb { get; init; }         // info-strip ground, logo area included
    public required uint BarLabelRgb { get; init; }
    public required uint BarValueRgb { get; init; }
    public required uint WordmarkRgb { get; init; }

    /// <summary>Fill between frames, sRGB [0,1]. Both looks keep this equal to
    /// <see cref="Paper"/> — frames are separated by their keylines, not by a lattice — but it
    /// stays a separate value because the grid is filled in Core, which has no brushes.</summary>
    public required float[] GapRgb { get; init; }

    public IBrush Paper => Brush(PaperRgb);
    public IBrush Keyline => Brush(KeylineRgb);
    public IBrush FrameNumber => Brush(FrameNumberRgb);
    public IBrush Rule => Brush(RuleRgb);
    public IBrush BarBg => Brush(BarBgRgb);
    public IBrush BarLabel => Brush(BarLabelRgb);
    public IBrush BarValue => Brush(BarValueRgb);
    public IBrush Wordmark => Brush(WordmarkRgb);

    // Shared by colour value rather than held per theme: a brush is immutable here, and keeping
    // the cache out of the record leaves its value equality untouched.
    private static readonly ConcurrentDictionary<uint, IBrush> Brushes = new();

    private static IBrush Brush(uint rgb) => Brushes.GetOrAdd(rgb, static v =>
        new SolidColorBrush(Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v)));

    /// <summary>Neutral silver-gelatin dark print.</summary>
    public static readonly SheetTheme Dark = new()
    {
        PaperRgb = 0x181818,
        GapRgb = [0x18 / 255f, 0x18 / 255f, 0x18 / 255f],
        KeylineRgb = 0x333333,
        FrameNumberRgb = 0x929292,
        RuleRgb = 0x383838,
        BarBgRgb = 0x202020,
        BarLabelRgb = 0x929292,
        BarValueRgb = 0xE6E6E6,
        WordmarkRgb = 0xB8B8B8,
    };

    /// <summary>Warm cotton rag with deep archival ink.</summary>
    public static readonly SheetTheme Light = new()
    {
        PaperRgb = 0xF5F3EE,
        GapRgb = [0xF5 / 255f, 0xF3 / 255f, 0xEE / 255f],
        KeylineRgb = 0xD4CFC4,
        FrameNumberRgb = 0x615D56,
        RuleRgb = 0xC9C3B7,
        BarBgRgb = 0xECE8E0,
        BarLabelRgb = 0x6B665D,
        BarValueRgb = 0x1F1D1A,
        WordmarkRgb = 0x4E4A43,
    };

    public static SheetTheme For(SheetStyle style) => style == SheetStyle.Light ? Light : Dark;
}
