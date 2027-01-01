using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Voidstrap.Integrations.Keystrokes;
using Voidstrap.Integrations.Overlays;
using Wpf.Ui.Animations;

namespace Voidstrap.UI.Elements.Overlay;

public partial class SessionDock
{
    private const double OpenSpeed = 26;
    private const double CloseSpeed = 30;
    private const double DimmerSpeed = 30;
    private const double HoverSpeed = 34;
    private const double Overshoot = 0.03;
    private const double AlmostHidden = 0.99;
    private const double CommandSlide = 28;
    private const double CardSlide = 26;
    private const double CardDelay = 0.016;
    private const double SlowRendererSteps = 4;
    private static readonly TimeSpan MotionLimit = TimeSpan.FromMilliseconds(2000);
    private static readonly CacheMode MovingPicture = CreateMovingPicture();
    private readonly Spring _surfaceAway = new(1);
    private readonly Spring _dimmerLevel = new();
    private readonly Spring _hoverLeft = new();
    private MotionClock _motionClock;
    private DispatcherTimer? _motionLimit;
    private SessionDimmer? _dimmer;
    private bool _motionRunning;
    private bool _slowRenderer;
    private bool _finishWaiting;
    private int _transitionTicket;

    private static bool DockReducedMotion =>
        RenderReady.ReducedMotion
        || Voidstrap.Utility.Platform.IsWindows && !SystemParameters.ClientAreaAnimation;

    private Vector DockEdgeDirection => VisualSide switch
    {
        OverlayDockSide.Left => new Vector(-1, 0),
        OverlayDockSide.Right => new Vector(1, 0),
        _ => new Vector(0, _appliedTopEdge ? -1 : 1)
    };

    private bool CardsMoving => _experienceCards.Exists(static card => card.Away.IsMoving);

    private static BitmapCache CreateMovingPicture()
    {
        BitmapCache picture = new();
        picture.Freeze();
        return picture;
    }

    private void StartDockTransition(bool opening, bool animate, bool playSound)
    {
        int ticket = ++_transitionTicket;
        _finishWaiting = false;
        CheckRenderer();
        DockSurface.IsHitTestVisible = opening;
        if (!animate || DockReducedMotion || !IsVisible || (!opening && _surfaceAway.Value >= 1))
        {
            StartDockFeedback(opening, playSound);
            FinishDockTransition();
            return;
        }

        RenderReady.Run(this, () =>
        {
            if (_closed || ticket != _transitionTicket)
                return;
            if (opening && _surfaceAway.Value > AlmostHidden)
                _surfaceAway.Jump(AlmostHidden);
            _finishWaiting = true;
            _surfaceAway.Move(opening ? 0 : 1, opening ? OpenSpeed : CloseSpeed, Overshoot);
            PlaceSurface();
            StartDockFeedback(opening, playSound);
            RunMotion();
        });
    }

    private void StartDockFeedback(bool opening, bool playSound)
    {
        if (playSound)
            _ = KeystrokeAudioService.PlayDockTransitionAsync(opening);
        if (opening)
            IntroduceGameCards();
    }

