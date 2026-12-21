namespace Duxel.Game;

// All state is advanced by the existing game loop. No timer or recognition
// thread runs during silence. A detached capture can never produce a new line.
internal sealed class GameSpeechCapture(GameSpeechLoader load, GameSpeechLanguage language,
    TimeSpan idle, TimeProvider clock, Task previous, bool draft)
{
    private const int Frame = GameVoiceChat.FrameSamples;
    private const int After = 12, MaxFrames = 200;
    // Keep enough context for initial consonants and soft endings. Do not
    // include the whole 480 ms of silence used to detect the utterance end.
    private readonly int _padding = language == GameSpeechLanguage.Korean ? 3 : 4;
    private readonly short[] _history = new short[4 * Frame];
    private readonly short[] _clip = new short[MaxFrames * Frame];
    private readonly CancellationTokenSource _stop = new();
    private readonly Queue<(short[] Pcm, long At)> _waiting = new(2);
    private readonly Queue<(string Text, long At)> _lines = new(2);
    private readonly TimeSpan _stale = TimeSpan.FromSeconds(draft ? 90 : 12);
    private Task<IGameSpeechModel>? _load;
    private IGameSpeechModel? _model;
    private Task<string>? _recognition;
    private int _cursor, _historyCount, _length, _active, _quiet;
    private int _run, _longest;
    private long _lastActivity, _started;
    private bool _startedOnce;
    private double _noise = 60, _min, _peak;
    private Task _release = previous;
    internal string? Backend => _model?.Backend;
    // Five isolated taps can fit within the end-of-utterance timeout.
    // Require at least one continuous 120 ms sound before waking a model.
    private bool HasPhrase => _active >= 5 && _longest >= 3 && _peak > _min * 1.25;
    internal bool Pending => HasPhrase || _waiting.Count > 0 || _recognition != null || _lines.Count > 0;
    internal GameSpeechState State => _load != null ? GameSpeechState.Loading :
        _recognition != null ? GameSpeechState.Transcribing :
        _model == null ? GameSpeechState.Sleeping : GameSpeechState.Ready;

    internal void Pump()
    {
        if (!_startedOnce) { _startedOnce = true; BeginLoad(); }
        if (_load is { IsCompleted: true })
        {
            _model = _load.GetAwaiter().GetResult();
            _load = null;
        }
        if (_recognition is { IsCompleted: true })
        {
            string text = _recognition.GetAwaiter().GetResult();
            _recognition = null;
            if (clock.GetElapsedTime(_started) <= _stale && !string.IsNullOrWhiteSpace(text))
            {
                if (_lines.Count == 2) _lines.Dequeue();
                _lines.Enqueue((text, _started));
            }
        }
        if (_model == null || _recognition != null) return;
        while (_waiting.TryDequeue(out var next))
        {
            if (clock.GetElapsedTime(next.At) <= _stale)
            {
                _started = next.At;
                _recognition = Recognize(_model, next.Pcm, _stop.Token);
                return;
            }
            Array.Clear(next.Pcm);
        }
        if (_length == 0 && clock.GetElapsedTime(_lastActivity) >= idle)
        {
            _release = _model.DisposeAsync().AsTask();
            _model = null;
        }
    }

    private static async Task<string> Recognize(IGameSpeechModel model, short[] utterance, CancellationToken token)
    {
        try { return await model.RecognizeAsync(utterance, token).ConfigureAwait(false); }
        finally { Array.Clear(utterance); }
    }

    private void BeginLoad()
    {
        _lastActivity = clock.GetTimestamp();
        _load = Open(_release, _stop.Token);
    }

    private async Task<IGameSpeechModel> Open(Task closing, CancellationToken token)
    {
        await closing.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return await load(language, token).ConfigureAwait(false);
    }

    internal string? Read()
    {
        while (_lines.TryDequeue(out var line))
            if (clock.GetElapsedTime(line.At) <= _stale) return line.Text;
        return null;
    }

    internal bool Capture(ReadOnlySpan<short> frame, long power)
    {
        double level = Math.Sqrt(power / (double)Frame);
        bool voiced = level >= Math.Max(160, _noise * 2.8);
        if (_length == 0 && !voiced)
        {
            _noise += .05 * (level - _noise);
            frame.CopyTo(_history.AsSpan(_cursor * Frame));
            _cursor = (_cursor + 1) % _padding;
            _historyCount = Math.Min(_padding, _historyCount + 1);
            return false;
        }
        if (_length == 0)
        {
            // Keep the first consonant even when the model has gone to sleep.
            for (int n = 0; n < _historyCount; n++)
            {
                int index = (_cursor - _historyCount + _padding + n) % _padding;
                _history.AsSpan(index * Frame, Frame).CopyTo(_clip.AsSpan(n * Frame));
            }
            _length = _historyCount;
            _historyCount = _cursor = 0;
            _min = double.MaxValue;
            _peak = 0;
        }
        frame.CopyTo(_clip.AsSpan(_length++ * Frame));
        if (voiced)
        {
            _quiet = 0;
            _peak = Math.Max(_peak, level);
            _min = Math.Min(_min, level);
            _active++;
            _longest = Math.Max(_longest, ++_run);
            if (HasPhrase)
            {
                _lastActivity = clock.GetTimestamp();
                if (_model == null && _load == null) BeginLoad();
            }
        }
        else
        {
            _run = 0;
            ++_quiet;
        }
        if (_quiet >= After || _length == MaxFrames)
        {
            int keep = _length - Math.Max(0, _quiet - _padding);
            if (HasPhrase && keep >= 7)
            {
                if (_waiting.Count == 2) Array.Clear(_waiting.Dequeue().Pcm);
                _waiting.Enqueue((_clip[..(keep * Frame)], clock.GetTimestamp()));
            }
            Array.Clear(_clip, 0, _length * Frame);
            _length = _active = _quiet = _run = _longest = 0;
        }
        return voiced;
    }

    internal async Task StopAsync()
    {
        _stop.Cancel();
        Array.Clear(_history);
        Array.Clear(_clip);
        while (_waiting.TryDequeue(out var next)) Array.Clear(next.Pcm);
        _lines.Clear();
        try
        {
            if (_model != null) await _model.DisposeAsync().ConfigureAwait(false);
            if (_load != null)
            {
                try { _model = await _load.ConfigureAwait(false); }
                catch (Exception) when (_load.IsCanceled || _load.IsFaulted) { /* Pump reports any live failure. */ }
                if (_model != null) await _model.DisposeAsync().ConfigureAwait(false);
            }
            if (_recognition != null)
            {
                try { await _recognition.ConfigureAwait(false); }
                catch (Exception) when (_recognition.IsCanceled || _recognition.IsFaulted) { /* No late delivery. */ }
            }
            await _release.ConfigureAwait(false);
        }
        finally { _stop.Dispose(); }
    }
}
