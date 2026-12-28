using Voidstrap.Integrations.FrameGeneration;
using Voidstrap.Integrations.FrameWarp;
using Vortice.Direct3D11;
using Interop = Voidstrap.Integrations.AntiAliasing.AntiAliasingInterop;

namespace Voidstrap.Integrations.Overlays
{
    internal sealed partial class OverlayCompositor
    {
        private const double RadiansPerCount = Math.PI / 360;
        private const double WarpLingerMs = 5000;
        private const double SteerLeadMs = 1.3;
        private const double LatestSteerMs = 0.5;
        private const double TimerSlackMs = 0.1;
        private const double DrawMs = 0.6;
        private const double LongestGuessMs = 12;
        private const double LongestGapMs = 50;
        private const double MostDrawMs = 20;
        private const double StuckMs = 100;
        private const int TrialPictures = 8;

        private readonly WaitHandle[] _drawingSignals = new WaitHandle[4];
        private WarpEngine? _warp;
        private WarpScreen? _warpScreen;
        private LookInput? _look;
        private GpuMark? _mark;
        private WarpPicture? _drawing;
        private bool _warpFailed;
        private bool _warpReady;
        private int _trial;
        private double _pausedUntilMs;
        private int _newest = -1;
        private int _pushed = -1;
        private double _frameMs;
        private double _servedMs;
        private double _drawMs;
        private double _analysisGapMs;
        private double _analyseAtMs;
        private double _analysedMs;
        private double _redrawGapMs;
        private double _redrawAtMs;

        private bool Warping => _warp != null && _wgc != null && QpcMs >= _pausedUntilMs && _look!.SinceHeld(QpcMs) < WarpLingerMs;

        private bool Stuck => _drawing != null && QpcMs - _drawing.StartedMs > StuckMs || _warp!.Busy && QpcMs - _analysedMs > StuckMs;

        private double UsualLatencyMs => _warp!.Tracker.Model.LagMs + _timeline.IntervalMs / 2;

        private double WarpLatencyMs => SteerLeadMs + _timeline.RefreshMs / 2;

