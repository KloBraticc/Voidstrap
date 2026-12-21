using System.Net.Http.Headers;

namespace Voidstrap.Utility;

internal sealed class RateBudget(int limit)
{
    private const int WindowMs = 61_000;

    private const int ResetMarginMs = 1_000;

    private const int MaxResetSeconds = 300;

    private readonly object _lock = new();

    private int _left = limit;

    private long _resetAt;

    public int Limit { get; } = limit;

    public int Take(int wanted, int reserve = 0, int unit = 1)
    {
        lock (_lock)
        {
            Roll();
            int taken = Math.Clamp(_left - reserve, 0, Math.Max(0, wanted));
            taken -= taken % unit;
            if (taken <= 0)
                return 0;
            _left -= taken;
            StartWindow();
            return taken;
        }
    }

    public int WaitMs(int needed)
    {
        lock (_lock)
        {
            Roll();
            return _left >= needed ? 0 : (int)Math.Max(1, _resetAt - Environment.TickCount64);
        }
    }

    public void Drain()
    {
        lock (_lock)
        {
            _left = 0;
            StartWindow();
        }
    }

    public void Observe(HttpResponseMessage response)
    {
        int reset = ReadHeader(response.Headers, "x-ratelimit-reset");
        int remaining = ReadHeader(response.Headers, "x-ratelimit-remaining");
        lock (_lock)
        {
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                _left = 0;
            else if (reset > 0 && remaining >= 0)
                _left = Math.Min(_left, remaining);
            if (reset > 0)
                _resetAt = Environment.TickCount64 + Math.Min(reset, MaxResetSeconds) * 1_000L + ResetMarginMs;
            else if (_left == 0)
                StartWindow();
        }
    }

    private void Roll()
    {
        if (_resetAt == 0 || Environment.TickCount64 < _resetAt)
            return;
        _left = Limit;
        _resetAt = 0;
    }

    private void StartWindow()
    {
        if (_resetAt == 0)
            _resetAt = Environment.TickCount64 + WindowMs;
    }

    private static int ReadHeader(HttpResponseHeaders headers, string name) =>
        headers.TryGetValues(name, out IEnumerable<string>? values)
        && int.TryParse(values.First().Split(',')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : -1;
}
