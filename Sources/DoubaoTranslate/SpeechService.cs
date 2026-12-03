using System;
using System.Globalization;
using System.Speech.Synthesis;

namespace DoubaoTranslate;

/// <summary>朗读译文（对应 Mac 版的 AVSpeechSynthesizer）。所有成员在 UI 线程调用。</summary>
public sealed class SpeechService : IDisposable
{
    private SpeechSynthesizer? synthesizer;

    public bool IsSpeaking => synthesizer?.State == SynthesizerState.Speaking;

    public void Stop() => synthesizer?.SpeakAsyncCancelAll();

    /// <summary>按目标语言挑选嗓音后朗读；系统里没有对应语言的嗓音时使用默认嗓音。</summary>
    public void Speak(string text, string languageCode)
    {
        var synthesizer = this.synthesizer ??= CreateSynthesizer();
        synthesizer.SpeakAsyncCancelAll();
        SelectVoice(synthesizer, languageCode);
        synthesizer.SpeakAsync(text);
    }

    private static SpeechSynthesizer CreateSynthesizer()
    {
        var created = new SpeechSynthesizer();
        try
        {
            created.SetOutputToDefaultAudioDevice();
        }
        catch
        {
            // 没有音频设备时仍允许创建，朗读时静默失败。
        }
        return created;
    }

    private static void SelectVoice(SpeechSynthesizer synthesizer, string languageCode)
    {
        string? languageName = null;
        try
        {
            languageName = CultureInfo.GetCultureInfo(languageCode).TwoLetterISOLanguageName;
        }
        catch (CultureNotFoundException)
        {
            return;
        }

        foreach (var voice in synthesizer.GetInstalledVoices())
        {
            if (!voice.Enabled)
            {
                continue;
            }
            var culture = voice.VoiceInfo.Culture;
            if (culture is not null && string.Equals(culture.TwoLetterISOLanguageName, languageName, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    synthesizer.SelectVoice(voice.VoiceInfo.Name);
                }
                catch (InvalidOperationException)
                {
                    // 该嗓音无法使用，继续尝试下一个。
                }
                return;
            }
        }
    }

    public void Dispose() => synthesizer?.Dispose();
}
