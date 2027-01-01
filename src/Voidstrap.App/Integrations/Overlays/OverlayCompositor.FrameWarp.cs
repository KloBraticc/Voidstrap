using System.Numerics;
using Voidstrap.Integrations.FrameGeneration;
using Voidstrap.Integrations.FrameWarp;
using Voidstrap.Integrations.RiShade;
using Vortice.Direct3D11;
using Interop = Voidstrap.Integrations.AntiAliasing.AntiAliasingInterop;

namespace Voidstrap.Integrations.Overlays
{
    internal sealed partial class OverlayCompositor
    {
        private const int WarpOutputCount = 5;
        private const int MostPaints = 3;
        private const int MostWaitingTimes = 8;
        private const double RadiansPerCount = Math.PI / 360;
        private const double WarpLingerMs = 5000;
        private const double SteerLeadMs = 1.3;
        private const double LatestSteerMs = 0.5;
        private const double TimerSlackMs = 0.1;
        private const double WorkMs = 0.6;
        private const double WarpWindowMs = 1000;
        private const double LagPace = 0.05;
        private const double TookPace = 0.2;
        private const double OwnMovementMs = 1000;
        private const double LongestLeadMs = 15;
        private const double LongestBehindMs = 150;
        private const double MostFramesBehind = 5;
        private const double LongestStillMs = 300;
        private const double WarpHoldMs = 1000;
        private const double HeldLogMs = 10000;
        private const double UnlimitedWarpShare = 0.7;

        private readonly WaitHandle[] _drawingSignals = new WaitHandle[4];
        private readonly List<WarpOutput> _warpOutputs = [];
        private readonly Queue<double> _waitingTimes = new();
        private WarpEngine? _warp;
        private WarpScreen? _warpScreen;
        private WarpFeed? _feed;
        private WarpLoad? _warpLoad;
        private LayerGauge? _layerGauge;
        private LookInput? _look;
        private WarpOutput? _warpOutput;
        private OutputImage? _steered;
        private bool _warpFailed;
        private bool _warpReady;
        private bool _warpShown;
        private int _warpMargin;
        private double _servedMs;
        private double _analyseAtMs;
        private double _pushedMs;
        private double _tookMs;
        private double _lagMs;
        private double _ageMs;
        private double _warpWindowStartMs;
        private double _warpGpuMs;
        private double _warpShare;
        private double _paintMs;
        private double _paintedForMs;
        private double _warpHoldMs;
        private double _warpHeldLogMs = double.NegativeInfinity;
        private double _arrivedMs;
        private double _pairStartMs;
        private double _spanMs;

        private bool HasEffects => _aaAttached || _mbAttached;

        private bool Warping => _warp != null && _wgc != null && _look!.SinceHeld(QpcMs) < WarpLingerMs;

        private bool Steering => Warping && _warp!.Ready && QpcMs >= _warpHoldMs;

        private double UsualLatencyMs => _lagMs + _ageMs;

        private double WarpLatencyMs => SteerLeadMs + _timeline.RefreshMs / 2 + _look!.Path.LateMs / 2;

        private void SyncWarp(bool on)
        {
            const string LOG_IDENT = "OverlayCompositor::SyncWarp";
            if (on && _warp == null && WarpPreparation.Finished)
                AttachWarp();
            else if (!on && _warp != null)
            {
                ReleaseWarp();
                App.Logger.WriteLine(LOG_IDENT, "Frame Warp stage detached");
            }
            if (_look == null)
                return;
            _look.Listening = Interop.GetForegroundWindow() == _robloxHwnd;
            if (_timeline.IntervalMs > 0)
                _look.IntervalMs = _timeline.IntervalMs;
        }

