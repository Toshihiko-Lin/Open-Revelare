using Avalonia.Media.Imaging;
using OpenRevelare.Core;
using OpenRevelare.Gui.Interop;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Presentation;

namespace OpenRevelare.Gui.Services;

/// <summary>Separate display cache for each of the fit and sharp-patch surfaces.</summary>
internal sealed class DustDetailPreview(Action refresh, Action<Bitmap?> retire)
{
    private (ImageBuffer? Image, double Threshold) _requested;
    private bool _running;
    public Bitmap? Bitmap { get; private set; }
    public PresentationScene? Scene { get; private set; }

    public async void Update(ImageBuffer? image, double threshold)
    {
        if (_requested == (image, threshold)) return;
        bool changedImage = _requested.Image != image;
        _requested = (image, threshold);
        if (changedImage && Bitmap is { } old)
        {
            Bitmap = null;
            Scene = null;
            refresh();
            retire(old);
        }
        if (_running || image is null) return;
        _running = true;
        try
        {
            // Coalesce slider changes, and never publish a result for a previous frame.
            while (_requested.Image is { } current)
            {
                var request = _requested;
                var (rgba, scene) = await Task.Run(() => Build(current, request.Threshold));
                if (request != _requested) continue;
                var previous = Bitmap;
                Bitmap = BitmapConvert.ToRgbaOverlay(rgba, current.Width, current.Height);
                Scene = scene;
                refresh();
                retire(previous);
                break;
            }
        }
        finally { _running = false; }
    }

    private static (byte[], PresentationScene) Build(ImageBuffer positive, double threshold)
    {
        var detail = DustVisualize.Render(positive, threshold);
        var rgba = new byte[checked(detail.PixelCount * 4)];
        for (int i = 0; i < detail.PixelCount; i++)
        {
            int j = i * 4;
            rgba[j] = rgba[j + 1] = rgba[j + 2] = (byte)(detail.Data[i * 3] * 255 + .5f);
            rgba[j + 3] = 255;
        }
        return (rgba, PresentationSceneFactory.FromSrgbRgba8(rgba, new PixelSize(detail.Width, detail.Height),
            MainViewModel.CanonicalPreviewReferenceWhiteScale));
    }
}
