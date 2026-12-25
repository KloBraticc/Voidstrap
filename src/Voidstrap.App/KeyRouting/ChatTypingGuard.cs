namespace Voidstrap.KeyRouting;

internal sealed class ChatTypingGuard
{
    public const int EnterKey = 0x0D;

    public const int EscapeKey = 0x1B;

    public const int ChatKey = 0xBF;

    private const long IdleMilliseconds = 5000;

    private bool _typing;

    private long _expiresAt;

    public void Reset() => _typing = false;

    public bool Observe(int key, bool paired, bool repeated, bool down, long now)
    {
        if (!down)
            return _typing;
        if (!_typing)
        {
            if (key != ChatKey || paired)
                return false;
            _typing = true;
            _expiresAt = now + IdleMilliseconds;
            return true;
        }
        if (now > _expiresAt || key is EnterKey or EscapeKey || (paired && repeated))
        {
            _typing = false;
            return false;
        }
        if (!paired)
            _expiresAt = now + IdleMilliseconds;
        return true;
    }
}
