using Duxel.Game;
using Duxel.Game.Server;
using System.Text;

internal static class SpeechTests
{
    private sealed class Clock : TimeProvider
    {
        public long Milliseconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;
    }

    private sealed class Input : IGameVoiceDevice
    {
        public MicrophoneState Microphone { get; private set; }
        public string Device = "";
        public Queue<short> Amplitudes = new();
        public void StartMicrophone(string id) { Device = id; SetMicrophone(true); }
        public void SetMicrophone(bool enable)
        {
            Microphone = enable ? MicrophoneState.On : MicrophoneState.Off;
            if (!enable) Amplitudes.Clear();
        }
        public bool Read(short[] samples)
        {
            if (!Amplitudes.TryDequeue(out short level)) return false;
            for (int i = 0; i < samples.Length; i++) samples[i] = (short)(level * Math.Sin(.08*i));
            return true;
        }
        public void Play(int speaker, short[] samples) => throw new Exception("Unexpected echo.");
        public void Dispose() => SetMicrophone(false);
    }

    private sealed class Model : IGameSpeechModel
    {
        public string Backend => "test";
        public int Calls;
        public bool Closed;
        public TaskCompletionSource<string>? Hold;
        public Task<string> RecognizeAsync(ReadOnlyMemory<short> samples, CancellationToken token)
        {
            if (Closed || samples.Length < 4000 || !samples.Span.ContainsAnyExcept((short)0)) throw new Exception("Missing first word.");
            Calls++;
            return Hold?.Task ?? Task.FromResult("hello");
        }
        public ValueTask DisposeAsync() { Closed = true; return default; }
    }

    internal static async Task Verify(GameConnection connection, TrafficGame server)
    {
        CheckAudience();
        const string json = """
            {"desktop":"https://example.org/v1/","web":"speech/v1/","idleSeconds":180,"mobileIdleSeconds":60,
            "words":[{"term":"가나다","aliases":["가나따"],"phonetic":true}]}
            """;
        GameSpeechSettings Parse(string text) => GameSpeechSettings.Parse(Encoding.UTF8.GetBytes(text));
        var settings = Parse(json);
        foreach (var bad in new[] { "{}", json.Replace("180","0"), json.Replace("60","999"), json.Replace("https:","http:"),
            json.Replace("speech/v1/", "../v1/"), json.Replace("가나따","가나다"), json.Replace("가나다","abc") })
        {
            try { Parse(bad); throw new Exception("Invalid speech settings accepted."); }
            catch (InvalidDataException) { }
        }
        foreach (var idle in new[] { settings.Idle, settings.MobileIdle })
        {
            var clock = new Clock();
            var audio = new Input();
            await using var chat = new GameVoiceChat(connection, 3, audio, new StudioVoiceCodec());
            var models = new List<Model>();
            bool fail = false;
            chat.ConfigureSpeech((language, token) =>
            {
                if (fail) return Task.FromException<IGameSpeechModel>(new IOException("offline"));
                var model = new Model();
                models.Add(model);
                return Task.FromResult<IGameSpeechModel>(model);
            }, idle, clock);
            void Check(bool condition, string reason)
            {
                if (!condition) throw new Exception(reason + " " + chat.SpeechError);
            }
            void Speak(short step = 400)
            {
                for (int i = 0; i < 10; ++i) audio.Amplitudes.Enqueue((short)(900+i*step));
                for (int i = 0; i < 13; ++i) audio.Amplitudes.Enqueue(0);
                for (int i = 0; i < 10; ++i) chat.Pump();
            }
            void Taps()
            {
                for (int i = 0; i < 7; ++i)
                {
                    audio.Amplitudes.Enqueue((short)(2000 + i * 1000));
                    audio.Amplitudes.Enqueue(0);
                    audio.Amplitudes.Enqueue(0);
                }
                for (int i = 0; i < 13; ++i) audio.Amplitudes.Enqueue(0);
                for (int i = 0; i < 20; ++i) chat.Pump();
            }
            int baseline = server.VoicePackets;
            chat.SetMode(GameVoiceMode.Text, GameSpeechLanguage.Korean);
            chat.Pump();
            Check(models.Count == 0 && chat.Microphone == MicrophoneState.Off, "Muted mode switch opened input.");
            chat.SetMicrophone(true, "chosen");
            chat.Pump();
            Speak(0);
            Check(models[0].Calls == 0 && chat.ReadTranscript() == null, "Stationary tone became speech.");
            Taps();
            Check(models[0].Calls == 0 && chat.ReadTranscript() == null, "Repeated taps became speech.");
            Speak();
            Check(chat.ReadTranscript() == "hello" && chat.ReadTranscript() == null, "Not exactly one transcript.");
            clock.Milliseconds = (long)idle.TotalMilliseconds - 1;
            chat.Pump();
            Check(!models[0].Closed, "Early model eviction.");
            ++clock.Milliseconds;
            chat.Pump();
            Check(models[0].Closed && chat.SpeechState == GameSpeechState.Sleeping, "Model resident past idle timeout.");
            for (int i = 0; i < 100; ++i) chat.Pump();
            Check(models.Count == 1, "Idle reload.");
            Taps();
            Check(models.Count == 1 && chat.SpeechState == GameSpeechState.Sleeping, "Taps woke a sleeping model.");
            Speak();
            Check(models.Count == 2 && chat.ReadTranscript() == "hello", "Wake lost the first utterance.");
            var pending = models[1].Hold = new();
            Speak();
            chat.SetMode(GameVoiceMode.Text, GameSpeechLanguage.English);
            pending.SetResult("stale");
            for (int i = 0; i < 20 && models.Count < 3; i++) { chat.Pump(); await Task.Delay(1); }
            Check(models[1].Closed && chat.ReadTranscript() == null && audio.Device == "chosen", "Late result or wrong input.");
            Check(chat.SentFrames == 0 && server.VoicePackets == baseline, "Text mode uploaded audio.");
            chat.SetMode(GameVoiceMode.Draft, GameSpeechLanguage.Korean);
            Speak();
            clock.Milliseconds += 16000;
            Check(chat.SpeechPending && chat.ReadTranscript() == null && chat.ReadDraft() == "hello" &&
                !chat.SpeechPending && chat.SentFrames == 0, "Private draft was lost or reached public text.");
            var hold = models[^1].Hold = new();
            Speak();
            Check(chat.SpeechPending, "Allowing post before final recognition.");
            chat.SetMode(GameVoiceMode.Text, GameSpeechLanguage.English);
            hold.SetResult("private");
            for (int i = 0; i < 20 && chat.SpeechState != GameSpeechState.Ready; i++) { chat.Pump(); await Task.Delay(1); }
            Check(chat.ReadDraft() == null && chat.ReadTranscript() == null && chat.SentFrames == 0 &&
                server.VoicePackets == baseline, "Late draft escaped into public chat or audio.");
            Speak();
            clock.Milliseconds += 16000;
            Check(chat.ReadDraft() == null && chat.ReadTranscript() == null, "Stale public caption replayed.");
            chat.SetMode(GameVoiceMode.Voice, GameSpeechLanguage.English);
            Speak();
            for (int i = 0; i < 50 && server.VoicePackets == baseline; i++) await Task.Delay(5);
            Check(chat.SentFrames > 0 && server.VoicePackets > baseline, "Voice did not resume.");
            fail = true;
            chat.SetMode(GameVoiceMode.Text, GameSpeechLanguage.English);
            long sent = chat.SentFrames;
            Speak();
            Check(chat.SpeechError is IOException && chat.Microphone == MicrophoneState.Off && chat.SentFrames == sent,
                "A failed model turned on audio.");
        }
        Console.WriteLine("PASS microphone source separation on QUIC, isolated drafts, desktop/mobile expiry, first utterance, late replies, offline mute");
    }

