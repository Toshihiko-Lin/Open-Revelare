namespace OpenRevelare.Core;

public enum CaptureValueDomain { Unknown, BroadSpectrum, DecoupledPathA }
public enum HighlightEndpointPolicyMode { CoSitedOnly, ProtectIndependent }

public static class HighlightEndpointPolicy
{
    public static CaptureValueDomain DomainOf(double[,]? decoupleMatrix, bool isPositiveFilm) =>
        decoupleMatrix != null && !isPositiveFilm ? CaptureValueDomain.DecoupledPathA : CaptureValueDomain.BroadSpectrum;

    public static bool Resolve(CaptureValueDomain valueDomain, bool isPositiveFilm,
        HighlightEndpointPolicyMode? explicitOverride = null) => explicitOverride switch
    {
        HighlightEndpointPolicyMode.ProtectIndependent => true,
        HighlightEndpointPolicyMode.CoSitedOnly => false,
        null => isPositiveFilm || valueDomain != CaptureValueDomain.DecoupledPathA,
        _ => throw new ArgumentOutOfRangeException(nameof(explicitOverride)),
    };
}
