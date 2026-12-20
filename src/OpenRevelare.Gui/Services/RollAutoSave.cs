using Avalonia.Threading;
using OpenRevelare.Application;

namespace OpenRevelare.Gui.Services;

/// <summary>Schedules roll autosaves on the UI dispatcher.</summary>
public sealed class RollAutoSave
{
    private readonly AutoSaveCoordinator _coordinator;
    private readonly DispatcherTimer _timer;

    /// <param name="flush">Persist the roll. Called on the UI thread.</param>
    public RollAutoSave(Func<Task> flush)
    {
        _coordinator = new AutoSaveCoordinator(flush);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += OnTick;
    }

    public bool IsDirty => _coordinator.IsDirty;

    public void MarkDirty()
    {
        _coordinator.MarkDirty();
        if (!_timer.IsEnabled) _timer.Start();
    }

    public void Discard()
    {
        _coordinator.Discard();
        _timer.Stop();
    }

    public async Task<bool> FlushAsync()
    {
        bool saved = await _coordinator.FlushAsync();
        if (!_coordinator.IsDirty) _timer.Stop();
        return saved;
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        if (_coordinator.TryStartIdleFlush() is { } write) await write;
        if (!_coordinator.IsDirty) _timer.Stop();
    }
}
