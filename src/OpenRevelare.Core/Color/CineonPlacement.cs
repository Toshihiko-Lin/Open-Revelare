using OpenRevelare.ColorManagement;

namespace OpenRevelare.Core;

public sealed record CodeHistogram(int[][] Bins, double[] Percentiles, int Count, int Outside)
{
    public double OutsideFraction => Count == 0 ? 0 : (double)Outside / Count;
}
public sealed record ExposureMatch(double Exposure, double Residual, bool CanApply, int Crossings)
{
    public double ChromaticityShift { get; init; }
}

public static class CineonPlacement
{
    public static ReadOnlySpan<int> Markers => [95,445,470,685,1023];

    // Stage 1 tracks sprockets and geometry fill in a common mask.
    public static float[] Samples(PreparedFilmFrame film, (double X,double Y,double W,double H)? roi = null,
        int stride = 1)
    {
        var (x,y,w,h) = roi ?? (0,0,1,1);
        if (!(x >= 0 && y >= 0 && w > 0 && h > 0 && x+w <= 1.0000001 && y+h <= 1.0000001) || stride < 1)
            throw new ArgumentOutOfRangeException(nameof(roi));
        static int Edge(double v, int n) => Math.Clamp((int)Math.Ceiling(v*n-.5),0,n);
        int left = Edge(x,film.Width), right = Edge(x+w,film.Width);
        int top = Edge(y,film.Height), bottom = Edge(y+h,film.Height);
        var output = new List<float>();
        for (int row = top; row < bottom; row += stride)
        for (int col = left; col < right; col += stride)
        {
            int i = row*film.Width+col;
            if (!film.FillMask.IsEmpty && film.FillMask[i]) continue;
            var v = film.Density.Slice(i*3,3);
            if (!(v[0] > 0 && v[1] > 0 && v[2] > 0 && float.IsFinite(v[0]+v[1]+v[2]))) continue;
            output.Add(v[0]); output.Add(v[1]); output.Add(v[2]);
        }
        return output.ToArray();
    }

    public static MeterPatch Meter(PreparedFilmFrame film, (double X,double Y,double W,double H) roi,
        bool mono, bool green) => MeterPatch.Measure(Exposures(Samples(film,roi)), mono, green);

    private static IEnumerable<(double R,double G,double B)> Exposures(float[] samples)
    {
        for (int i = 0; i < samples.Length; i += 3)
            yield return (DarkroomRenderer.NegativeExposure(samples[i]), DarkroomRenderer.NegativeExposure(samples[i+1]),
                DarkroomRenderer.NegativeExposure(samples[i+2]));
    }

    public static MeterPatch[] ProofSamples(PreparedFilmFrame film) =>
        Exposures(Samples(film, stride: Math.Max(1, Math.Max(film.Width,film.Height)/128)))
            .Select(v => new MeterPatch(v.R,v.G,v.B,1,0,0)).ToArray();

    public static CodeHistogram Histogram(PreparedFilmFrame film, FrameParams? grade = null) =>
        Histogram(Samples(film), grade);

    public static CodeHistogram Histogram(float[] samples, FrameParams? grade = null)
    {
        var q = (float[])samples.Clone();
        LogEncoding.ToCineonDi(q, grade);
        var bins = Enumerable.Range(0,4).Select(_ => new int[1024]).ToArray();
        var weighted = new double[q.Length/3];
        var lut = grade?.CinemaDiSettings.RenderBranch == CinemaDiRenderBranch.FilmPrint
            ? PrintLuts.Resolve(grade.PrintLut) : null;
        int outside = 0;
        for (int i = 0; i < q.Length; i += 3)
        {
            bool clipped = false;
            for (int c = 0; c < 3; c++)
            {
                double value = q[i+c];
                bins[c][Math.Clamp((int)Math.Round(value*1023),0,1023)]++;
                clipped |= value < (lut?.DomainMin[c] ?? 0) || value > (lut?.DomainMax[c] ?? 1);
            }
            if (clipped) outside++;
            double code = weighted[i/3] = 1023*(.2126*q[i]+.7152*q[i+1]+.0722*q[i+2]);
            bins[3][Math.Clamp((int)Math.Round(code),0,1023)]++;
        }
        Array.Sort(weighted);
        double Quantile(double p)
        {
            if (weighted.Length == 0) return double.NaN;
            double x = p*(weighted.Length-1);
            return weighted[(int)x] + (x-(int)x)*(weighted[(int)Math.Ceiling(x)]-weighted[(int)x]);
        }
        return new(bins, new[] { .001,.01,.5,.99,.999 }.Select(Quantile).ToArray(), weighted.Length, outside);
    }

