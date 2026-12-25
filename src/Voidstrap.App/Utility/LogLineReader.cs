namespace Voidstrap.Utility;

internal sealed class LogLineReader(StreamReader reader)
{
    private readonly char[] _buffer = new char[4096];
    private readonly StringBuilder _line = new();
    private int _position;
    private int _length;

    public async ValueTask<string?> NextAsync(CancellationToken token)
    {
        while (true)
        {
            int end = Array.IndexOf(_buffer, '\n', _position, _length - _position);
            if (end >= 0)
            {
                _line.Append(_buffer, _position, end - _position);
                _position = end + 1;
                string line = _line.ToString().TrimEnd('\r');
                _line.Clear();
                return line;
            }
            _line.Append(_buffer, _position, _length - _position);
            _position = 0;
            _length = 0;
            _length = await reader.ReadAsync(_buffer, token).ConfigureAwait(false);
            if (_length == 0)
                return null;
        }
    }
}
