using System;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Threading;

namespace Voidstrap.UI;

internal static class MacAnimationPump
{
    private const int IdleFramesBeforeStop = 3;
    private static readonly TimeSpan ActiveLookaheadLimit = TimeSpan.FromMilliseconds(50);

    private static Func<TimeSpan>? _nextTickNeeded;
    private static Action<TimeSpan>? _requestAnimationRender;
    private static bool _installed;
    private static bool _pumping;
    private static int _idleFrames;

    public static void Install()
    {
        const string LOG_IDENT = "MacAnimationPump::Install";
        if (_installed || !Voidstrap.Utility.Platform.UsesPortableUi)
            return;
        _installed = true;

        Type? mediaContextType = typeof(Visual).Assembly.GetType("System.Windows.Media.MediaContext");
        object? mediaContext = mediaContextType?
            .GetMethod("From", BindingFlags.NonPublic | BindingFlags.Static, null, [typeof(Dispatcher)], null)?
            .Invoke(null, [Dispatcher.CurrentDispatcher]);
        object? timeManager = mediaContextType?
            .GetProperty("TimeManager", BindingFlags.NonPublic | BindingFlags.Instance)?
            .GetValue(mediaContext);
        Type? timeManagerType = timeManager?.GetType();
        MethodInfo? nextTick = timeManagerType?.GetMethod("GetNextTickNeeded", BindingFlags.NonPublic | BindingFlags.Instance, Type.EmptyTypes);
        MethodInfo? addNeedTick = timeManagerType?.GetEvent("NeedTickSooner", BindingFlags.NonPublic | BindingFlags.Instance)?.GetAddMethod(true);
        if (mediaContext is null || mediaContextType is null || timeManager is null || nextTick is null || addNeedTick is null)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The animation clock could not be located, animations only advance on input");
            return;
        }

        Type? portableServiceType = typeof(Visual).Assembly.GetType("System.Windows.Media.PortableMediaContextRenderService");
        MethodInfo? requestAnimationRenderMethod = portableServiceType?.GetMethod(
            "RequestAnimationRender",
            BindingFlags.NonPublic | BindingFlags.Static,
            null,
            [typeof(TimeSpan)],
            null
        );
        if (requestAnimationRenderMethod is not null)
            _requestAnimationRender = (Action<TimeSpan>)Delegate.CreateDelegate(typeof(Action<TimeSpan>), requestAnimationRenderMethod);

        HookPromoteTimer(mediaContextType.GetField("_promoteRenderOpToInput", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(mediaContext));
        HookPromoteTimer(mediaContextType.GetField("_promoteRenderOpToRender", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(mediaContext));

        _nextTickNeeded = (Func<TimeSpan>)Delegate.CreateDelegate(typeof(Func<TimeSpan>), timeManager, nextTick);
        addNeedTick.Invoke(timeManager, [new EventHandler(OnNeedTickSooner)]);
        Dispatcher.CurrentDispatcher.Hooks.DispatcherInactive += OnDispatcherInactive;
        _nextTickNeeded();
        App.Logger?.WriteLine(LOG_IDENT, "Portable animation scheduler active");
    }

    private static void HookPromoteTimer(object? timerObject)
    {
        if (timerObject is DispatcherTimer timer)
            timer.Tick += OnPromoteTimerTick;
    }

    private static void OnPromoteTimerTick(object? sender, EventArgs e)
    {
        _requestAnimationRender?.Invoke(TimeSpan.Zero);
        if (_nextTickNeeded is not null)
        {
            TimeSpan nextTick = _nextTickNeeded();
            if (nextTick >= TimeSpan.Zero && nextTick <= ActiveLookaheadLimit)
                OnNeedTickSooner(sender, e);
        }
    }

    private static void OnDispatcherInactive(object? sender, EventArgs e)
    {
        if (!_pumping && _nextTickNeeded is not null)
        {
            TimeSpan nextTick = _nextTickNeeded();
            if (nextTick >= TimeSpan.Zero && nextTick <= ActiveLookaheadLimit)
                OnNeedTickSooner(sender, e);
        }
    }

    private static void OnNeedTickSooner(object? sender, EventArgs e)
    {
        _idleFrames = 0;
        _requestAnimationRender?.Invoke(TimeSpan.Zero);
        if (_pumping)
            return;
        _pumping = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private static void OnRendering(object? sender, EventArgs e)
    {
        if (_nextTickNeeded is not null)
        {
            TimeSpan nextTick = _nextTickNeeded();
            if (nextTick >= TimeSpan.Zero && nextTick <= ActiveLookaheadLimit)
            {
                _idleFrames = 0;
                _requestAnimationRender?.Invoke(nextTick);
                return;
            }
            if (nextTick > ActiveLookaheadLimit)
            {
                CompositionTarget.Rendering -= OnRendering;
                _pumping = false;
                return;
            }
        }
        if (++_idleFrames < IdleFramesBeforeStop)
            return;
        CompositionTarget.Rendering -= OnRendering;
        _pumping = false;
        _nextTickNeeded?.Invoke();
    }
}
