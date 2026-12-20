using System.Text;
using BitMiracle.LibTiff.Classic;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class TiffRuntimeTests
{
    [Fact]
    public async Task Concurrent_reads_and_writes_preserve_samples_and_unicode_user_comments()
    {
        const int workers = 12;
        string fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ColorManagement",
            "win11-eizo", "adobe-rgb-patches.tif");
        var dir = Directory.CreateTempSubdirectory("tiff-runtime-");
        using var start = new Barrier(workers);
        try
        {
            await Task.WhenAll(Enumerable.Range(0, workers).Select(worker => Task.Factory.StartNew(() =>
            {
                Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(30)));
                if (worker % 3 == 0)
                {
                    // Race the initial read opens against writers without first opening a TIFF.
                    using var input = TiffIO.OpenInput(fixture);
                    Assert.NotNull(input);
                    Assert.True(TiffIO.LoadTiff(fixture, inputIsSrgb: false).PixelCount > 0);
                }

                for (int i = 0; i < 4; i++)
                {
                    bool useFloat = (worker + i) % 2 == 0;
                    string path = Path.Combine(dir.FullName, $"{worker}-{i}.tiff");
                    string description = $"富士 400 胶片测试 🎞 {worker}-{i}";
                    float[] samples = useFloat ? [-0.125f, 0.5f, 2f] : [0f, 0.5f, 1f];
                    var image = new ImageBuffer(1, 1, samples);
                    if (useFloat)
                        TiffIO.ExportTiffFloat32(ExtendedFrame(image), path, description: description);
                    else
                        TiffIO.ExportTiff16(image, path, description: description);

                    VerifyFile(path, description, useFloat, samples);
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)));
        }
        finally { dir.Delete(recursive: true); }
    }

    private static RenderedFrame ExtendedFrame(ImageBuffer image)
    {
        var profile = BuiltInColorProfiles.LinearAcesCg(ProfileRole.Output);
        var encoding = new CharacterizedPixelEncoding(profile, ColorReference.SceneReferred,
            TransferState.LinearInProfilePrimaries, NumericRange.Extended);
        var recipe = new OutputRecipe(ColorPipelineVersion.ManagedV2, profile,
            RenderingIntent.RelativeColorimetric, false, "TIFF fixture", "", false);
        return new RenderedFrame(image, encoding, recipe, () => RenderFingerprint.ComputeManaged(image, encoding, recipe));
    }

    private static void VerifyFile(string path, string description, bool useFloat, float[] samples)
    {
        using (Tiff tif = Assert.IsType<Tiff>(TiffIO.OpenInput(path)))
        {
            Assert.Equal(useFloat ? 32 : 16, tif.GetField(TiffTag.BITSPERSAMPLE)[0].ToInt());
            Assert.Equal((int)(useFloat ? SampleFormat.IEEEFP : SampleFormat.UINT),
                tif.GetFieldDefaulted(TiffTag.SAMPLEFORMAT)[0].ToInt());
            FieldValue[] comment = Assert.IsType<FieldValue[]>(tif.GetField((TiffTag)37510));
            byte[] data = comment[1].ToByteArray();
            Assert.Equal(data.Length, comment[0].ToInt());
            Assert.Equal("UNICODE\0", Encoding.ASCII.GetString(data, 0, 8));
            Assert.Equal(description, Encoding.Unicode.GetString(data, 8, data.Length - 8));

            byte[] scanline = new byte[tif.ScanlineSize()];
            Assert.True(tif.ReadScanline(scanline, 0));
            for (int c = 0; c < samples.Length; c++)
            {
                if (useFloat)
                    Assert.Equal(samples[c], BitConverter.ToSingle(scanline, c * sizeof(float)));
                else
                    Assert.Equal((ushort)(samples[c] * ushort.MaxValue + 0.5f),
                        BitConverter.ToUInt16(scanline, c * sizeof(ushort)));
            }
        }

        ImageBuffer decoded = TiffIO.LoadTiff(path, inputIsSrgb: false);
        Assert.Equal(1, decoded.PixelCount);
        Assert.All(decoded.Data, value => Assert.True(float.IsFinite(value)));
        if (useFloat)
            for (int c = 0; c < samples.Length; c++)
                Assert.InRange(decoded.Data[c], samples[c] - 3e-4f, samples[c] + 3e-4f);
    }
}
