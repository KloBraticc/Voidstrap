using Voidstrap.Integrations.FrameGeneration;
using Voidstrap.Integrations.FrameWarp;
using Voidstrap.Integrations.RiShade;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Voidstrap.Integrations.Overlays
{
    internal sealed partial class OverlayCompositor
    {
        private const uint QueuedFrames = 16;
        private const int FewestOutputs = 5;
        private const int LargestOutputs = 8;
        private const int MostOutputs = 12;
        private const int OutputPixels = 34_000_000;
        private const int SpareOutputs = 4;
        private const double GpuWindowMs = 1000;
        private const double CostlyGpuShare = 0.08;
        private const double UselessGpuShare = 0.15;
        private const double LongestShutterMs = 8;
        private const double LongestMomentGapMs = 2;
        private const int MostFailures = 4;
        private const long RetryMs = 2000;

        private readonly FrameTimeline _timeline = new();
        private readonly GenerationLoad _load = new();
        private readonly MomentLoad _moments = new();
        private readonly RenderImage?[] _history = new RenderImage?[FrameTimeline.Capacity + 1];
        private readonly WaitHandle[] _slotSignals = new WaitHandle[3];
        private FrameInterpolator? _interpolator;
        private GenerationDetail? _detail;
        private GpuBatches? _batches;
        private ProcessGpuTime? _gpuTime;
        private SlotTimer? _slotTimer;
        private RenderImage? _lastReal;
        private int _historyCount;
        private int _analyzed;
        private bool _redraw;
        private bool _timesOnly;
        private int _frameGenFailures;
        private long _frameGenRetryAt;
        private bool _unlimited;
        private long _extra;
        private readonly List<double> _gpuTimes = [];
        private double _gpuWindowStartMs;
        private double _gpuTimeMs;
        private double _batchMs;
        private double _gpuShare;
        private int _batchCount;

        private readonly Queue<OutputImage> _ready = new();
        private readonly Stack<OutputImage> _free = new();
        private OutputImage? _retired;
        private int _outputs;

        private OverlayHud? _readout;
        private OutputImage? _readoutImage;
        private bool _readoutFailed;
        private double _readoutMs;
        private long _readoutCaptured;
        private long _readoutPresented;
        private long _readoutExtra;
        private long _readoutGenerated;

        private void SyncFrameGen(bool on)
        {
            if (on == (_interpolator != null))
            {
                SyncUnlimited();
                return;
            }
            if (!on)
            {
                ReleaseFrameGen();
                App.Logger.WriteLine(LOG_IDENT, "Frame Generation stage detached");
                return;
            }
            if (_frameGenFailures >= MostFailures || Environment.TickCount64 < _frameGenRetryAt || !MotionPreparation.Finished)
                return;
            if (LacksCompute())
            {
                _frameGenFailures = MostFailures;
                App.Logger.WriteLine(LOG_IDENT, "Frame Generation stays off, it needs a graphics card and driver with feature level 11");
                return;
            }
            try
            {
                _slotTimer ??= new SlotTimer();
                _gpuTime ??= new ProcessGpuTime(_device!);
                _detail ??= new GenerationDetail(SharesMemory());
                _unlimited = FrameGenSettings.Unlimited;
                _batches = new GpuBatches(_device!, _context!);
                _interpolator = new FrameInterpolator(_device!, _context!);
                ResizeFrameGen();
                WarmUp();
                App.Logger.WriteLine(LOG_IDENT, "Frame Generation stage attached, " + DescribeMode());
            }
            catch (Exception ex)
            {
                FailFrameGen(ex);
            }
        }

        private void SyncUnlimited()
        {
            if (_interpolator == null)
                return;
            if (_unlimited == FrameGenSettings.Unlimited)
                return;
            try
            {
                _unlimited = !_unlimited;
                ResizeInterpolator();
                _timeline.DropFrames();
                _historyCount = 0;
                _lastReal = null;
                WarmUp();
                App.Logger.WriteLine(LOG_IDENT, "Frame Generation mode changed, " + DescribeMode());
            }
            catch (Exception ex)
            {
                FailFrameGen(ex);
            }
        }

        private void ResizeInterpolator()
        {
            _interpolator?.Resize(_width, _height, _detail!.WorkPixels, _unlimited ? Moments.Most : 1);
            _analyzed = 0;
        }

        private string DescribeMode() =>
            (_unlimited ? "unlimited, " : "") + "it starts once Roblox runs below the display rate";

        private bool LacksCompute() => _device!.FeatureLevel < FeatureLevel.Level_11_0 || RendersInSoftware();

        private bool RendersInSoftware()
        {
            using IDXGIDevice dxgiDevice = _device!.QueryInterface<IDXGIDevice>();
            using IDXGIAdapter adapter = dxgiDevice.GetAdapter();
            using IDXGIAdapter1 described = adapter.QueryInterface<IDXGIAdapter1>();
            return (described.Description1.Flags & AdapterFlags.Software) != 0;
        }

        private void FailFrameGen(Exception ex)
        {
            const string LOG_IDENT = "OverlayCompositor::FailFrameGen";
            App.Logger.WriteException(LOG_IDENT, ex);
            _deviceLost |= _device!.DeviceRemovedReason.Failure;
            _frameGenRetryAt = Environment.TickCount64 + (RetryMs << _frameGenFailures++);
            ReleaseFrameGen();
            App.Logger.WriteWarning(
                LOG_IDENT,
                _frameGenFailures < MostFailures
                    ? "Frame Generation tries again in a moment, Roblox shows its own frames until then"
                    : "Frame Generation stays off for this session, the overlay keeps running without it"
            );
        }

        private void WarmUp()
        {
            RenderImage before = _history[0] ??= CreateImage(), after = _history[1] ??= CreateImage();
            _context!.ClearRenderTargetView(before.Target, new Color4(0, 0, 0, 1));
            _context.ClearRenderTargetView(after.Target, new Color4(1, 1, 1, 1));
            OutputImage image = TakeOutput();
            _batches!.Begin();
            _interpolator!.Push(null, before.Read);
            _interpolator.Push(before.Read, after.Read);
            _interpolator.Render(before.Read, after.Read, [0.5f], 1, image.Target);
            if (_unlimited)
                _interpolator.Render(before.Read, after.Read, [0.5f, 1], 0.5f, image.Target);
            image.Chain.Present(0, PresentFlags.None);
            _batches.End(double.NaN);
            _free.Push(image);
            _analyzed = 0;
        }

        private void ReleaseFrameGen()
        {
            _interpolator?.Dispose();
            _interpolator = null;
            _batches?.Dispose();
            _batches = null;
            _unlimited = false;
            ResetFrameGen();
        }

        private void ResizeFrameGen()
        {
            ResizeInterpolator();
            ResizeWarp();
            ResetFrameGen();
        }

        private void RestFrameGen()
        {
            KeepTimes(false);
            _timeline.Rest();
            DropReady();
            _historyCount = 0;
            _analyzed = 0;
            _lastReal = null;
            ResetWarp();
        }

        private void ResumeFrameGen()
        {
            _timeline.Resume();
            _load.Resume(QpcMs);
            _load.Forgive();
            if (_frameGenFailures < MostFailures)
                _frameGenRetryAt = 0;
        }

        private void ResetFrameGen()
        {
            _timeline.Reset(1000 / _refreshHz);
            ReleaseImages();
            ResetWarp();
        }

        private void RetireOutput(OutputImage? image)
        {
            if (image == null || image == _output || image == _readoutImage)
                return;
            if (_retired != null)
                _free.Push(_retired);
            _retired = image;
        }

        private void ReleaseImages()
        {
            for (int i = 0; i < _history.Length; i++)
            {
                _history[i]?.Dispose();
                _history[i] = null;
            }
            _historyCount = 0;
            _timesOnly = false;
            _analyzed = 0;
            _lastReal = null;
            if (_onScreen != _output && _onScreen != _readoutImage)
            {
                _onScreen?.Dispose();
                _onScreen = null;
            }
            _steered?.Dispose();
            _steered = null;
            _retired?.Dispose();
            _retired = null;
            while (_ready.TryDequeue(out OutputImage? image))
                image.Dispose();
            while (_free.TryPop(out OutputImage? image))
                image.Dispose();
            _outputs = 0;
            SyncQueue();
        }

        private void SyncQueue() => SetQueuedFrames(_timeline.Generating || _warp != null ? QueuedFrames : 2);

        private void ObserveFrame(double capturedMs)
        {
            if (_interpolator == null && _warp == null)
                return;
            double now = QpcMs;
            _timeline.TryBeginSlot(now);
            _timeline.AddFrame(capturedMs, now);
            while (_timeline.Count > 2)
                _timeline.RemoveOldest();
            if (_interpolator != null)
                UpdateMode();
        }

        private void UpdateMode()
        {
            if (!_timeline.UpdateMode(QpcMs))
                return;
            _timeline.DropFrames();
            if (_timeline.Generating)
            {
                SyncQueue();
                _load.Start(QpcMs);
                _batches!.WaitMs = 0;
            }
            else
                ReleaseImages();
            App.Logger.WriteLine(
                LOG_IDENT,
                _timeline.Generating
                    ? $"Generating frames, Roblox runs at {1000 / _timeline.IntervalMs:0} fps on a {_refreshHz:0}Hz display"
                    : $"Frame Generation is idle, Roblox runs at {1000 / _timeline.IntervalMs:0} fps on a {_refreshHz:0}Hz display"
            );
        }

        private void PauseFrameGen(string reason, bool costly)
        {
            double pauseMs = _load.Pause(QpcMs, costly);
            _moments.Ease(QpcMs);
            _timeline.Pause(QpcMs + pauseMs);
            DropReady();
            _historyCount = 0;
            _analyzed = 0;
            _lastReal = null;
            SyncQueue();
            App.Logger.WriteLine(LOG_IDENT, $"Frame Generation paused for {pauseMs / 1000:0} s, {reason}, Roblox shows its own frames");
        }

        private void DropReady()
        {
            while (_ready.TryDequeue(out OutputImage? image))
                _free.Push(image);
        }

        private void Generate(CancellationToken token)
        {
            try
            {
                if (RecoverClosedCapture())
                    return;
                WaitForSlot(token);
                if (_timeline.TryBeginSlot(QpcMs))
                    ShowSlot();
                if (CaptureHistory())
                {
                    ClearCaptureStall();
                    ShowRealFrame();
                }
                else if (HandleCaptureStall())
                    return;
                GenerateAhead(double.PositiveInfinity);
            }
            catch (Exception ex)
            {
                FailFrameGen(ex);
            }
        }

        private void GenerateAhead(double untilMs)
        {
            try
            {
                UpdateMode();
                if (_timeline.Generating && !_load.KeepsUp(QpcMs, _timeline.IntervalMs))
                    PauseFrameGen("the graphics card is too busy", false);
                if (_timeline.Generating)
                    RenderAhead(untilMs);
            }
            catch (Exception ex)
            {
                FailFrameGen(ex);
            }
        }

        private void WaitForSlot(CancellationToken token)
        {
            double wait = _timeline.NextSlotMs - QpcMs;
            if (wait <= 0)
                return;
            _slotTimer!.Start(wait);
            _slotSignals[0] = _slotTimer;
            _slotSignals[1] = _wgc!.FrameReady;
            _slotSignals[2] = token.WaitHandle;
            WaitHandle.WaitAny(_slotSignals, 100);
        }

        private bool CaptureHistory()
        {
            bool fresh = false;
            while (true)
            {
                using CapturedFrame? frame = _wgc!.TakeFrame();
                if (frame == null || !_wgc.Fits(frame, _width, _height, _margins) || !AddHistory(frame))
                    return fresh;
                fresh = true;
                _captured++;
                if (!_load.Proven && _onScreen != _output)
                    _presented++;
            }
        }

        private bool AddHistory(CapturedFrame frame)
        {
            RenderImage next = _history[_historyCount] ??= CreateImage();
            _captureSrcMs = next.CapturedMs = frame.CapturedMs;
            if (!(_effects != null ? DrawFrame(frame, next.Target) : CopyFrame(frame, next.Texture)))
                return false;
            _load.FrameCaptured(QpcMs, _timeline.IntervalMs, _timeline.DelayMs);
            if (next == _lastReal)
                _lastReal = null;
            _historyCount++;
            _timeline.AddFrame(frame.CapturedMs, QpcMs);
            while (_historyCount > _timeline.Count)
                DropOldestImage();
            return true;
        }

        private void ShowRealFrame()
        {
            if (_load.Proven || _onScreen != _output)
                return;
            DrawBlit(_psPass!, _output!.Target, _history[_historyCount - 1]!.Read);
            Present();
        }

        private void DropOldestImage()
        {
            RenderImage? oldest = _history[0];
            Array.Copy(_history, 1, _history, 0, _history.Length - 1);
            _history[^1] = oldest;
            _historyCount--;
            _analyzed = Math.Max(0, _analyzed - 1);
        }

        private void ShowSlot()
        {
            if (NextOutput(_timeline.SlotMs + _timeline.RefreshMs / 2) is not OutputImage next)
                return;
            ShowOutput(next);
            _presented++;
            _extra += next.Moments - 1;
        }

        private OutputImage? NextOutput(double untilMs)
        {
            MeasureGpu();
            if (_retired != null)
                _free.Push(_retired);
            _retired = null;
            OutputImage? next = null;
            while (
                _ready.TryPeek(out OutputImage? image)
                && image.SlotMs < untilMs
                && image.Batch < _batches!.Finished
            )
            {
                if (next != null)
                {
                    _free.Push(next);
                    _late++;
                }
                next = _ready.Dequeue();
            }
            AdaptPace();
            if (next == null)
                return null;
            _load.ImageReady(QpcMs);
            if (_load.Proven)
                return next;
            _free.Push(next);
            return null;
        }

        private void AdaptPace()
        {
            double now = QpcMs, waitMs = _batches!.WaitMs;
            if (!_unlimited || _moments.Count == 1)
                _load.Adapt(now, waitMs, _timeline.IntervalMs, _timeline.MostStep);
            else if (_load.TakeSlow(now, waitMs, _timeline.IntervalMs))
                _moments.Ease(now);
        }

        private void RenderAhead(double untilMs)
        {
            if (_batches!.Sent - _batches.Finished > 2)
                return;
            bool started = false;
            double pairStartMs = double.NaN;
            int room = Math.Clamp(OutputPixels / (_width * _height), LargestOutputs, MostOutputs);
            int most = Math.Clamp((int)Math.Ceiling((_timeline.IntervalMs + _batches.WaitMs) / _timeline.RefreshMs) + SpareOutputs, FewestOutputs, room);
            int step, left = _unlimited ? _moments.Burst : int.MaxValue;
            _timeline.PictureMs = _unlimited ? _timeline.RefreshMs : FrameGenSettings.PictureMs(_timeline.IntervalMs, _timeline.RefreshMs);
            while (
                left > 0
                && QpcMs < untilMs
                && (_free.Count > 0 || _outputs < most)
                && _timeline.TryPlan(step = _timeline.NextStep(_load.Step), _batches.WaitMs, out double slotMs)
            )
            {
                _timeline.Took(step);
                if (!started)
                    _batches.Begin();
                started = true;
                OutputImage? image =
                    _unlimited && _moments.Count > 1 && _timeline.FreshMs > 0 ? RenderMoments(step, ref pairStartMs) : RenderMoment(ref pairStartMs);
                if (image == null)
                    continue;
                left -= image.Moments;
                image.SlotMs = slotMs;
                image.Batch = _batches.Sent;
                _ready.Enqueue(image);
                if (!FinishImage(image))
                    return;
            }
            if (started)
                _batches.End(pairStartMs);
        }

        private OutputImage? RenderMoment(ref double pairStartMs)
        {
            double position = _timeline.Position();
            PreparePair(ref pairStartMs);
            RenderImage? real =
                position <= 0 ? _history[0]
                : position >= 1 ? _history[1]
                : null;
            if (real != null && real == _lastReal && (_warp != null || !_redraw))
                return null;
            OutputImage image = TakeOutput(position, 1);
            if (real != null)
                DrawBlit(_psPass!, image.Target, real.Read);
            else
                Interpolate([(float)position], 1, image);
            _lastReal = real;
            return image;
        }

        private OutputImage RenderMoments(int step, ref double pairStartMs)
        {
            int moments = _moments.Count, done = 0, count = 0;
            double untilMs = _timeline.ShownMs, spanMs = Math.Min(_timeline.FreshMs, ShutterMs(moments) * step);
            Span<float> positions = stackalloc float[Moments.Most];
            OutputImage? image = null;
            _lastReal = null;
            for (int i = 1; i <= moments; i++)
            {
                double atMs = untilMs - spanMs * (moments - i) / moments;
                if (count > 0 && _timeline.Leaves(atMs))
                {
                    image = Merge(positions[..count], done += count, image, moments, ref pairStartMs);
                    count = 0;
                }
                positions[count++] = (float)_timeline.Reach(atMs);
            }
            return Merge(positions[..count], done + count, image, moments, ref pairStartMs);
        }

        private OutputImage Merge(ReadOnlySpan<float> positions, int done, OutputImage? image, int moments, ref double pairStartMs)
        {
            PreparePair(ref pairStartMs);
            image ??= TakeOutput(positions[^1], moments);
            image.Place = PlaceAt(positions[^1]);
            Interpolate(positions, positions.Length / (float)done, image);
            return image;
        }

        private double ShutterMs(int moments) => Math.Min(Math.Min(_timeline.RefreshMs, LongestShutterMs), moments * LongestMomentGapMs);

        private void Interpolate(ReadOnlySpan<float> positions, float weight, OutputImage image)
        {
            _interpolator!.Render(_history[0]!.Read, _history[1]!.Read, positions, weight, image.Target);
            if (_load.Proven)
                _generated += positions.Length;
        }

        private void PreparePair(ref double pairStartMs)
        {
            while (_historyCount > _timeline.Count)
                DropOldestImage();
            if (AnalyzePair())
                pairStartMs = _timeline.StartPair(QpcMs);
        }

        private FramePlace PlaceAt(double position) => new(_history[0]!.CapturedMs, _history[1]!.CapturedMs, position);

        private OutputImage TakeOutput(double position, int moments)
        {
            OutputImage image = TakeOutput();
            image.Place = PlaceAt(position);
            image.Moments = moments;
            _moments.Made(moments);
            _redraw &= _warp != null;
            return image;
        }

        private OutputImage TakeOutput()
        {
            if (_free.TryPop(out OutputImage? image))
                return image;
            _outputs++;
            return CreateOutput(2);
        }

        private bool AnalyzePair()
        {
            if (_analyzed == 0)
            {
                _interpolator!.Reset();
                _interpolator.Push(null, _history[0]!.Read);
                _analyzed = 1;
            }
            if (_analyzed != 1)
                return false;
            _interpolator!.Push(_history[0]!.Read, _history[1]!.Read, _warp?.Between(_history[0]!.CapturedMs, _history[1]!.CapturedMs) ?? default);
            _analyzed = 2;
            return true;
        }

        private void MeasureGpu()
        {
            while (_batches!.TryFinish(out double busyMs, out double pairStartMs))
            {
                _batchCount++;
                if (!double.IsNaN(busyMs))
                {
                    _gpuTimes.Add(busyMs);
                    _batchMs += busyMs;
                }
                if (!double.IsNaN(pairStartMs))
                    _timeline.PairReady(pairStartMs);
            }
            double now = QpcMs;
            double window = now - _gpuWindowStartMs;
            if (window < GpuWindowMs)
                return;
            double gpuTimeMs = _gpuTime!.ReadMs();
            double usedMs = gpuTimeMs - _gpuTimeMs;
            _gpuTimeMs = gpuTimeMs;
            double batchMs = double.NaN;
            if (_gpuTimes.Count > 0)
            {
                _gpuTimes.Sort();
                batchMs = _gpuTimes[_gpuTimes.Count / 2] * _batchCount;
            }
            bool measured = window < GpuWindowMs * 1.2 && _batchCount > 0;
            _gpuTimes.Clear();
            _batchCount = 0;
            _gpuWindowStartMs = now;
            double share = (double.IsNaN(batchMs) || usedMs < batchMs ? usedMs : batchMs) / window;
            _gpuShare = measured && double.IsFinite(share) ? share : 0;
            if (_gpuShare > 0)
                AdaptDetail(window);
        }

        private void AdaptDetail(double windowMs)
        {
            int before = _detail!.WorkPixels;
            double idle = _gpuTime!.ReadIdle(), taken = _gpuShare * (1 - (double.IsFinite(idle) ? idle : 0));
            double single = _unlimited ? _moments.Single(taken) : taken;
            if (_unlimited && _load.Step == 1)
                _moments.Adapt(QpcMs, _gpuShare, idle, windowMs);
            if (_detail.Adapt(single, windowMs))
            {
                ResizeInterpolator();
                App.Logger.WriteLine(
                    LOG_IDENT,
                    $"Frame Generation took {_gpuShare * 100:0} percent of the graphics card, using {(_detail.WorkPixels < before ? "less" : "more")} detailed motion now"
                );
                return;
            }
            if (_detail.Exhausted && taken > CostlyGpuShare && !_load.Reduce(QpcMs, _timeline.MostStep) && taken > UselessGpuShare)
                PauseFrameGen($"it needs {_gpuShare * 100:0} percent of the graphics card", true);
        }

        private void SyncReadout(bool rate, bool delay)
        {
            const string LOG_IDENT = "OverlayCompositor::SyncReadout";
            if (!rate && !delay || _readoutFailed)
            {
                _readout?.Dispose();
                _readout = null;
                return;
            }
            double now = QpcMs;
            double seconds = (now - _readoutMs) / 1000;
            if (_readout != null && seconds < 1)
                return;
            try
            {
                bool first = _readout == null;
                _readout ??= new OverlayHud(_device!);
                string rates = !rate ? "" : first ? "FPS" : DescribeRate(seconds), delays = !delay ? "" : first ? "ms" : DescribeDelay();
                _redraw |= _readout.Update(_context!, rate && delay ? rates + "\n" + delays : rates + delays);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
                _readoutFailed = true;
            }
            RestartReadout();
        }

        private void RestartReadout()
        {
            _readoutMs = QpcMs;
            _readoutCaptured = _captured;
            _readoutPresented = _presented;
            _readoutExtra = _extra;
            _readoutGenerated = _generated;
        }

        private string DescribeRate(double seconds)
        {
            double captured = (_captured - _readoutCaptured) / seconds, presented = (_presented - _readoutPresented + _extra - _readoutExtra) / seconds;
            return _generated > _readoutGenerated || _extra > _readoutExtra ? $"{captured:0} → {presented:0} FPS" : $"{captured:0} FPS";
        }

        private void ShowNative()
        {
            if (_readout == null)
                HideOutput();
            else
                ShowReadout();
            HideWarp();
        }

        private void ShowReadout()
        {
            if (_onScreen == _readoutImage && _outputShown && !_redraw)
                return;
            _redraw = false;
            _readoutImage ??= new OutputImage(_factory!, _device!, OverlayHud.Width, OverlayHud.Height, 2, AlphaMode.Premultiplied);
            ShowOutput(_readoutImage);
            _context!.ClearRenderTargetView(_readoutImage.Target, new Color4(0, 0, 0, 0));
            DrawOverlay(_readoutImage.Target, _readout!.Read, 0, 0, OverlayHud.Width, OverlayHud.Height);
            _readoutImage.Chain.Present(0, PresentFlags.None);
            _context.Flush();
        }

        private void DrawReadout(ID3D11RenderTargetView target)
        {
            if (_readout != null)
                DrawOverlay(target, _readout.Read, HudX, HudY, OverlayHud.Width, OverlayHud.Height);
        }
    }
}
