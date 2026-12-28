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

        public static void SetEnabled(bool enabled)
        {
            const string LOG_IDENT = "FrameGenManager::SetEnabled";
            App.Settings.Prop.FrameGenModeIndex = enabled ? 1 : 0;
            if (enabled)
                App.Settings.Prop.FrameWarpEnabled = false;
            App.Settings.SaveDeferred();
            App.Logger.WriteLine(LOG_IDENT, enabled ? "Frame Generation turned on" : "Frame Generation turned off");
            OverlayHub.Refresh();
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
                if (Voidstrap.Utility.Platform.IsWindows && (FrameGenSettings.Enabled || MotionBlurSettings.StrengthIndex > 0))
                    MotionPreparation.Start();
                if (FrameWarpSettings.Enabled)
                    WarpPreparation.Start();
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
