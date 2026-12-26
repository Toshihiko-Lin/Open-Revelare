using OpenRevelare.Core;
using OpenRevelare.Gui.Models;

namespace OpenRevelare.Gui.Services;

internal static class StripSubframeExporter
{
    internal sealed record Job(string Source, SplitFrameSpec Spec, int Number);

    internal static IReadOnlyList<Job> Jobs(IEnumerable<StripPlan> plans) =>
        plans.Where(p => !p.Skipped).GroupBy(p => p.Path, StringComparer.OrdinalIgnoreCase)
            .SelectMany(group => group.SelectMany(p => p.ToFrameSpecs())
                .Select((spec, i) => new Job(group.Key, spec, i + 1))).ToArray();

    internal static string Write(StripSource source, string directory, Job job)
    {
        // Commit with a non-overwriting rename. A concurrent export can win a name even
        // after the folder picker returns, and existing negatives must never be replaced.
        string stem = $"{Path.GetFileNameWithoutExtension(job.Source)}_{job.Number:D2}";
        string temporary = Path.Combine(directory, $".{Guid.NewGuid():N}.tiff");
        try
        {
            ImageIo.RunPhotoExport(CancellationToken.None, () =>
            {
                var stamp = SourceStamp.Capture(job.Source);
                var (w, h) = source.Size(job.Source);
                var cell = SourceRegion.Resolve(job.Spec.Cell, w, h).Bounds;
                for (int q = 0; q < (job.Spec.QuarterTurns & 3); q++)
                    cell = (1 - cell.Y - cell.H, cell.X, cell.H, cell.W);
                var geometry = new FrameParams
                {
                    QuarterTurns = job.Spec.QuarterTurns, Rotation = job.Spec.Rotation, CropRect = cell,
                };
                var (width, height) = RegionRender.DisplayedSize(w, h, geometry);
                TiffIO.ExportTiff16(temporary, width, height, (y, rows) =>
                    RegionRender.ReadGeometryRows(w, h, geometry, y, rows, rect =>
                        ImageIo.DecodeStripRegion(job.Source, rect, source.Version, source.Engine, source.Assumption).Working));
                stamp.RequireCurrent();
                return true;
            });
            for (int n = 1; ; n++)
            {
                string target = Path.Combine(directory, n == 1 ? $"{stem}.tiff" : $"{stem}_{n}.tiff");
                try { File.Move(temporary, target); return target; }
                catch (IOException) when (File.Exists(target)) { }
            }
        }
        catch (Exception ex)
        {
            throw new IOException($"{stem}.tiff — {ex.Message}", ex);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
