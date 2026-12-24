using Avalonia;
using Avalonia.Threading;
using OpenRevelare.ColorManagement;
using OpenRevelare.Presentation;
using PresentationPixelSize = OpenRevelare.Presentation.PixelSize;

namespace OpenRevelare.Gui.Controls;

/// <summary>
/// What the composition root needs from a platform preview host, whichever platform it is.
///
/// <para>
/// Both hosts (Win32 D3D child HWND, macOS CAMetalLayer NSView) present the SAME contract-bound
/// FP16 buffer the shared CPU compositor produced; they differ only in how the surface is created
/// and what platform diagnostics they can add. Everything the composition queue and the status
/// badge read goes through here, so the queue is written once.
/// </para>
/// </summary>
internal interface IPreviewHost : IDisposable
{
    DisplayContract? CurrentContract { get; }
    string? DiagnosticName { get; }
    string? VisibleWarning { get; }
    string? LastPresentationError { get; }
    bool IsPresenterAvailable { get; }

    event EventHandler<DisplayContract>? ContractChanged;
    event EventHandler<PreviewPresentationFailedEventArgs>? PresentationFailed;
    event EventHandler? PresentationRecoveryRequested;

    void ConfigureColorManagement(IColorManagementEngine colorManagement);
    void PresentNewest(PresentationBuffer frame, Action? onConsumed = null);
    void RefreshDisplayState();

    /// <summary>Platform-specific lines for the copied diagnostics; empty when there is nothing to add.</summary>
    string DescribePlatformDiagnostics();
}

public sealed class PreviewPresentationFailedEventArgs : EventArgs
{
    public PreviewPresentationFailedEventArgs(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        Error = error;
    }

    public Exception Error { get; }
    public bool IsStaleContract => Error is PresentationContractException;
}

internal static class PreviewPhysicalSize
{
    internal static PresentationPixelSize FromBounds(Size logicalBounds, double scale)
    {
        if (!double.IsFinite(logicalBounds.Width) || logicalBounds.Width < 0d)
            throw new ArgumentOutOfRangeException(nameof(logicalBounds), "Logical width must be finite and non-negative.");
        if (!double.IsFinite(logicalBounds.Height) || logicalBounds.Height < 0d)
            throw new ArgumentOutOfRangeException(nameof(logicalBounds), "Logical height must be finite and non-negative.");
        if (!double.IsFinite(scale) || scale <= 0d)
            throw new ArgumentOutOfRangeException(nameof(scale), "Render scaling must be finite and positive.");

        return new PresentationPixelSize(
            RoundDimension(logicalBounds.Width, scale, nameof(logicalBounds)),
            RoundDimension(logicalBounds.Height, scale, nameof(logicalBounds)));
    }

    private static int RoundDimension(double logical, double scale, string parameterName)
    {
        double physical = logical * scale;
        if (!double.IsFinite(physical) || physical > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                "Scaled preview dimension must fit in a positive Int32 pixel extent.");
        }

        double rounded = Math.Round(physical, MidpointRounding.AwayFromZero);
        return Math.Max(1, checked((int)rounded));
    }
}

/// <summary>
/// Controls whether the native HWND airspace island occludes Avalonia's managed emergency
/// preview. The container is exposed only while a native presenter actually owns visible output.
/// </summary>
internal static class PresentationGuarantee
{
    internal static bool IsEffective(DisplayContract? contract, bool presenterAvailable) =>
        presenterAvailable && contract?.IsWysiwygGuaranteed == true;
}

/// <summary>
/// <see cref="HighlightSoftProof.Fit"/>, remembered for one source scene. A composition is
/// captured on every pan, zoom and overlay toggle; the frame's pixels change far less often
/// than that, and the fit is a full pass over them. Keyed by scene identity: the view model
/// publishes a new scene object per render, and re-tagging the reference white happens after
/// the fit, so identity is the right key.
/// </summary>
internal sealed class SoftProofCache
{
    private PresentationScene? _source;
    private float _contentHeadroom;
    private float _displayHeadroom;
    private PresentationScene? _fitted;

