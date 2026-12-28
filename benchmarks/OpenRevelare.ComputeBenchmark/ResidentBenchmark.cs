using System.Diagnostics;
using System.Text.Json;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;

internal static class ResidentBenchmark
{
    internal static void Run()
    {
        using var cmm = new LittleCmsEngine();
        foreach (var (width, height) in new[] { (800, 600), (1600, 1200), (6000, 4000) })
        {
            var source = new ImageBuffer(width, height);
            var random = new Random(173);
            for (int i = 0; i < source.Data.Length; i++) source.Data[i] = random.NextSingle();
            var film = new PreparedFilmFrame(source, null, ColorPipelineVersion.DiV3);
            foreach (var workflow in new[] { RenderWorkflowMode.Modern, RenderWorkflowMode.Darkroom })
            {
                GpuAcceleration.Mode = GpuAccelerationMode.Off;
                var plan = EffectiveFrameParameters.ResolvePlan(new FrameParams
                {
                    RenderWorkflow = workflow, ExposureEv = .35, WbGains = [1.12, 1, .92],
                    DarkroomSettings = new() { EnlargerLogExposure = [.12, .05, -.08] },
                }, ColorPipelineVersion.DiV3);
                var cal = plan.Parameters;
                var target = cal.ResolvedOutputTarget;
                float[] Cpu()
                {
                    var data = (float[])source.Data.Clone();
                    ColorPipeline.ApplyManagedOutput(data, plan, target, cmm);
                    return data;
                }
                const int runs = 7;
                int warmups = width == 6000 ? 2 : 8;
                var cpu = new double[runs];
                var gpu = new double[runs];
                float maxError = 0;
                double firstMs = 0;
                using (var session = new GpuComputeSession())
                {
                    float[] Gpu() => workflow == RenderWorkflowMode.Modern
                        ? session.RenderModern(film, cal, target)
                        : session.RenderDarkroomColor(film, cal, target, DarkroomPaperCatalog.Get(cal.DarkroomSettings.PaperStock));
                    for (int i = -warmups; i < runs; i++)
                    {
                        float[] reference, actual;
                        double c, g;
                        if ((i & 1) == 0) { c = Time(Cpu, out reference); g = Time(Gpu, out actual); }
                        else { g = Time(Gpu, out actual); c = Time(Cpu, out reference); }
                        if (i == -warmups) firstMs = g;
                        if (i >= 0) { cpu[i] = c; gpu[i] = g; }
                        if (session.FilmUploads != 1) throw new InvalidOperationException("Film was re-uploaded.");
                        for (int j = 0; j < actual.Length; j++)
                            maxError = Math.Max(maxError, Math.Abs(actual[j] - reference[j]));
                        if (!(maxError <= 1e-5f)) throw new InvalidOperationException($"{workflow} {width} parity {maxError}");
                    }
                }

                // Exercise the real scheduler independently of the paired median.
                var expected = Pipeline.RenderPreparedFilm(film, plan, cmm);
                GpuAcceleration.Mode = GpuAccelerationMode.Auto;
                var automatic = Pipeline.RenderPreparedFilm(film, plan, cmm);
                if (!GpuAcceleration.Equivalent(expected.Pixels.Data, automatic.Pixels.Data, filmFinish: true))
                    throw new InvalidOperationException("Auto parity failed");
                var decision = GpuAcceleration.Measurements().SingleOrDefault();
                Console.WriteLine(JsonSerializer.Serialize(new { width, height, workflow = workflow.ToString(), warmups, runs,
                    cpuMs = cpu.Order().ElementAt(runs / 2), gpuMs = gpu.Order().ElementAt(runs / 2),
                    firstMs, maxError, decision, diagnostics = decision is null ? GpuAcceleration.Diagnostics : null }));
                GpuAcceleration.ReleaseResources();
            }
        }

        static double Time(Func<float[]> run, out float[] result)
        {
            long start = Stopwatch.GetTimestamp();
            result = run();
            return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
    }
}
