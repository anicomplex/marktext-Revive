using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Core.Markdown;

/// <summary>Reads lines out of a rope through a sliding window, so parsing never materialises the whole document.</summary>
internal sealed class LineSource(Rope text)
{
    private const int WindowSize = 32 * 1024;

    public char[] Buffer = new char[Math.Min(WindowSize, Math.Max(16, text.Length))];
    private int _windowStart;
    private int _windowLength;

    /// <summary>Buffer range of the current line without "\n" or "\r\n".</summary>
    public int Start, End;

    /// <summary>Document offset of the current line and of the line after it.</summary>
    public int Offset, NextOffset;

    public bool HasTerminator;

    public Rope Text => text;

    public bool Read(int offset)
    {
        if (offset >= text.Length) return false;
        int index = offset - _windowStart;
        if (index < 0 || index >= _windowLength) Load(offset, WindowSize);
        while (true)
        {
            index = offset - _windowStart;
            int found = Buffer.AsSpan(index, _windowLength - index).IndexOf('\n');
            if (found < 0 && _windowStart + _windowLength < text.Length)
            {
                // The line crosses the window: restart the window at the line, growing it when the line itself is larger.
                Load(offset, index == 0 ? checked(_windowLength * 4) : WindowSize);
                continue;
            }
            Offset = offset;
            Start = index;
            if (found < 0)
            {
                End = _windowLength;
                HasTerminator = false;
                NextOffset = text.Length;
            }
            else
            {
                End = index + found;
                HasTerminator = true;
                NextOffset = offset + found + 1;
                if (End > Start && Buffer[End - 1] == '\r') End--;
            }
            return true;
        }
    }

    private void Load(int offset, int size)
    {
        int length = Math.Min(size, text.Length - offset);
        if (Buffer.Length < length) Buffer = new char[length];
        text.CopyTo(offset, Buffer.AsSpan(0, length));
        _windowStart = offset;
        _windowLength = length;
    }
}
