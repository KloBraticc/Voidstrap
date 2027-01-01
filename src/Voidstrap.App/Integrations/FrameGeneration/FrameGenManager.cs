using Voidstrap.Integrations.AntiAliasing;
using Voidstrap.Integrations.FrameWarp;
using Voidstrap.Integrations.MotionBlur;
using Voidstrap.Integrations.Overlays;

namespace Voidstrap.Integrations.FrameGeneration
{
    public static class FrameGenManager
    {
        private const int TransitionTimeoutMs = 60000;
        private static readonly object _transitionGate = new();
        private static bool _gameTransitionActive;
        private static int _transitionGeneration;
        private static CancellationTokenSource? _transitionTimeout;

        public static void SetEnabled(bool enabled) => SetMode(!enabled ? 0 : App.Settings.Prop.FrameGenUnlimited ? 2 : 1);

        public static void SetMode(int modeIndex)
        {
            const string LOG_IDENT = "FrameGenManager::SetMode";
            App.Settings.Prop.FrameGenModeIndex = modeIndex > 0 ? 1 : 0;
            if (modeIndex > 0)
                App.Settings.Prop.FrameGenUnlimited = modeIndex > 1;
            App.Settings.SaveDeferred();
            App.Logger.WriteLine(
                LOG_IDENT,
                modeIndex > 1 ? "Frame Generation turned on, unlimited" : modeIndex > 0 ? "Frame Generation turned on" : "Frame Generation turned off"
            );
            OverlayHub.Refresh();
        }

        public static void SetTarget(int targetIndex)
        {
            const string LOG_IDENT = "FrameGenManager::SetTarget";
            FrameGenSettings.TargetIndex = targetIndex;
            App.Settings.SaveDeferred();
            App.Logger.WriteLine(LOG_IDENT, $"Frame Generation target set to {App.Settings.Prop.FrameGenTarget}, 0 is the display rate and up to 4 are times the Roblox rate");
        }

        public static void Prepare()
        {
            if (Voidstrap.Utility.Platform.IsWindows && (FrameGenSettings.Enabled || MotionBlurSettings.StrengthIndex > 0))
                MotionPreparation.Start();
            if (Voidstrap.Utility.Platform.IsWindows && AntiAliasingSettings.MethodIndex > 0)
                AntiAliasingPreparation.Start(AntiAliasingSettings.MethodIndex);
            if (FrameWarpSettings.Enabled)
                WarpPreparation.Start();
        }

        public static void OnGameJoinStarting()
        {
            const string LOG_IDENT = "FrameGenManager::OnGameJoinStarting";
            lock (_transitionGate)
            {
                if (_gameTransitionActive)
                    return;
                _gameTransitionActive = true;
                if (OverlaySettings.GameEffectsEnabled)
                    App.Logger.WriteLine(LOG_IDENT, "Game transition started, game effects wait until the server is ready");
                Prepare();
                OverlayHub.OnGameTransitionStarted();
                _transitionTimeout = new CancellationTokenSource();
                _ = ExpireTransitionAsync(++_transitionGeneration, _transitionTimeout.Token);
            }
        }

        private static async Task ExpireTransitionAsync(int generation, CancellationToken token)
        {
            const string LOG_IDENT = "FrameGenManager::ExpireTransitionAsync";
            try
            {
                await Task.Delay(TransitionTimeoutMs, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            lock (_transitionGate)
            {
                if (_transitionGeneration != generation || !_gameTransitionActive)
                    return;
                EndTransition();
                App.Logger.WriteLine(
                    LOG_IDENT,
                    "No server join was confirmed within 60 seconds, resuming game effects while the homepage stays disabled until Roblox returns home"
                );
                OverlayHub.OnGameTransitionCompleted();
            }
        }

        private static void EndTransition()
        {
            _gameTransitionActive = false;
            _transitionTimeout?.Cancel();
            _transitionTimeout?.Dispose();
            _transitionTimeout = null;
        }

        public static void OnGameJoinConfirmed()
        {
            lock (_transitionGate)
            {
                bool transitioning = _gameTransitionActive;
                EndTransition();
                if (transitioning)
                    OverlayHub.OnGameTransitionCompleted();
                else
                    OverlayHub.OnGameJoin();
            }
        }

        public static void OnGameLeave()
        {
            lock (_transitionGate)
            {
                EndTransition();
                OverlayHub.OnGameLeave();
            }
        }

        public static void Shutdown()
        {
            lock (_transitionGate)
            {
                EndTransition();
                OverlayHub.Shutdown();
            }
        }
    }
}
