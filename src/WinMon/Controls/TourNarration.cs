using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.CSharp.RuntimeBinder;

namespace WinMon.Controls;

internal interface ITourNarration : IDisposable
{
    bool Read(string text);
    bool IsSpeaking { get; }
    void Stop();
}

/// <summary>On-demand, local Windows speech. The asynchronous SAPI queue is purged between tour steps.</summary>
internal sealed class TourNarration : ITourNarration
{
    // SpeechVoiceSpeakFlags in Windows SAPI.
    private const int Async = 1;
    private const int PurgeBeforeSpeak = 2;
    private const int PlainText = 16;
    private object? _voice;

    public bool Read(string text)
    {
        try
        {
            if (_voice is null && Type.GetTypeFromProgID("SAPI.SpVoice") is { } speechType)
                _voice = Activator.CreateInstance(speechType);
            if (_voice is null) return false;
            ((dynamic)_voice).Speak(text, Async | PurgeBeforeSpeak | PlainText);
            return true;
        }
        catch (Exception error) when (error is COMException or RuntimeBinderException)
        {
            Trace.TraceWarning("WinMon could not read the guided tour: {0}", error.GetType().Name);
            return false;
        }
    }

    public bool IsSpeaking
    {
        get
        {
            try
            {
                return _voice is not null && !(bool)((dynamic)_voice).WaitUntilDone(0);
            }
            catch (Exception error) when (error is COMException or RuntimeBinderException)
            {
                Trace.TraceWarning("WinMon could not check tour speech: {0}", error.GetType().Name);
                return false;
            }
        }
    }

    public void Stop()
    {
        if (_voice is not null) Read("");
    }

    public void Dispose()
    {
        if (_voice is null) return;
        Stop();
        Marshal.ReleaseComObject(_voice);
        _voice = null;
    }
}