        private void AttachWarp()
        {
            const string LOG_IDENT = "OverlayCompositor::AttachWarp";
            if (RendersInSoftware())
            {
                _warpFailed = true;
                App.Logger.WriteLine(LOG_IDENT, "Frame Warp stays off, Windows has no graphics card driver it can use");
                return;
            }
            try
            {
                _slotTimer ??= new SlotTimer();
                _gpuTime ??= new ProcessGpuTime(_device!);
                _look = new LookInput();
                _look.ReadSettings();
                string source = _look.Source;
                _warpScreen = new WarpScreen(_hwnd);
                _feed = new WarpFeed(_device!, _factory!, _warpScreen);
                if (_wgc != null && !OpenCapture())
                    throw new InvalidOperationException("Windows does not capture Roblox for Frame Warp");
                _warp = new WarpEngine(_device!, _context!, _look.Path);
                _warpLoad = new WarpLoad(SharesMemory());
                ResizeFrameGen();
                App.Logger.WriteLine(
                    LOG_IDENT,
                    $"Frame Warp stage attached, mouse sensitivity {_look.Sensitivity:0.###}, {source}, step {_warpLoad.Step + 1} of {WarpEffort.Steps.Length}, it starts once it knows how the camera follows the mouse"
                );
            }
            catch (Exception ex)
            {
                FailWarp(ex);
            }
        }

        private void FailWarp(Exception ex)
        {
            const string LOG_IDENT = "OverlayCompositor::FailWarp";
            App.Logger.WriteException(LOG_IDENT, ex);
            _deviceLost |= _device!.DeviceRemovedReason.Failure;
            _warpFailed = true;
            ReleaseWarp();
            App.Logger.WriteWarning(LOG_IDENT, "Frame Warp stays off for this session, the overlay keeps running without it");
        }

        private void ReleaseWarp()
        {
            _look?.Dispose();
            _look = null;
            HideWarp();
            ReleaseImages();
            ReleaseWarpOutputs();
            WarpFeed? feed = _feed;
            _feed = null;
            if (_wgc != null)
                OpenCapture();
            feed?.Dispose();
            _warp?.Dispose();
            _warp = null;
            _layerGauge?.Dispose();
            _layerGauge = null;
            _warpScreen?.Dispose();
            _warpScreen = null;
            _warpReady = false;
            ResetFrameGen();
        }

        private void ResizeWarp()
        {
            if (_warp == null)
                return;
            HideWarp();
            ReleaseWarpOutputs();
            _warpMargin = Math.Clamp(_height / 20, 32, 144);
            _warp.Resize(_width, _height, _warpLoad!.Effort);
            _warpScreen!.Resize(_width, _height, _warpMargin);
            for (int i = 0; i < WarpOutputCount; i++)
                _warpOutputs.Add(new WarpOutput(_factory!, _device!, _width, _height, _warpMargin));
            ResetWarp();
        }

        private void ResetWarp()
        {
            _servedMs = _paintedForMs = _analyseAtMs = _tookMs = _paintMs = _warpHoldMs = _spanMs = 0;
            if (_warp == null)
                return;
            HideWarp();
            _waitingTimes.Clear();
            _feed!.Reset();
            _warp.Restart();
            _look!.Listening = false;
            SyncQueue();
        }

        private void HideWarp()
        {
            if (!_warpShown && _warpOutput == null)
                return;
            _warpShown = false;
            _warpScreen?.Use(null);
            _warpScreen?.Show(false);
            LayerCompositor.Commit();
            double freeMs = QpcMs + _timeline.RefreshMs;
            _warpOutput?.FreeMs = freeMs;
            _warpOutput = null;
            _warpScreen?.Fill(null);
            _feed?.Rest(freeMs);
            RetireOutput(_steered);
            _steered = null;
        }

        private void ReleaseWarpOutputs()
        {
            foreach (WarpOutput output in _warpOutputs)
                output.Dispose();
            _warpOutputs.Clear();
            _warpOutput = null;
        }

        private void Warp(CancellationToken token)
        {
            try
            {
                if (RecoverClosedCapture())
                    return;
                double shownMs = NextShownMs(), steerMs = shownMs - SteerLeadMs;
                WaitForSteer(steerMs, token);
                _timeline.TryBeginSlot(QpcMs);
                _look!.Catch();
                FinishPaint();
                FinishAnalysis();
                if (TakeNewest())
                    ClearCaptureStall();
                else if (HandleCaptureStall())
                    return;
                if (QpcMs >= steerMs - TimerSlackMs)
                    SteerNewest(shownMs);
                else if (QpcMs > steerMs - WorkMs)
                    return;
                bool steering = Steering;
                if (steering && _warpOutput != null)
                    UpdateWarpMode();
                else
                    CopyNewest();
                if (steering)
                    PaintNext();
                if (_timeline.Generating && (!steering || _warpOutput == null))
                {
                    KeepTimes(false);
                    GenerateAhead(NextShownMs() - SteerLeadMs - WorkMs);
                }
                if (Warping)
                    AnalyseNewest();
                MeasureWarp();
            }
            catch (Exception ex)
            {
                FailWarp(ex);
            }
        }

