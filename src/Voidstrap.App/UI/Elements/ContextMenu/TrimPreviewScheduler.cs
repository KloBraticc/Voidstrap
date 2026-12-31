namespace Voidstrap.UI.Elements.Overlay;

internal enum TrimPreviewState
{
    None,
    Loading,
    Ready,
    Unavailable,
}

internal readonly record struct TrimPreviewUpdate<TClip, TPicture>(
    TrimPreviewState State,
    TClip? Clip,
    long PositionMs,
    TPicture? Picture
)
where TClip : class
where TPicture : class;

internal sealed class TrimPreviewScheduler<TClip, TPicture> : IDisposable
    where TClip : class
    where TPicture : class
{
    private readonly record struct Pending(TClip Clip, long PositionMs, long Generation, long Version, long ReadyAt);

    private readonly Func<TClip, long, CancellationToken, Task<TPicture?>> _load;
    private readonly Action<TrimPreviewUpdate<TClip, TPicture>> _present;
    private readonly Action<Exception> _failed;
    private readonly int _settleMs;
    private CancellationTokenSource? _delay;
    private CancellationTokenSource? _loadCancel;
    private Pending? _desired;
    private Pending? _loading;
    private Task? _worker;
    private TClip? _activeClip;
    private TClip? _shownClip;
    private TPicture? _shownPicture;
    private long _shownPositionMs = -1;
    private long _shownGeneration;
    private long _generation;
    private long _version;
    private bool _visible;
    private bool _disposed;

    public TrimPreviewScheduler(
        Func<TClip, long, CancellationToken, Task<TPicture?>> load,
        Action<TrimPreviewUpdate<TClip, TPicture>> present,
        Action<Exception> failed,
        int settleMs = 100
    )
    {
        _load = load;
        _present = present;
        _failed = failed;
        _settleMs = Math.Max(0, settleMs);
    }

    public void SetVisible(bool visible)
    {
        if (_disposed || _visible == visible)
            return;
        _visible = visible;
        if (!visible)
        {
            _desired = null;
            CancelTransfers();
        }
    }

    public void Begin(TClip clip)
    {
        if (_disposed)
            return;
        _desired = null;
        CancelTransfers();
        _generation++;
        _activeClip = clip;
        ClearShown();
        _present(new TrimPreviewUpdate<TClip, TPicture>(TrimPreviewState.None, clip, 0, null));
    }

    public void End()
    {
        if (_disposed)
            return;
        TClip? clip = _activeClip;
        _desired = null;
        CancelTransfers();
        _generation++;
        _activeClip = null;
        ClearShown();
        if (clip != null)
            _present(new TrimPreviewUpdate<TClip, TPicture>(TrimPreviewState.None, clip, 0, null));
    }

    public void Request(TClip clip, long positionMs)
    {
        if (_disposed || !_visible || _activeClip is null || !ReferenceEquals(clip, _activeClip))
            return;
        long generation = _generation;
        if (IsShown(generation, clip, positionMs))
        {
            _desired = null;
            CancelTransfers();
            _present(new TrimPreviewUpdate<TClip, TPicture>(TrimPreviewState.Ready, clip, positionMs, _shownPicture));
            return;
        }
        if (_loading is { } loading && Same(loading, generation, clip, positionMs))
        {
            _desired = null;
            _delay?.Cancel();
            PresentLoading(clip, positionMs);
            return;
        }
        if (_desired is { } desired && Same(desired, generation, clip, positionMs))
            return;
        _desired = new Pending(clip, positionMs, generation, ++_version, Environment.TickCount64 + _settleMs);
        CancelTransfers();
        PresentLoading(clip, positionMs);
        if (_worker is not { IsCompleted: false })
            _worker = RunAsync();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _desired = null;
        CancelTransfers();
        _generation++;
        _activeClip = null;
        ClearShown();
    }

    private async Task RunAsync()
    {
        try
        {
            while (!_disposed)
            {
                if (
                    !_visible
                    || _activeClip is null
                    || _desired is not { } request
                    || request.Generation != _generation
                    || !ReferenceEquals(request.Clip, _activeClip)
                )
                    break;

                int remaining = (int)Math.Clamp(request.ReadyAt - Environment.TickCount64, 0, int.MaxValue);
                if (remaining > 0)
                {
                    using CancellationTokenSource delay = new();
                    _delay = delay;
                    try
                    {
                        await Task.Delay(remaining, delay.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        continue;
                    }
                    finally
                    {
                        if (ReferenceEquals(_delay, delay))
                            _delay = null;
                    }
                }

                if (
                    _disposed
                    || !_visible
                    || _activeClip is null
                    || request.Generation != _generation
                    || !ReferenceEquals(request.Clip, _activeClip)
                )
                    continue;
                if (_desired is not { } pending || !Same(pending, request.Generation, request.Clip, request.PositionMs))
                    continue;
                _desired = null;
                if (IsShown(request.Generation, request.Clip, request.PositionMs))
                {
                    _present(
                        new TrimPreviewUpdate<TClip, TPicture>(
                            TrimPreviewState.Ready,
                            request.Clip,
                            request.PositionMs,
                            _shownPicture
                        )
                    );
                    continue;
                }

                using CancellationTokenSource load = new();
                _loadCancel = load;
                _loading = request;
                TPicture? picture = null;
                bool canceled = false;
                bool failed = false;
                try
                {
                    picture = await _load(request.Clip, request.PositionMs, load.Token);
                }
                catch (OperationCanceledException error)
                {
                    canceled = load.IsCancellationRequested;
                    if (!canceled)
                    {
                        failed = true;
                        _failed(error);
                    }
                }
                catch (Exception error)
                {
                    failed = true;
                    _failed(error);
                }
                finally
                {
                    if (ReferenceEquals(_loadCancel, load))
                        _loadCancel = null;
                    if (_loading is { } active && active.Version == request.Version)
                        _loading = null;
                }

                if (
                    _disposed
                    || !_visible
                    || _activeClip is null
                    || request.Generation != _generation
                    || !ReferenceEquals(request.Clip, _activeClip)
                    || load.IsCancellationRequested
                    || canceled
                )
                    continue;
                bool stillRequested =
                    _desired is { } newer && Same(newer, request.Generation, request.Clip, request.PositionMs);
                if (_desired is not null && !stillRequested)
                    continue;
                if (stillRequested)
                    _desired = null;

                if (!failed && picture is not null)
                {
                    _shownClip = request.Clip;
                    _shownPicture = picture;
                    _shownPositionMs = request.PositionMs;
                    _shownGeneration = request.Generation;
                    _present(
                        new TrimPreviewUpdate<TClip, TPicture>(
                            TrimPreviewState.Ready,
                            request.Clip,
                            request.PositionMs,
                            picture
                        )
                    );
                }
                else
                {
                    ClearShown();
                    _present(
                        new TrimPreviewUpdate<TClip, TPicture>(
                            TrimPreviewState.Unavailable,
                            request.Clip,
                            request.PositionMs,
                            null
                        )
                    );
                }
            }
        }
        catch (Exception error)
        {
            _failed(error);
        }
        finally
        {
            _worker = null;
        }
    }

    private void PresentLoading(TClip clip, long positionMs)
    {
        TPicture? previous =
            _shownPicture != null && _shownGeneration == _generation && ReferenceEquals(_shownClip, clip)
                ? _shownPicture
                : null;
        _present(new TrimPreviewUpdate<TClip, TPicture>(TrimPreviewState.Loading, clip, positionMs, previous));
    }

    private void CancelTransfers()
    {
        _delay?.Cancel();
        _loadCancel?.Cancel();
        _loading = null;
    }

    private void ClearShown()
    {
        _shownClip = null;
        _shownPicture = null;
        _shownPositionMs = -1;
        _shownGeneration = 0;
    }

    private bool IsShown(long generation, TClip clip, long positionMs) =>
        _shownPicture != null
        && _shownGeneration == generation
        && ReferenceEquals(_shownClip, clip)
        && _shownPositionMs == positionMs;

    private static bool Same(Pending pending, long generation, TClip clip, long positionMs) =>
        pending.Generation == generation
        && ReferenceEquals(pending.Clip, clip)
        && pending.PositionMs == positionMs;
}
