using System.Text;

namespace LeafStem.Engine.Processes;

/// <summary>S6.60 (F2 A): reads a running program's output line by line; unlike <see cref="StreamReader.ReadLineAsync()"/> a line
/// without an end cannot grow without limit. At <c>maxLine</c> characters the line is handed over in pieces, or, with
/// <c>cut</c> false (a protocol, where a piece means nothing), reading stops with <see cref="StemProcessException"/>.</summary>
public sealed class StemLineReader(TextReader reader, int maxLine, bool cut)
{
    private readonly char[] _buffer = new char[4096];
    private readonly StringBuilder _line = new();
    private int _at, _count;
    private bool _skipFeed;

    public async ValueTask<string?> ReadLine(CancellationToken cancel = default)
    {
        while (true)
        {
            if (_at == _count)
            {
                _at = 0;
                _count = await reader.ReadAsync(_buffer.AsMemory(), cancel).ConfigureAwait(false);
                if (_count == 0) return _line.Length > 0 ? Take() : null;
            }
            if (_skipFeed)
            {
                _skipFeed = false;
                if (_buffer[_at] == '\n') { _at++; continue; }
            }
            int end = _buffer.AsSpan(_at, _count - _at).IndexOfAny('\r', '\n');
            int n = end < 0 ? _count - _at : end;
            int room = maxLine - _line.Length;
            if (n > room)
            {
                if (!cut) throw new StemProcessException("output-limit", "一行輸出太長，已停止讀取。");
                _line.Append(_buffer, _at, room);
                _at += room;
                return Take();
            }
            _line.Append(_buffer, _at, n);
            _at += n;
            if (end < 0) continue;
            _skipFeed = _buffer[_at++] == '\r';
            return Take();
        }
    }

    private string Take()
    {
        string line = _line.ToString();
        _line.Clear();
        return line;
    }
}
