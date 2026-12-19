namespace Duxel.Game;

public sealed partial class GameVoiceChat
{
    private GameSpeechLoader? _loadSpeech;
    private TimeSpan _idle;
    private TimeProvider _clock = TimeProvider.System;
    private GameSpeechCapture? _speech;
    private Task _speechClosed = Task.CompletedTask;
    private string _deviceId = "";

    public bool SupportsSpeech => _loadSpeech != null;
    public GameVoiceMode Mode { get; private set; }
    public GameSpeechLanguage Language { get; private set; }
    public GameSpeechState SpeechState => SpeechError != null ? GameSpeechState.Failed :
        _speech?.State ?? GameSpeechState.Off;
    public string? SpeechBackend => _speech?.Backend;
    public bool SpeechPending => _speech?.Pending == true;
    public Exception? SpeechError { get; private set; }

    /// <summary>Attach an on-device recognizer before enabling the microphone. No microphone or model is opened.</summary>
    public void ConfigureSpeech(GameSpeechLoader loader, TimeSpan idle, TimeProvider? clock = null)
    {
        ObjectDisposedException.ThrowIf(_closed != null, this);
        ArgumentNullException.ThrowIfNull(loader);
        if (idle <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(idle));
        if (_requested) throw new InvalidOperationException("Mute before configuring speech.");
        _loadSpeech = loader;
        _idle = idle;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>Call only from an explicit local gesture. Preserve a live mic and its device.
    /// Stop any pending permission request. Reopen capture across modes to discard old PCM.</summary>
    public void SetMode(GameVoiceMode mode, GameSpeechLanguage language)
    {
        ObjectDisposedException.ThrowIf(_closed != null, this);
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (!Enum.IsDefined(language)) throw new ArgumentOutOfRangeException(nameof(language));
        if (mode != GameVoiceMode.Voice && !SupportsSpeech) throw new InvalidOperationException("Speech is not configured.");
        if (Mode == mode && Language == language) return;
        bool resume = _requested && Microphone == MicrophoneState.On;
        if (_requested) SetMicrophone(false);
        SpeechError = null;
        Mode = mode;
        Language = language;
        if (resume) SetMicrophone(true, _deviceId);
    }

    /// <summary>Consume one fresh local transcript. The game decides whether and where to send it.</summary>
    public string? ReadTranscript() => _requested && Mode == GameVoiceMode.Text &&
        Microphone == MicrophoneState.On ? _speech?.Read() : null;

    /// <summary>Consume only private dictation. Never returns general chat.</summary>
    public string? ReadDraft() => _requested && Mode == GameVoiceMode.Draft &&
        Microphone == MicrophoneState.On ? _speech?.Read() : null;

    private void PumpSpeech()
    {
        _speech ??= new GameSpeechCapture(_loadSpeech!, Language, _idle, _clock, _speechClosed,
            Mode == GameVoiceMode.Draft);
        try { _speech.Pump(); }
        catch (Exception error)
        {
            SpeechError = error;
            SetMicrophone(false);
        }
    }

    private void StopSpeech()
    {
        if (_speech == null) return;
        _speechClosed = _speech.StopAsync();
        _speech = null;
    }
}