    public static double PlacePatchAtCode(FrameParams grade, double gradedMedian, int aim)
    {
        if (aim is not (470 or 445) || !double.IsFinite(gradedMedian)) throw new ArgumentException("Invalid reference.");
        return grade.PrintExposureEv + (aim-gradedMedian)/(FrameParams.CineonCodesPerStop*Math.Pow(2,grade.PrintContrast));
    }

    public static ExposureMatch AutoMatchMidGreyToPrint(FrameParams grade, float[] patch, IColorManagementEngine cmm,
        double? targetY = null, float[]? frame = null)
    {
        if (patch.Length == 0 || grade.CinemaDiSettings.RenderBranch != CinemaDiRenderBranch.FilmPrint)
            throw new ArgumentException("Select a print and a valid patch.");
        var p = grade.Clone();
        var target = p.ResolvedOutputTarget;
        var xyz = target.Space.ToXyz();
        var pixels = new float[patch.Length];
        var y = new double[pixels.Length/3];
        (double X,double Y) Chromaticity()
        {
            double r = 0, g = 0, b = 0;
            for (int i = 0; i < pixels.Length; i+=3)
            {
                r += pixels[i]; g += pixels[i+1]; b += pixels[i+2];
            }
            var (x,light,z) = NegativeSceneAdapter.Multiply(xyz,(r,g,b));
            double sum = x + light + z;
            return sum > 0 ? (x/sum,light/sum) : default;
        }
        double Measure(ResolvedRenderPlan plan)
        {
            patch.CopyTo(pixels,0);
            ColorPipeline.ApplyManagedOutput(pixels,plan,target,cmm);
            if (!target.IsExtended) OutputRender.Decode(pixels,target.Space);
            for (int i = 0; i < pixels.Length; i+=3)
                y[i/3] = xyz[1,0]*pixels[i]+xyz[1,1]*pixels[i+1]+xyz[1,2]*pixels[i+2];
            Array.Sort(y);
            return .5*(y[y.Length/2]+y[(y.Length-1)/2]);
        }
        p.CinemaDiSettings.RenderBranch = CinemaDiRenderBranch.DigitalCinema;
        p.CinemaDiSettings.DigitalDrt = DigitalCinemaDrt.ClassicV1;
        // Film Print compares against ungraded Classic, independent of the dormant digital look.
        p.CinemaDiSettings.DigitalCreativeLutStrength = 0;
        double classic = Measure(EffectiveFrameParameters.ResolvePlan(p,ColorPipelineVersion.DiV3));
        var reference = Chromaticity();
        double goal = targetY ?? classic;
        p.CinemaDiSettings.RenderBranch = CinemaDiRenderBranch.FilmPrint;
        var print = EffectiveFrameParameters.ResolvePlan(p,ColorPipelineVersion.DiV3);
        double Residual(double ev) { print.Parameters.PrintExposureEv = ev; return Measure(print)-goal; }
        double start = grade.PrintExposureEv, first = Math.Max(-3,start-2), last = Math.Min(3,start+2);
        var roots = new List<double>();
        double prev = Residual(first), best = first, error = Math.Abs(prev);
        bool flat = false;
        int decreasing = 0;
        for (double left = first; left < last; left += 1d/32)
        {
            double right = Math.Min(last,left+1d/32), next = Residual(right);
            if (Math.Abs(next) < error) { best = right; error = Math.Abs(next); }
            if (prev == 0 && next == 0) flat = true;
            if (prev >= 0 && next < 0 || prev > 0 && next == 0 && right == last) decreasing++;
            if (prev <= 0 && next > 0 || prev < 0 && next == 0 && right == last)
            {
                double lo = left, hi = right;
                while (hi-lo > .001)
                {
                    double mid = (lo+hi)/2;
                    if (Residual(mid) < 0) lo = mid; else hi = mid;
                }
                roots.Add((lo+hi)/2);
            }
            prev = next;
        }
        if (roots.Count > 0) best = roots.MinBy(v => Math.Abs(v-start));
        double residual = Residual(best);
        var all = frame ?? patch;
        var result = Chromaticity();
        double dx = result.X-reference.X, dy = result.Y-reference.Y;
        bool safe = roots.Count == 1 && decreasing == 0 && !flat &&
            Histogram(all,print.Parameters).OutsideFraction <= Histogram(all,grade).OutsideFraction + .01;
        return new(best,residual,safe,roots.Count+decreasing) { ChromaticityShift = Math.Sqrt(dx*dx+dy*dy) };
    }
}
