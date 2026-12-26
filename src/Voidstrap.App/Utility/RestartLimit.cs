namespace Voidstrap.Utility;

internal sealed class RestartLimit(int perMinute)
{
    private readonly Queue<DateTime> _restarts = new();

    public bool TryUse()
    {
        DateTime now = DateTime.UtcNow;
        while (_restarts.Count > 0 && now - _restarts.Peek() > TimeSpan.FromMinutes(1))
            _restarts.Dequeue();
        if (_restarts.Count >= perMinute)
            return false;
        _restarts.Enqueue(now);
        return true;
    }

    public void Clear() => _restarts.Clear();
}
