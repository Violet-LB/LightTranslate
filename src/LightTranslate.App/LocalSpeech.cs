using System.Runtime.InteropServices;

namespace LightTranslate.App;

/// <summary>只在用户点击朗读时使用 Windows 已安装的 SAPI 语音，按纯文本播放。</summary>
internal sealed class LocalSpeech : IDisposable
{
    private object? _speaker;
    private const int Flags = 1 | 2 | 16; // asynchronous, purge, not XML
    internal bool IsSpeaking
    {
        get
        {
            try { return _speaker is not null && ((dynamic)_speaker).Status.RunningState == 2; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
        }
    }

    internal bool Speak(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        try
        {
            if (_speaker is null)
            {
                var type = Type.GetTypeFromProgID("SAPI.SpVoice");
                if (type is null) return false;
                _speaker = Activator.CreateInstance(type);
            }
            if (_speaker is null) return false;
            dynamic voice = _speaker;
            var chinese = text.Count(c => c is >= '\u3400' and <= '\u9fff') * 3 > text.Count(char.IsAsciiLetter);
            dynamic voices = voice.GetVoices(chinese ? "Language=804" : "Language=409", "");
            try
            {
                if (voices.Count > 0)
                {
                    object token = voices.Item(0);
                    try { voice.Voice = token; }
                    finally { Marshal.ReleaseComObject(token); }
                }
            }
            finally { Marshal.ReleaseComObject(voices); }
            voice.Speak(text.Length <= 8000 ? text : text[..8000], Flags);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    internal void Stop()
    {
        if (_speaker is null) return;
        try { ((dynamic)_speaker).Speak("", Flags); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }

    public void Dispose()
    {
        Stop();
        if (_speaker is not null) Marshal.ReleaseComObject(_speaker);
        _speaker = null;
    }
}
