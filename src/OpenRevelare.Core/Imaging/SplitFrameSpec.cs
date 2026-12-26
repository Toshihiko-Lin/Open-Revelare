namespace OpenRevelare.Core;

/// <summary>Cell in the straightened strip, before the individual frame's quarter turns.</summary>
public readonly record struct SplitFrameSpec(
    (double X, double Y, double W, double H) Cell, double Rotation = 0, int QuarterTurns = 0);