        private double NextShownMs()
        {
            double now = QpcMs, refresh = _timeline.RefreshMs;
            _timeline.TryBeginSlot(now);
            double earliest = Math.Max(now + LatestSteerMs, _servedMs + refresh / 2);
            return _timeline.SlotMs + Math.Ceiling((earliest - _timeline.SlotMs) / refresh) * refresh;
        }

        private void WaitForSteer(double steerMs, CancellationToken token)
        {
            double wait = steerMs - QpcMs;
            if (wait <= 0)
                return;
            _slotTimer!.Start(wait);
            WaitHandle[] signals = _slotSignals;
            if (_feed!.Drawing is WaitHandle drawing)
            {
                signals = _drawingSignals;
                signals[3] = drawing;
            }
            signals[0] = _slotTimer;
            signals[1] = _wgc!.FrameReady;
            signals[2] = token.WaitHandle;
            WaitHandle.WaitAny(signals, 100);
        }

        private void FinishAnalysis()
        {
            double now = QpcMs;
            if (!_warp!.TryFinish(now))
                return;
            _tookMs += (now - _pushedMs - _tookMs) * TookPace;
            AddTimes(_warp.AnalysedMs);
            if (_warpOutput != null && _timeline.Generating && !double.IsNaN(_pairStartMs))
                _timeline.PairReady(_pairStartMs - _paintMs - _timeline.RefreshMs * 1.5);
            _looks++;
            _lagMs += (_warp.Tracker.LagMs - _lagMs) * (_warpReady ? LagPace : 1);
            if (_warp.Ready == _warpReady)
                return;
            _warpReady = _warp.Ready;
            App.Logger.WriteLine(LOG_IDENT, _warpReady ? DescribeWarp() : "Frame Warp lost track of the camera, Roblox shows its own frames until it is found again" + DescribeCamera());
        }

        private bool TakeNewest()
        {
            bool fresh = false;
            while (_wgc?.TakeFrame() is CapturedFrame frame)
            {
                if (!_wgc.Fits(frame, _width, _height, _margins))
                {
                    frame.Dispose();
                    continue;
                }
                fresh = true;
                _captured++;
                if (!_warpShown)
                    _presented++;
                _warp!.Tracker.Saw(frame.CapturedMs);
                if (!_timeline.Generating)
                    ObserveFrame(frame.CapturedMs);
                else if (_timesOnly)
                {
                    _waitingTimes.Enqueue(frame.CapturedMs);
                    if (_waitingTimes.Count > MostWaitingTimes)
                        AddTimes(_waitingTimes.Peek());
                }
                else if (!AddHistory(frame))
                {
                    frame.Dispose();
                    break;
                }
                _arrivedMs = QpcMs;
                _feed!.Add(frame);
            }
            return fresh;
        }

        private void SteerNewest(double shownMs)
        {
            _servedMs = shownMs;
            double now = QpcMs, freeMs = shownMs + _timeline.RefreshMs / 2;
            _feed!.Retire();
            if (!SteerWarp(now, freeMs) && !ShowUnwarped(shownMs, freeMs))
                return;
            if (!_warpShown)
                _warpScreen!.Show(true);
            LayerCompositor.Commit();
            _warpShown = true;
            if (_readout != null)
                ShowReadout();
            else if (_contentShown)
                SetContent(null);
            RevealOutput();
            _presented++;
        }

