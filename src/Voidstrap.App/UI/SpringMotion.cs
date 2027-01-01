using System.Windows.Media;

namespace Voidstrap.UI;

internal struct MotionClock
{
    private const double UsualFrameMs = 10;

    private const double LateFrameShare = 1.5;

    private const double MaxSlowdownMs = 900;

    private TimeSpan? _lastFrame;

    private double _elapsed;

    private double _usualFrame;

    public void Restart(bool running)
    {
        _elapsed = 0;
        if (running)
            return;
        _lastFrame = null;
        _usualFrame = UsualFrameMs;
    }

    public double Next(EventArgs e)
    {
        TimeSpan frame = e is RenderingEventArgs rendering ? rendering.RenderingTime : Stopwatch.GetElapsedTime(0);
        double passed = _lastFrame is { } last ? Math.Max(0, (frame - last).TotalMilliseconds) : 0;
        _lastFrame = frame;
        if (passed == 0)
            return 0;
        _elapsed += passed;
        double step = _elapsed < MaxSlowdownMs ? Math.Min(passed, _usualFrame * LateFrameShare) : passed;
        _usualFrame += (passed - _usualFrame) / 4;
        return step / 1000;
    }
}

internal sealed class Spring(double start = 0)
{
    private double _velocity;

    private double _goal;

    private double _speed;

    private double _delay;

    public double Value { get; private set; } = start;

    public double Target { get; private set; } = start;

    public bool IsMoving { get; private set; }

    public static double Step(double value, ref double velocity, double goal, double speed, double seconds)
    {
        double distance = value - goal;
        double pull = velocity + speed * distance;
        double decay = Math.Exp(-speed * seconds);
        velocity = (velocity - speed * pull * seconds) * decay;
        return goal + (distance + pull * seconds) * decay;
    }

    public void Jump(double value)
    {
        Value = Target = value;
        _velocity = 0;
        IsMoving = false;
    }

    public void Move(double target, double speed, double overshoot, double delay = 0)
    {
        if (target == Target && (IsMoving || target == Value))
            return;
        _delay = IsMoving ? 0 : delay;
        _speed = speed;
        _goal = target + Math.Sign(target - Value) * overshoot;
        Target = target;
        IsMoving = true;
    }

    public void Advance(double seconds)
    {
        if (!IsMoving)
            return;
        if (_delay > 0)
        {
            _delay -= seconds;
            if (_delay > 0)
                return;
            seconds = -_delay;
        }
        double next = Step(Value, ref _velocity, _goal, _speed, seconds);
        if (_goal < Target ? next <= Target : next >= Target)
            Jump(Target);
        else
            Value = next;
    }
}
