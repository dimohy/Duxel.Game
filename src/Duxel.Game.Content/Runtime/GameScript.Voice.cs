namespace Duxel.Game;

public abstract partial class GameScript
{
    /// <summary>True when Studio included Assets/voice.json and its optional audio backend.</summary>
    public bool SupportsVoice =>
#if DUXEL_VOICE
        true;
#else
        false;
#endif

    /// <summary>Listen on the accepted game session. Microphone access always starts off.
    /// The script owns the result and must dispose it before leaving or reconnecting.</summary>
    public GameVoiceChat OpenVoice(GameConnection connection, IGameVoiceDevice? device = null)
    {
#if DUXEL_VOICE
        var settings = GameVoiceSettings.Parse(File.ReadAllBytes(Path.Combine(AssetDirectory, "voice.json")));
#if DUXEL_BROWSER
        device ??= new BrowserVoiceDevice();
#else
        device ??= GameAudioDevice.CreateVoiceDevice();
#endif
#if DUXEL_SPEECH
        var speech = GameSpeechSettings.Parse(File.ReadAllBytes(Path.Combine(AssetDirectory, "speech.json")));
#endif
        var chat = new GameVoiceChat(connection, settings.Command, device, new StudioVoiceCodec());
#if DUXEL_SPEECH
        chat.ConfigureSpeech((language, token) => StudioSpeech.Open(speech, SaveDirectory, language, token),
            Input.Touch.Enabled ? speech.MobileIdle : speech.Idle);
#endif
        return chat;
#else
        throw new InvalidOperationException("Enable voice in Studio with " + GameVoiceSettings.Asset);
#endif
    }
}