        private bool SteerWarp(double nowMs, double freeMs)
        {
            bool steering = Steering;
            WarpOutput? next = _warpOutput;
            foreach (WarpOutput output in _warpOutputs)
            {
                output.Fresh &= steering && _warp!.Knows(output);
                if (output.Fresh && output.Finished && output.SlotMs <= freeMs && (next == null || output.SlotMs > next.SlotMs))
                    next = output;
            }
            foreach (WarpOutput output in _warpOutputs)
                output.Fresh &= next == null || output == next || output.SlotMs > next.SlotMs;
            double newestMs = _feed!.Newest?.CapturedMs ?? 0, patienceMs = _timeline.IntervalMs * MostFramesBehind;
            bool behind = next != null && newestMs - next.SourceMs > Math.Max(LongestBehindMs, patienceMs);
            if (steering && behind && _warp!.Knows(next!))
                HoldWarp(nowMs, newestMs - next!.SourceMs);
            if (next == null || behind || !_warp!.Knows(next) || nowMs - newestMs > Math.Max(LongestStillMs, patienceMs) || !steering && !AwaitsGenerated())
            {
                DropWarp(freeMs);
                return false;
            }
            if (next != _warpOutput)
            {
                if (_warpOutput == null)
                    LeaveUnwarped(freeMs);
                else
                    _warpOutput.FreeMs = freeMs;
                _warpOutput = next;
                next.Fresh = false;
                _warpScreen!.Use(next);
            }
            TurnWorld(next, nowMs);
            _ageMs += (QpcMs + SteerLeadMs - next.SourceMs - _ageMs) * LagPace;
            return true;
        }

        private void TurnWorld(WarpOutput output, double nowMs)
        {
            int most = WorldLayers(nowMs);
            Span<Matrix4x4> rests = stackalloc Matrix4x4[most];
            _warpScreen!.Turn(rests[.._warp!.Rest(output, nowMs, ShutterMs(most), rests)]);
            _extra += most - 1;
        }

        private int WorldLayers(double nowMs)
        {
            if (!_unlimited)
                return 1;
            _layerGauge ??= new LayerGauge(_device!, _context!);
            _layerGauge.Measure(nowMs, _vs!, _psPass!, _sampler!);
            return _layerGauge.Fitting(_width, _height, _timeline.RefreshMs);
        }

        private bool AwaitsGenerated()
        {
            if (!_timeline.Generating)
                return false;
            MeasureGpu();
            return !_ready.TryPeek(out OutputImage? made) || made.Batch >= _batches!.Finished;
        }

        private void HoldWarp(double nowMs, double behindMs)
        {
            const string LOG_IDENT = "OverlayCompositor::HoldWarp";
            _warpHoldMs = nowMs + WarpHoldMs;
            foreach (WarpOutput output in _warpOutputs)
                output.Fresh = false;
            if (nowMs - _warpHeldLogMs < HeldLogMs)
                return;
            _warpHeldLogMs = nowMs;
            App.Logger.WriteLine(LOG_IDENT, $"Frame Warp pictures were {behindMs:0} ms behind Roblox, so Roblox shows its own frames for a moment");
        }

        private void DropWarp(double freeMs)
        {
            if (_warpOutput == null)
                return;
            _warpOutput.FreeMs = freeMs;
            _warpOutput = null;
            _warpScreen!.Use(null);
        }

        private void LeaveUnwarped(double freeMs)
        {
            _warpScreen!.Fill(null);
            _feed!.Rest(freeMs);
            RetireOutput(_steered);
            _steered = null;
            DropReady();
        }

        private bool ShowUnwarped(double shownMs, double freeMs)
        {
            if (_timeline.Generating && NextOutput(shownMs - _timeline.RefreshMs / 2) is OutputImage next)
            {
                _warpScreen!.Fill(next.Surface(_warpScreen.Compositor));
                _feed!.Rest(freeMs);
                RetireOutput(_steered);
                _steered = next;
                _extra += next.Moments - 1;
            }
            else if (_steered == null || !_timeline.Generating)
            {
                if (!HasEffects)
                {
                    ShowNative();
                    return false;
                }
                if (!_feed!.ShowCopy(freeMs))
                    return false;
                RetireOutput(_steered);
                _steered = null;
            }
            _ageMs += (shownMs - (_steered?.Place.TimeMs ?? _feed!.ShownMs) - _ageMs) * LagPace;
            return true;
        }

        private void FinishPaint()
        {
            foreach (WarpOutput output in _warpOutputs)
            {
                if (output.TryFinish())
                    _paintMs += (QpcMs - output.PaintedAtMs - _paintMs) * TookPace;
            }
        }

        private void UpdateWarpMode()
        {
            if (_interpolator == null)
                return;
            _timeline.Resume();
            KeepTimes(_timeline.Generating);
            UpdateMode();
            _load.Resume(QpcMs);
        }

        private void PaintNext()
        {
            while (TryPaintNext())
            {
            }
        }

