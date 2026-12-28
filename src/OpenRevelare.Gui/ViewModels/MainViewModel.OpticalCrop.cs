using Avalonia.Media.Imaging;
using OpenRevelare.Core;
using OpenRevelare.Gui.Interop;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.ViewModels;

public partial class MainViewModel
{
    private bool _opticalEditing;
    private (double X, double Y, double W, double H)? _opticalBefore;
    internal (double X, double Y, double W, double H)? OpticalRect => _cropRect;
    private bool _rotationEditing;
    private double _rotationBefore;
    internal bool IsDarkroomRotationEditing => _rotationEditing;

    public double OrientedFrameAspect => _previewLinear is { Width: > 0, Height: > 0 } p
        ? (_quarterTurns & 1) == 0 ? (double)p.Width / p.Height : (double)p.Height / p.Width
        : 1.5;

    // Keep an explicit native-size paper distinguishable from Original during a lift.
    private DarkroomPaperAspect? _paperChoice;
    public DarkroomPaperAspect DarkroomPaperAspect
    {
        get => _paperChoice ?? DarkroomOpticalCropMath.DetectAspect(_cropRect, OrientedFrameAspect).Aspect;
        set
        {
            if (value != DarkroomPaperAspect || (value == DarkroomPaperAspect.Original && _cropRect is { } r && r.W != r.H))
                SelectPaper(value, CanSwapDarkroomPaperOrientation ? DarkroomPaperPortrait : OrientedFrameAspect < 1);
        }
    }

    public bool CanSwapDarkroomPaperOrientation => DarkroomPaperAspect is not (DarkroomPaperAspect.Original or DarkroomPaperAspect.Ratio1x1);
    public bool DarkroomPaperPortrait => CanSwapDarkroomPaperOrientation &&
        (_cropRect is { } r ? r.W / r.H : 1) * OrientedFrameAspect < 1;

    public void ToggleDarkroomPaperOrientation()
    {
        if (CanSwapDarkroomPaperOrientation) SelectPaper(DarkroomPaperAspect, !DarkroomPaperPortrait);
    }

    private void SelectPaper(DarkroomPaperAspect aspect, bool portrait)
    {
        if (_opticalEditing) return;
        BeginDarkroomOpticalCropEdit();
        if (!_opticalEditing) return;
        var next = DarkroomOpticalCropMath.ToCropRect(DarkroomOpticalMagnification, 0, 0, OrientedFrameAspect, aspect, portrait);
        if (next is { } box && _cropRect is { } old)
            next = (Math.Clamp(old.X + (old.W - box.W) / 2, 0, 1 - box.W),
                Math.Clamp(old.Y + (old.H - box.H) / 2, 0, 1 - box.H), box.W, box.H);
        _paperChoice = aspect;
        if (_cropRect == next) NotifyOpticalCrop();
        else ApplyOpticalRect(next);
        CommitDarkroomOpticalCropEdit();
    }

    private (double Magnification, double OffsetX, double OffsetY) OpticalState =>
        DarkroomOpticalCropMath.FromCropRect(_cropRect, OrientedFrameAspect, DarkroomPaperAspect, DarkroomPaperPortrait);
    public double DarkroomOpticalMagnification => OpticalState.Magnification;
    public double DarkroomOpticalOffsetX => OpticalState.OffsetX;
    public double DarkroomOpticalOffsetY => OpticalState.OffsetY;
    public bool HasDarkroomOpticalCrop => _cropRect is { } r && (r.W < .999 || r.H < .999);

    public void BeginDarkroomRotationEdit()
    {
        if (_rotationEditing || _opticalEditing || !IsDarkroomWorkflow || !_paramsLoaded || _cropEditing) return;
        CancelRingAroundSession();
        BeginInteractive();
        _rotationBefore = Rotation;
        _rotationEditing = true;
    }

    public void SetDarkroomRotationLive(double angleDeg)
    {
        if (!double.IsFinite(angleDeg)) return;
        BeginDarkroomRotationEdit();
        if (_rotationEditing) Rotation = Math.Clamp(angleDeg, -StraightenLimit, StraightenLimit);
    }

    public void CommitDarkroomRotationEdit()
    {
        if (!_rotationEditing) return;
        if (Math.Abs(Rotation - _rotationBefore) > 1e-6)
        {
            MarkEdit();
            ResyncSplitPreview(markEdit: false);
        }
        else Rotation = _rotationBefore;
        _rotationEditing = false;
        EndInteractive();
        OnPropertyChanged(nameof(IsDarkroomRotationEditing));
    }

    public void CancelDarkroomRotationEdit()
    {
        if (!_rotationEditing) return;
        Rotation = _rotationBefore;
        CommitDarkroomRotationEdit();
    }

    public void ResetDarkroomRotation()
    {
        if (Math.Abs(Rotation) <= 1e-6) return;
        SetDarkroomRotationLive(0);
        CommitDarkroomRotationEdit();
    }