    internal PresentationScene Fit(PresentationScene source, float contentHeadroom, float displayHeadroom)
    {
        if (_fitted is not null && ReferenceEquals(source, _source) &&
            contentHeadroom == _contentHeadroom && displayHeadroom == _displayHeadroom)
            return _fitted;

        _fitted = HighlightSoftProof.Fit(source, contentHeadroom, displayHeadroom);
        _source = source;
        _contentHeadroom = contentHeadroom;
        _displayHeadroom = displayHeadroom;
        return _fitted;
    }
}

internal interface IPreviewFrameSink
{
    DisplayContract Current { get; }
    void Present(PresentationBuffer frame);
}

internal interface IPreviewDispatcher
{
    void Post(Action action);
}

/// <summary>
/// Bounded exact-length buffer pool for packed preview frames.
///
/// <para>
/// Windows drains its mailbox inline (1 buffer in steady state), whereas macOS posts uploads to
/// the UI thread so up to three buffers can legitimately be live at once (one being packed on the
/// composition worker, one waiting in the mailbox, one uploading to Metal). Pooling exact-length
/// arrays with exclusive ownership eliminates per-frame LOH allocations (~66 MB at 4K) while
/// preventing the worker from ever overwriting a pending or in-flight upload.
/// </para>
/// </summary>
internal sealed class PackedPreviewBufferPool
{
    internal const int MaxBuffers = 3;

    private readonly object _gate = new();
    private readonly List<byte[]> _available = new(MaxBuffers);
    private int _length;

    internal byte[]? Rent(int requiredBytes)
    {
        if (requiredBytes <= 0) return null;
        lock (_gate)
        {
            if (_length != requiredBytes)
            {
                _length = requiredBytes;
                _available.Clear();
                return null;
            }
            int last = _available.Count - 1;
            if (last < 0) return null;
            byte[] buffer = _available[last];
            _available.RemoveAt(last);
            return buffer;
        }
    }

    internal void Return(byte[]? buffer)
    {
        if (buffer is null) return;
        lock (_gate)
        {
            if (buffer.Length != _length || _available.Count >= MaxBuffers) return;
            for (int i = 0; i < _available.Count; i++)
                if (ReferenceEquals(_available[i], buffer)) return;
            _available.Add(buffer);
        }
    }

    internal void Clear()
    {
        lock (_gate)
        {
            _available.Clear();
            _length = 0;
        }
    }
}

/// <summary>
/// A one-slot mailbox. Producers may be on any thread; only the newest not-yet-dispatched frame
/// is retained, and both enqueue and UI-thread drain validate against the live display contract.
/// </summary>
internal sealed class PreviewFrameMailbox : IDisposable
{
    private readonly object _gate = new();
    private readonly IPreviewFrameSink _sink;
    private readonly IPreviewDispatcher _dispatcher;
    private readonly Action<Exception> _onRejected;
    private PresentationBuffer? _pending;
    private Action? _pendingRelease;
    private bool _scheduled;
    private bool _disposed;

    internal PreviewFrameMailbox(
        IPreviewFrameSink sink,
        IPreviewDispatcher dispatcher,
        Action<Exception> onRejected)
    {
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(onRejected);
        _sink = sink;
        _dispatcher = dispatcher;
        _onRejected = onRejected;
    }