        private bool TryPaintNext()
        {
            if (_feed!.Newest is not CapturedFrame newest)
                return false;
            double now = QpcMs;
            int painting = 0;
            WarpOutput? output = null, last = null;
            foreach (WarpOutput candidate in _warpOutputs)
            {
                if (!candidate.Finished)
                    painting++;
                if (candidate == _warpOutput || candidate.Fresh)
                    last = last == null || candidate.PaintedAtMs > last.PaintedAtMs ? candidate : last;
                else if (candidate.Finished && candidate.FreeMs <= now && (output == null || candidate.PaintedAtMs < output.PaintedAtMs))
                    output = candidate;
            }
            if (output == null || painting >= MostPaints)
                return false;
            bool ahead = _warpOutput != null && _timesOnly && _timeline.Generating && _timeline.Count >= 2;
            if (!ahead && (painting > 0 || _paintedForMs == _servedMs))
                return false;
            double shownMs = NextShownMs();
            FramePlace shown = _warpOutput == null && _steered != null ? _steered.Place : FramePlace.At(newest.CapturedMs);
            if (ahead)
            {
                if (!_timeline.TryPlan(1, shownMs + _paintMs - _timeline.SlotMs, out double slotMs, out double position))
                    return false;
                shown = new FramePlace(_timeline.FromMs, _timeline.ToMs, position);
                shownMs = slotMs;
            }
            _paintedForMs = _servedMs;
            double leadMs = Math.Clamp(Math.Max(shownMs - SteerLeadMs - now, _paintMs), 0, LongestLeadMs);
            if (!_warp!.TryPaint(shown, now, leadMs, _warpMargin, output, last))
            {
                if (last != null && last.FrameMs >= shown.ToMs)
                    last.SourceMs = shown.TimeMs;
                return false;
            }
            if (shown.Share is > 0 and < 1)
                _generated++;
            output.PaintedAtMs = now;
            output.SourceMs = shown.TimeMs;
            output.SlotMs = shownMs;
            output.Submit();
            return ahead;
        }

        private void AddTimes(double untilMs)
        {
            while (_waitingTimes.TryPeek(out double capturedMs) && capturedMs <= untilMs)
                _timeline.AddFrame(_waitingTimes.Dequeue(), QpcMs);
        }

        private void KeepTimes(bool on)
        {
            if (!_timeline.Lengthen(on))
                return;
            _timesOnly = on;
            _waitingTimes.Clear();
            _historyCount = 0;
            _analyzed = 0;
            _lastReal = null;
        }

        private void CopyNewest()
        {
            if (!HasEffects || _steered != null && _timeline.Generating || _feed!.BeginCopy(_width, _height, QpcMs) is not OutputImage copy)
                return;
            if (_historyCount > 0)
            {
                DrawBlit(_psPass!, copy.Target, _history[_historyCount - 1]!.Read);
                _feed.SendCopy(copy);
                return;
            }
            CapturedFrame frame = _feed.Newest!;
            if (!CopyFrame(frame, _raw!.Texture))
                return;
            _captureSrcMs = frame.CapturedMs;
            ApplyEffects(_raw.Read, copy.Target);
            _feed.SendCopy(copy);
        }

        private void AnalyseNewest()
        {
            double now = QpcMs;
            if (_warp!.Busy || _feed!.Newest is not CapturedFrame frame || frame.CapturedMs <= _warp.AnalysedMs || now < _analyseAtMs - _timeline.IntervalMs / 2)
                return;
            RenderImage image = _warp.Next;
            if (!CopyWithEffects(frame, image))
                return;
            _warp.Tracker.Expected = _look!.Sensitivity * RadiansPerCount;
            double span = frame.CapturedMs - _warp.AnalysedMs;
            _pairStartMs = span < LookTracker.LongestGapMs ? _warp.AnalysedMs + now - _arrivedMs : double.NaN;
            if (!_warp.Push(HasEffects ? _raw!.Read : image.Read, frame.CapturedMs))
                return;
            _context!.Flush();
            if (span < LookTracker.LongestGapMs)
                _spanMs += (span - _spanMs) * TookPace;
            _timeline.Spread(_spanMs);
            _pushedMs = now;
            _analyseAtMs = now + _warpLoad!.Effort.GapMs;
        }