    private static void CheckAudience()
    {
        var clock = new Clock();
        var room = new GameVoiceRoom(12, 24, clock);
        GamePlayer speaker = new("speaker", Guid.NewGuid()), ear = new("listener", Guid.NewGuid());
        bool Has(GameVoiceRoom.Audience group) => group.Contains(ear.Id, ear.ConnectionId);
        room.Move(speaker, -1, 0, -1);
        room.Move(ear, -1, 24, -1);
        var outside = room.CaptureAudience(speaker);
        room.Move(ear, 17, 0, -1);
        var nearby = room.CaptureAudience(speaker);
        if (Has(outside) || !Has(nearby) || !nearby.Contains(speaker.Id, speaker.ConnectionId))
            throw new Exception("Captions require a nearby, current session at the time of speech.");
        room.Move(speaker, -9, 0, -1);
        if (Has(nearby)) throw new Exception("No delivery after speaker leaves range.");
        room.Move(speaker, -1, 0, -1);
        room.Move(ear, 60, 0, -1);
        room.Move(ear, 17, 0, -1);
        if (Has(nearby)) throw new Exception("No replay after jumping to another area.");
        nearby = room.CaptureAudience(speaker);
        clock.Milliseconds += 2501;
        if (Has(nearby)) throw new Exception("Stale listener.");
        room.Move(ear, 17, 0, -1);
        room.Move(speaker, -1, 0, -1);
        if (Has(nearby)) throw new Exception("No replay after a stale position.");
        nearby = room.CaptureAudience(speaker);
        room.Leave(ear);
        ear = new(ear.Id, Guid.NewGuid());
        room.Move(ear, 17, 0, -1);
        if (Has(nearby)) throw new Exception("No replay after reconnect.");
        Console.WriteLine("PASS voice audience at capture and delivery, 3D range, stale positions, travel and reconnect");
    }
}
