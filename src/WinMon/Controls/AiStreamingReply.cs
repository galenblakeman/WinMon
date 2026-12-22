using System.Windows;
using System.Windows.Controls;

namespace WinMon.Controls;

/// <summary>
/// A reply while it streams, one text block per line. Each refresh rebuilds only the last, unfinished line. A single
/// block would format and lay out the whole reply again about nine times a second.
/// </summary>
public sealed class AiStreamingReply : StackPanel
{
    private string _shown = "";
    private int _finishedLength;
    private int _finishedLines;
    private string? _fence;

    internal void Show(string text)
    {
        if (!text.AsSpan().StartsWith(_shown.AsSpan(0, _finishedLength)))
            (_finishedLength, _finishedLines, _fence) = (0, 0, null);
        _shown = text;
        Children.RemoveRange(_finishedLines, Children.Count - _finishedLines);

        while (text.IndexOf('\n', _finishedLength) is >= 0 and var end)
        {
            AddLine(text[_finishedLength..end], ref _fence);
            _finishedLength = end + 1;
            _finishedLines = Children.Count;
        }

        var fence = _fence;
        if (_finishedLength < text.Length) AddLine(text[_finishedLength..], ref fence);
    }

    private void AddLine(string line, ref string? fence)
    {
        line = line.TrimEnd('\r');
        if (AiReplyText.IsFence(line, ref fence)) return;
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap };
        Children.Add(block);
        AiReplyText.AppendLine(block.Inlines, line, fence is not null, block.FontSize);
    }
}