        private bool CopyWithEffects(CapturedFrame frame, RenderImage image)
        {
            RenderImage? made = _historyCount > 0 ? _history[_historyCount - 1] : null;
            if (made != null && made.CapturedMs == frame.CapturedMs)
            {
                _context!.CopyResource(image.Texture, made.Texture);
                return true;
            }
            if (!CopyFrame(frame, (HasEffects ? _raw! : image).Texture))
                return false;
            if (HasEffects)
            {
                _captureSrcMs = frame.CapturedMs;
                ApplyEffects(_raw!.Read, image.Target);
            }
            return true;
        }

        private void MeasureWarp()
        {
            const string LOG_IDENT = "OverlayCompositor::MeasureWarp";
            double now = QpcMs, window = now - _warpWindowStartMs;
            if (window < WarpWindowMs)
                return;
            double gpuTimeMs = _gpuTime!.ReadMs() - _batchMs, share = Math.Max(0, gpuTimeMs - _warpGpuMs) / window;
            _warpGpuMs = gpuTimeMs;
            _warpWindowStartMs = now;
            _deviceLost |= _device!.DeviceRemovedReason.Failure;
            if (window > WarpWindowMs * 1.5 || !double.IsFinite(share))
                return;
            _warpShare = share;
            if (!_warpLoad!.Adapt(_unlimited ? share * UnlimitedWarpShare : share, _tookMs, _timeline.IntervalMs, !Warping, now))
                return;
            App.Logger.WriteLine(LOG_IDENT, $"Frame Warp took {share * 100:0} percent of the graphics card and {_tookMs:0} ms for a look, step {_warpLoad.Step + 1} of {WarpEffort.Steps.Length} now");
            _warp!.Resize(_width, _height, _warpLoad.Effort);
        }

        private bool SharesMemory() =>
            _device!.CheckFeatureSupport<FeatureDataD3D11Options2>(Vortice.Direct3D11.Feature.D3D11Options2).UnifiedMemoryArchitecture;

        private string DescribeDelay() =>
            !_warpReady ? "? ms"
            : Warping ? $"{UsualLatencyMs:0} → {WarpLatencyMs:0} ms"
            : $"{UsualLatencyMs:0} ms";

        private string DescribeWarp()
        {
            string source = _warp!.Tracker.Model.Pointer ? "pointer" : "mouse";
            return $"Frame Warp follows the camera, Roblox {_look!.Reason} and shows {source} movement after {_lagMs:0} ms" + DescribeCamera();
        }

        private string DescribeCamera()
        {
            LookTracker tracker = _warp!.Tracker;
            double focal = _warp.Focal, view = Math.Atan(_height / (2 * focal)) * 360 / Math.PI;
            LookAngles pixels = tracker.Model.Gain * focal;
            return $", one count turns {pixels.Yaw:0.00} by {pixels.Pitch:0.00} pixels at a view of {view:0} degrees, own camera movement {tracker.OwnMovement(OwnMovementMs) * focal:0} pixels a second, {tracker.Zooms} zooms and {tracker.DelayChanges} delay changes so far";
        }

        private string DescribeAccuracy()
        {
            string latency = $", camera latency {UsualLatencyMs:0} down to {WarpLatencyMs:0} ms" + DescribeCamera();
            if (!_warp!.Tracker.Accuracy.TryTake(out double behind, out double missed, out double worst) || _look!.Path.LateMs > 0)
                return latency;
            double pixels = _warp.Focal;
            return latency + $", while turning Roblox was {behind * pixels:0.0} pixels behind the mouse and Frame Warp {missed * pixels:0.0}, {worst * pixels:0.0} in the worst moments";
        }

        private Interop.RECT CropToClient(ref Interop.RECT frame)
        {
            if (_warp == null || !Interop.GetClientRect(_robloxHwnd, out Interop.RECT client) || client.Right <= 0 || client.Bottom <= 0)
                return default;
            Interop.MapWindowPoints(_robloxHwnd, IntPtr.Zero, ref client, 2);
            if (client.Left < frame.Left || client.Top < frame.Top || client.Right > frame.Right || client.Bottom > frame.Bottom)
                return default;
            var margins = new Interop.RECT
            {
                Left = client.Left - frame.Left,
                Top = client.Top - frame.Top,
                Right = frame.Right - client.Right,
                Bottom = frame.Bottom - client.Bottom,
            };
            frame = client;
            return margins;
        }
    }
}