    private void NotifyOpticalCrop()
    {
        OnPropertyChanged(nameof(OrientedFrameAspect));
        OnPropertyChanged(nameof(DarkroomPaperAspect));
        OnPropertyChanged(nameof(DarkroomPaperPortrait));
        OnPropertyChanged(nameof(CanSwapDarkroomPaperOrientation));
        OnPropertyChanged(nameof(DarkroomOpticalMagnification));
        OnPropertyChanged(nameof(DarkroomOpticalOffsetX));
        OnPropertyChanged(nameof(DarkroomOpticalOffsetY));
        OnPropertyChanged(nameof(HasDarkroomOpticalCrop));
    }

    public void BeginDarkroomOpticalCropEdit()
    {
        if (_rotationEditing || _opticalEditing || !IsDarkroomWorkflow || !_paramsLoaded || _cropEditing) return;
        CancelRingAroundSession();
        BeginInteractive();
        _opticalBefore = _cropRect;
        _opticalEditing = true;
    }

    public void SetDarkroomOpticalCropLive(double mag, double ox, double oy)
    {
        BeginDarkroomOpticalCropEdit();
        if (!_opticalEditing) return;
        double? relative = _opticalBefore is { H: > 0 } r && (r.W != r.H || _paperChoice is > DarkroomPaperAspect.Original)
            ? r.W / r.H : null;
        ApplyOpticalRect(DarkroomOpticalCropMath.Fit(mag, ox, oy, relative));
    }

    internal void PanDarkroomOpticalCrop(double dx, double dy)
    {
        if (!_opticalEditing || _opticalBefore is not { } r) return;
        // Move in units of the printed image. Preserve the aspect and extent of imported crops.
        ApplyOpticalRect((Math.Clamp(r.X - dx * r.W, 0, Math.Max(0, 1 - r.W)),
            Math.Clamp(r.Y - dy * r.H, 0, Math.Max(0, 1 - r.H)), r.W, r.H));
    }

    private void ApplyOpticalRect((double X, double Y, double W, double H)? next)
    {
        if (next == _cropRect) return;
        _cropRect = next;
        SyncPreviewFrameRect();
        if (!_showingNegative) ScheduleRender(markEdit: false);
    }

    public void CommitDarkroomOpticalCropEdit()
    {
        if (!_opticalEditing) return;
        _opticalEditing = false;
        if (_cropRect != _opticalBefore)
        {
            _sprocketOverlayDirty = true;
            ClearAutoCropReviewAfterManualEdit();
            OnPropertyChanged(nameof(CanSyncReferenceCrop));
            OnPropertyChanged(nameof(CanResetCropToSplitCell));
            MarkEdit();
            ResyncSplitPreview(markEdit: false);
        }
        EndInteractive();
    }

    public void CancelDarkroomOpticalCropEdit()
    {
        if (!_opticalEditing) return;
        _opticalEditing = false;
        _cropRect = _opticalBefore;
        SyncPreviewFrameRect();
        EndInteractive();
    }

    public void ResetDarkroomOpticalCrop()
    {
        BeginDarkroomOpticalCropEdit();
        if (!_opticalEditing) return;
        _paperChoice = null;
        ApplyOpticalRect(null);
        CommitDarkroomOpticalCropEdit();
    }

    internal ImageBuffer? CarrierSource => _previewLinear;
    internal (int Turns, bool FlipH, bool FlipV, double Rotation, string Space) CarrierGeometry =>
        (_quarterTurns, _flipH, _flipV, Rotation, CurrentOutputSpace.Name);

    internal Bitmap? CreateCarrierNegative()
    {
        if (_previewLinear is not { } source || CurrentFrame is not { } frame) return null;
        var p = ForPreview(BuildParams());
        return CreateNegativeThumbnail(source, p, frame.Path, 320);
    }

    internal Bitmap CreateNegativeThumbnail(ImageBuffer source, FrameParams parameters, string path,
        int edge = ThumbnailRenderer.NegativeEdge) =>
        CreateNegativeThumbnail(source, parameters, path, edge, CurrentOutputSpace.Name,
            Settings.Current.CharacterizeRawNegativeView);

    private Bitmap CreateNegativeThumbnail(ImageBuffer source, FrameParams parameters, string path,
        int edge, string outputSpace, bool characterize)
    {
        var p = parameters.Clone();
        p.CropRect = null;
        p.OutputSpace = outputSpace;
        var small = Resample.ToLongEdge(source, edge, false);
        if (ReferenceEquals(small, source)) small = new ImageBuffer(source.Width, source.Height, (float[])source.Data.Clone());
        var image = GeometryForNegative(small, p);
        NegativeView.Prepare(image.Data, NegativeWb(path),
            p.IsPositiveFilm ? p.PositiveCameraToWorking : NegativeTransform(path, characterize));
        NegativeView.ToDisplay(image.Data, p.ResolvedOutputSpace);
        return BitmapConvert.ToBitmap(image, p.ResolvedOutputSpace);
    }
}