    internal void Enqueue(PresentationBuffer frame, Action? onConsumed = null)
    {
        ArgumentNullException.ThrowIfNull(frame);
        bool post = false;
        Action? superseded = null;
        bool accepted = false;
        try
        {
            lock (_gate)
            {
                ThrowIfDisposed();
                _sink.Current.Validate(frame);
                superseded = _pendingRelease;
                _pending = frame;
                _pendingRelease = onConsumed;
                accepted = true;
                if (!_scheduled)
                {
                    _scheduled = true;
                    post = true;
                }
            }
        }
        finally
        {
            if (!accepted) onConsumed?.Invoke();
        }

        superseded?.Invoke();
        if (!post) return;
        try
        {
            _dispatcher.Post(Drain);
        }
        catch
        {
            Action? failedRelease;
            lock (_gate)
            {
                _scheduled = false;
                _pending = null;
                failedRelease = _pendingRelease;
                _pendingRelease = null;
            }
            failedRelease?.Invoke();
            throw;
        }
    }

    public void Dispose()
    {
        Action? toRelease;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _pending = null;
            toRelease = _pendingRelease;
            _pendingRelease = null;
        }
        toRelease?.Invoke();
    }

    private void Drain()
    {
        PresentationBuffer? frame;
        Action? release;
        lock (_gate)
        {
            if (_disposed)
            {
                _scheduled = false;
                _pending = null;
                release = _pendingRelease;
                _pendingRelease = null;
                frame = null;
            }
            else
            {
                frame = _pending;
                release = _pendingRelease;
                _pending = null;
                _pendingRelease = null;
                _scheduled = false;
            }
        }

        if (frame is null)
        {
            release?.Invoke();
            return;
        }
        try
        {
            var trace = Services.RenderTrace.Start();
            _sink.Current.Validate(frame);
            _sink.Present(frame);
            if (trace is not null)
                Services.RenderTrace.Write($"native present {frame.Size.Width}x{frame.Size.Height}: {trace.ElapsedMilliseconds} ms ({(Dispatcher.UIThread.CheckAccess() ? "ui thread" : "worker")})");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _onRejected(ex);
        }
        finally
        {
            release?.Invoke();
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}

internal sealed class AvaloniaPreviewDispatcher : IPreviewDispatcher
{
    internal static AvaloniaPreviewDispatcher Instance { get; } = new();

    private AvaloniaPreviewDispatcher() { }

    // Render, not Background: the drain is the native present, the only step that puts a frame
    // on screen, and at Background it ran after every Input, Loaded and Render job — i.e. never
    // while a drag was in progress. The mailbox coalesces to the newest frame, so the higher
    // priority cannot flood the thread. (macOS still drains here; Windows no longer does — see
    // ThreadPoolPreviewDispatcher.)
    public void Post(Action action) =>
        Dispatcher.UIThread.Post(action, DispatcherPriority.Render);
}

/// <summary>
/// Drains the mailbox INLINE, on whatever thread enqueued the frame — on Windows that is the
/// composition worker — instead of on the UI thread.
///
/// <para>
/// Two attempts to keep the present on the UI thread failed, measured: raising the drain to
/// Render priority still left ~20 composed frames a second with one presented every second or
/// two, because during a drag the UI thread is consumed by the drag itself and Avalonia does not
/// reliably interleave posted jobs with that stream. Queueing the drain to the thread pool then
/// failed the same way for a different reason: the compositor's own Parallel.For keeps every pool
/// worker busy on its local queues, and the global-queue drain item waited until the compose
/// stream paused. Running it inline is the only scheduling that cannot be starved by either — and
/// it gives natural back-pressure: the worker does not start composing the next snapshot until
/// the current frame is on screen.
/// </para>
///
/// <para>
/// This is safe because the Windows backend and presenter are thread-safe by design — every
/// native call sits under their own locks, in a consistent order (backend → presenter →
/// display-contract lease) with the UI thread's Resize / Refresh — and a DXGI flip-model
/// swapchain may be presented from any thread. Failures are reported through the host's own
/// callback, which already marshals itself to the UI thread.
/// </para>
/// </summary>
internal sealed class InlinePreviewDispatcher : IPreviewDispatcher
{
    internal static InlinePreviewDispatcher Instance { get; } = new();

    private InlinePreviewDispatcher() { }

    public void Post(Action action) => action();
}