        private void SyncWarp(bool on)
        {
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
            try
            {
                _slotTimer = new SlotTimer();
                _gpuTime = new ProcessGpuTime(_device!);
                _mark = new GpuMark(_device!);
                _look = new LookInput();
                _look.ReadSettings();
                _warp = new WarpEngine(_device!, _context!, _look.Path);
                _trial = TrialPictures;
                ResizeFrameGen();
                App.Logger.WriteLine(
                    LOG_IDENT,
                    $"Frame Warp stage attached, mouse sensitivity {_look.Sensitivity:0.###}, {_look.Pointer}, it starts once it knows how the camera follows the mouse"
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
            App.Logger.WriteLine(LOG_IDENT, "Frame Warp stays off for this session, the overlay keeps running without it");
        }

        private void ReleaseWarp()
        {
            _look?.Dispose();
            _look = null;
            _warp?.Dispose();
            _warp = null;
            _warpScreen?.Dispose();
            _warpScreen = null;
            _mark?.Dispose();
            _mark = null;
            _slotTimer?.Dispose();
            _slotTimer = null;
            _warpReady = false;
            ResetFrameGen();
        }

        private void ResizeWarp()
        {
            if (_warp == null)
                return;
            _warp.Resize(_width, _height, WorkSizes[_workSize]);
            _warpScreen?.Dispose();
            _warpScreen = new WarpScreen(_factory!, _device!, _dcompDevice!, _dcompVisual!, _width, _height);
            _dcompDevice!.Commit();
        }

        private void ResetWarp()
        {
            _newest = _pushed = -1;
            _servedMs = _analyseAtMs = _redrawAtMs = 0;
            _drawing = null;
            if (_warp == null)
                return;
            _warp.Restart();
            _look!.Listening = false;
            SetQueuedFrames(QueuedFrames);
        }

        private void Warp(CancellationToken token)
        {
            try
            {
                if (RecoverClosedCapture())
                    return;
                double shownMs = NextShownMs(), steerMs = shownMs - SteerLeadMs;
                WaitForSteer(steerMs, token);
                FinishWork();
                if (HoldNewest())
                    ClearCaptureStall();
                else if (HandleCaptureStall())
                    return;
                bool due = QpcMs >= steerMs - TimerSlackMs;
                if (due)
                    SteerNewest(shownMs);
                if (due || QpcMs < steerMs - DrawMs)
                    DrawNewest();
                if (_drawMs > Math.Max(MostDrawMs, _timeline.IntervalMs * 1.5) || Stuck)
                    PauseWarp();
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
            WaitHandle[] signals = _mark!.Waiting ? _drawingSignals : _slotSignals;
            signals[0] = _slotTimer;
            signals[1] = _wgc!.FrameReady;
            signals[2] = token.WaitHandle;
            if (signals == _drawingSignals)
                signals[3] = _mark.Reached;
            WaitHandle.WaitAny(signals, 100);
        }

        private void FinishWork()
        {
            double now = QpcMs;
            if (_mark!.TryTake())
            {
                _wgc!.FinishReading();
                if (_drawing != null)
                {
                    _drawMs += (Math.Min(now - _drawing.StartedMs, StuckMs) - _drawMs) * 0.1;
                    if (_trial > 0)
                        _trial--;
                    else
                        _warpScreen!.Finished = _drawing;
                    _drawing = null;
                }
            }
            if (!_warp!.TryFinish(now) || _warp.Ready == _warpReady)
                return;
            _warpReady = _warp.Ready;
            App.Logger.WriteLine(LOG_IDENT, _warpReady ? DescribeWarp() : "Frame Warp lost track of the camera, Roblox shows its own frames until it is found again");
        }

        private void PauseWarp()
        {
            double pauseMs = _load.Pause(QpcMs);
            App.Logger.WriteLine(
                LOG_IDENT,
                $"Frame Warp paused for {pauseMs / 1000:0} s, the graphics card is too busy to finish its pictures in time, a lower frame rate limit helps, Roblox shows its own frames"
            );
            _pausedUntilMs = QpcMs + pauseMs;
            _trial = TrialPictures;
            _drawing = null;
            _drawMs = 0;
        }

        private bool HoldNewest()
        {
            bool fresh = false;
            while (_wgc!.TryHoldFrame(out double captured))
            {
                fresh = true;
                _captured++;
                if (_warpScreen!.Shown == null)
                    _presented++;
                _captureSrcMs = captured;
                ObserveFrame(captured);
            }
            return fresh;
        }

        private void SteerNewest(double shownMs)
        {
            _servedMs = shownMs;
            if (_trial > 0 || !_warp!.Ready && !_aaAttached && !_mbAttached)
            {
                ShowNative();
                return;
            }
            WarpPicture? finished = _warpScreen!.Finished, picture = finished ?? _warpScreen.Shown;
            if (picture == null || !_warpScreen.Turn(_warp.Steer(picture.Shift, _warp.Aim(picture.FrameMs, QpcMs))) && finished == null)
                return;
            if (finished != null)
            {
                if (_onScreen != null)
                    SetContent(null);
                _warpScreen.Show(finished, shownMs + 1);
            }
            _dcompDevice!.Commit();
            RevealOutput();
            _presented++;
        }

        private void DrawNewest()
        {
            if (_mark!.Waiting)
                return;
            double now = QpcMs;
            bool fresh = _wgc!.HoldsFrame, analyse = fresh && !_warp!.Busy && now >= _analyseAtMs;
            WarpPicture? picture = (_warp!.Ready || _aaAttached || _mbAttached) && (fresh || NeedsRedraw(now)) ? _warpScreen!.Free(now) : null;
            if (!analyse && picture == null || fresh && !TakeNewest())
                return;
            if (picture != null)
            {
                picture.StartedMs = now;
                picture.FrameMs = _frameMs;
                picture.Shift = _warp.Aim(_frameMs, now, Math.Min(_drawMs + _timeline.RefreshMs / 2, LongestGuessMs));
                _warp.Render(_history[_newest]!.Read, picture);
                picture.World.Chain.Present(0, Vortice.DXGI.PresentFlags.None);
                if (!FinishImage(picture.Front))
                    return;
                _drawing = picture;
                _redraw = false;
                _redrawAtMs = now + _redrawGapMs;
                _generated++;
            }
            _mark.Send();
            if (!analyse)
                return;
            _warp.Tracker.Expected = _look!.Sensitivity * RadiansPerCount;
            _warp.Push(_pushed < 0 ? null : _history[_pushed]?.Read, _history[_newest]!.Read, _frameMs);
            _context!.Flush();
            _pushed = _newest;
            _analysedMs = now;
            _analyseAtMs = now + _analysisGapMs;
        }

        private bool NeedsRedraw(double now)
        {
            if (_newest < 0 || (_warpScreen!.Finished ?? _warpScreen.Shown) is not WarpPicture picture)
                return false;
            return _redraw || now >= _redrawAtMs && _warp!.Strays(picture.Shift, _warp.Aim(picture.FrameMs, now));
        }

        private bool TakeNewest()
        {
            bool effects = _aaAttached || _mbAttached;
            int slot = _newest == _pushed ? (_newest + 1) % 2 : _newest;
            RenderImage next = _history[slot] ??= CreateImage();
            if (!_wgc!.ReadFrame(_context!, (effects ? _raw! : next).Texture, _width, _height, _margins))
                return false;
            if (effects)
                ApplyEffects(_raw!.Read, next.Target);
            _newest = slot;
            _frameMs = _captureSrcMs;
            return true;
        }

        private void MeasureWarp()
        {
            double now = QpcMs, window = now - _gpuWindowStartMs;
            if (window < GpuWindowMs)
                return;
            double gpuTimeMs = _gpuTime!.ReadMs(), share = (gpuTimeMs - _gpuTimeMs) / window;
            _gpuTimeMs = gpuTimeMs;
            _gpuWindowStartMs = now;
            if (window > GpuWindowMs * 1.2 || !double.IsFinite(share))
                return;
            _gpuShare = share;
            double strain = share / HighestGpuShare;
            _redrawGapMs = Stretch(_redrawGapMs, _timeline.RefreshMs, strain);
            _analysisGapMs = Stretch(_analysisGapMs, _timeline.IntervalMs, strain);
            if (strain < 1.5 || _analysisGapMs < LongestGapMs)
                return;
            if (_workSize < WorkSizes.Length - 1)
            {
                _warp!.Resize(_width, _height, WorkSizes[++_workSize]);
                App.Logger.WriteLine(LOG_IDENT, $"Frame Warp took {share * 100:0} percent of the graphics card, using less detailed motion now");
            }
            else if (share > UselessGpuShare)
                throw new InvalidOperationException($"This graphics card is too slow, it needs {share * 100:0} percent of its time");
        }

        private static double Stretch(double gapMs, double leastMs, double strain)
        {
            double wanted = Math.Max(gapMs, leastMs) * strain;
            return wanted <= leastMs ? 0 : Math.Min(wanted, LongestGapMs);
        }

        private string DescribeWarp()
        {
            LookModel model = _warp!.Tracker.Model;
            LookAngles pixels = model.Gain * (_warp.Focal / _warp.Tracker.Lens);
            string source = model.Pointer ? "pointer" : "mouse";
            return $"Frame Warp follows the camera, Roblox {_look!.Reason} and shows {source} movement after {model.LagMs:0} ms, one count turns {pixels.Yaw:0.00} by {pixels.Pitch:0.00} pixels";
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