    private void QueueFinish()
    {
        int ticket = _transitionTicket;
        _finishWaiting = false;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!_closed && ticket == _transitionTicket)
                FinishDockTransition();
        }));
    }

    private void FinishDockTransition()
    {
        _transitionTicket++;
        _finishWaiting = false;
        _surfaceAway.Jump(_opened ? 0 : 1);
        PlaceSurface();
        if (_closed)
            return;
        if (_opened)
        {
            Settle();
            return;
        }
        _anchor?.Dispose();
        _anchor = null;
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
            Voidstrap.Platform.Linux.LinuxWindowInterop.ReleaseFocusAnchor();
        if (IsVisible)
            Hide();
        StartPrewarm(RebuildDelay);
    }

    private void CheckRenderer() => _slowRenderer = LinuxUiPerformance.ReducedMotion || RenderCapability.Tier >> 16 == 0;

    private void RunMotion()
    {
        _motionClock.Restart(_motionRunning);
        if (!_motionRunning)
        {
            _motionRunning = true;
            CompositionTarget.Rendering += OnMotionFrame;
        }
        UseMovingPictures(_surfaceAway.IsMoving || CardsMoving);
        if (!Voidstrap.Utility.Platform.UsesPortableUi)
            return;
        if (_motionLimit == null)
        {
            _motionLimit = new DispatcherTimer(DispatcherPriority.Background) { Interval = MotionLimit };
            _motionLimit.Tick += OnMotionLimit;
        }
        _motionLimit.Stop();
        _motionLimit.Start();
    }

    private void StopMotion()
    {
        _motionLimit?.Stop();
        if (!_motionRunning)
            return;
        _motionRunning = false;
        CompositionTarget.Rendering -= OnMotionFrame;
        UseMovingPictures(false);
    }

    private void UseMovingPictures(bool moving)
    {
        CacheMode? picture = moving && !_slowRenderer && Voidstrap.Utility.Platform.IsWindows ? MovingPicture : null;
        DockCommands.CacheMode = picture;
        foreach (ExperienceCard card in _experienceCards)
            card.Button.CacheMode = picture;
    }

    private void OnMotionFrame(object? sender, EventArgs e)
    {
        double seconds = _motionClock.Next(e);
        if (seconds > 0)
            AdvanceMotion(seconds);
    }

    private void OnMotionLimit(object? sender, EventArgs e) => AdvanceMotion(MotionLimit.TotalSeconds);

    private void AdvanceMotion(double seconds)
    {
        if (_dimmerLevel.IsMoving)
        {
            _dimmerLevel.Advance(seconds);
            PlaceDimmer();
        }
        if (_surfaceAway.IsMoving)
        {
            _surfaceAway.Advance(seconds);
            PlaceSurface();
        }
        if (_hoverLeft.IsMoving)
        {
            _hoverLeft.Advance(seconds);
            PlaceHover();
        }
        bool cards = false;
        foreach (ExperienceCard card in _experienceCards)
        {
            if (!card.Away.IsMoving)
                continue;
            card.Away.Advance(seconds);
            PlaceCard(card);
            cards |= card.Away.IsMoving;
        }
        if (!cards && !_deckShown)
            DeckScroll.Visibility = Visibility.Collapsed;
        if (cards || _surfaceAway.IsMoving)
            return;
        EndDrawAhead();
        if (_finishWaiting)
            QueueFinish();
        if (!_dimmerLevel.IsMoving && !_hoverLeft.IsMoving)
            StopMotion();
    }

    private double InSteps(double shown) => _slowRenderer ? Math.Round(shown * SlowRendererSteps) / SlowRendererSteps : shown;

    private void PlaceSurface()
    {
        double away = _surfaceAway.Value;
        Vector offset = DockEdgeDirection * (CommandSlide * away);
        DockBackdrop.Opacity = InSteps(1 - away);
        DockCommands.Opacity = 1 - away;
        DockCommandMotion.X = offset.X;
        DockCommandMotion.Y = offset.Y;
    }

    private void PlaceCard(ExperienceCard card)
    {
        double away = card.Away.Value;
        Vector offset = DockEdgeDirection * (_slowRenderer ? 0 : CardSlide * away);
        card.Button.Opacity = InSteps(1 - away);
        card.Entrance.X = offset.X;
        card.Entrance.Y = offset.Y;
    }

    private void PlaceHover()
    {
        double left = _hoverLeft.Value;
        foreach (ExperienceCard card in _experienceCards)
        {
            card.Scale.ScaleX = 1 + card.Change.Width * left;
            card.Scale.ScaleY = 1 + card.Change.Height * left;
            card.Offset.X = card.Change.X * left;
            card.Offset.Y = card.Change.Y * left;
            if (!card.IsCurrent)
                card.Caption.Opacity = 1 - left;
        }
    }

    private void PlaceDimmer()
    {
        if (_dimmer == null)
            return;
        _dimmer.SetOpacity(_dimmerLevel.Value);
        if (!_opened && !_dimmerLevel.IsMoving && _dimmerLevel.Value <= 0)
            _dimmer.Hide();
    }

    private double DimmerTarget()
    {
        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ?? new OverlayLayoutSettings();
        double configured = layout.ResolveDockBackdropOpacity(DimmerOpacity);
        return _screenDragDimOverride ? Math.Min(0.10, configured) : configured;
    }

    private void ShowDimmer()
    {
        if (_dimmer == null)
        {
            _dimmer = new SessionDimmer();
            _dimmer.Clicked += OnDimmerClicked;
        }
        if (!_dimmer.IsVisible)
            _dimmer.Show(RobloxWindowTracker.Current);
        FadeDimmer(DimmerTarget());
    }

    private void FadeDimmer(double target)
    {
        if (_dimmer == null)
            return;
        if (DockReducedMotion || Math.Abs(_dimmerLevel.Value - target) < 0.005)
        {
            SetDimmer(target);
            return;
        }
        RenderReady.Run(this, () =>
        {
            if (_closed || _dimmer == null)
                return;
            _dimmerLevel.Move(target, DimmerSpeed, Overshoot);
            RunMotion();
        });
    }

    private void SetDimmer(double level)
    {
        _dimmerLevel.Jump(level);
        PlaceDimmer();
    }

    private void DestroyDimmer()
    {
        if (_dimmer != null)
            _dimmer.Clicked -= OnDimmerClicked;
        _dimmer?.Dispose();
        _dimmer = null;
        _dimmerLevel.Jump(0);
    }

    private void CloseMotion()
    {
        StopMotion();
        if (_motionLimit == null)
            return;
        _motionLimit.Tick -= OnMotionLimit;
        _motionLimit = null;
    }
}
