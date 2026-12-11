using System.Text;
using System.Text.Json;

namespace DotAndGame.Shared;

public sealed class GameMessageReader(Stream stream) : IDisposable
{
    private const int MaxMessageLength = 16384;
    private readonly StreamReader _reader = new(stream, leaveOpen: true);
    private readonly char[] _buffer = new char[2048];
    private int _start;
    private int _end;

    public async Task<GameMessage?> ReadAsync(CancellationToken cancellationToken = default)
    {
        var line = new StringBuilder();
        while (true)
        {
            if (_start == _end)
            {
                _end = await _reader.ReadAsync(_buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                _start = 0;
                if (_end == 0)
                    return line.Length == 0 ? null : throw new IOException("Сообщение не завершено.");
            }

            int newline = Array.IndexOf(_buffer, '\n', _start, _end - _start);
            int length = (newline < 0 ? _end : newline) - _start;
            if (line.Length + length > MaxMessageLength)
                throw new IOException("Сообщение превышает допустимый размер.");

            line.Append(_buffer, _start, length);
            if (newline < 0)
            {
                _start = _end;
                continue;
            }
            _start = newline + 1;
            return JsonSerializer.Deserialize(line.ToString(), GameJsonContext.Default.GameMessage)
                ?? throw new JsonException("Пустое сообщение.");
        }
    }

    public void Dispose() => _reader.Dispose();
}
