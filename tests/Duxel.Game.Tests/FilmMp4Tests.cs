using System.Runtime.Versioning;
using Duxel.Core;
using Duxel.Game;

internal static partial class Program
{
    [SupportedOSPlatform("windows6.2")]
    private static void FilmMp4Tests(string directory)
    {
        Directory.CreateDirectory(directory);
        string FileName(string name) => Path.Combine(directory, name + ".mp4");
        var format = new FilmFormat(640, 360, 30, 90);
        FilmMp4.CheckSupport(directory, format);
        Throws<ArgumentException>(() => FilmMp4.CheckSupport(directory, new(641, 359, 30, 30)), "Even NV12 dimensions");
        Check(!Directory.EnumerateFiles(directory).Any(), "Codec probes leave no files");
        var colors = new UiColor[] { new(255, 255, 255), new(255, 255, 0), new(0, 255, 255), new(0, 255, 0),
            new(255, 0, 255), new(255, 0, 0), new(0, 0, 255), new(0, 0, 0) };
        int drawn = 0;
        void Draw(UiOffscreenSurface s, FilmSceneTime time)
        {
            for (int y = 0; y < 300; y++)
                for (int i = 0; i < 8; i++) s.Colors.Slice(y * s.Width + i * 80, 80).Fill(colors[i]);
            for (int y = 300; y < 360; y++)
                s.Colors.Slice(y * s.Width + 7 * time.Frame.Index, 6).Fill(colors[0]);
            drawn++;
        }
        FilmRegion Tone(int hz)
        {
            float[] samples = new float[48000];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = .25f * MathF.Sin(MathF.Tau * hz * i / 48000f);
            return new(FilmBus.Music, new(48000, 1, samples), 24000);
        }
        var audio = new FilmAudio(Tone(440));
        var film = new Film(format, [new("chart", 0, 3)], new Dictionary<string, FilmDraw> { ["chart"] = Draw }, audio);
        int count = 0;
        film.SaveMp4(FileName("chart"), observer: frame =>
        {
            if (frame.Time.Index != count++) throw new Exception("Non-monotone observer");
        });
        Check(count == format.Frames && drawn == count && File.Exists(FileName("chart")), "Encoded full chart");
        Throws<IOException>(() => film.SaveMp4(FileName("chart")), "Never overwrite existing file");
        FilmMp4.ReplaceAudio(FileName("chart"), FileName("remix"), format, audio.Replace(FilmBus.Music, Tone(880)));
        Check(drawn == count && File.Exists(FileName("remix")), "Remux without rendering");
        film.SaveMp4(FileName("range"), 12, 30);
        film.SaveMp4(FileName("silent"), 0, 15, new(IncludeAudio: false));
        Throws<FilmFrameException>(() => film.SaveMp4(FileName("broken"), 0, 3,
            observer: frame => throw new InvalidDataException("Abort")), "Sink failure");
        using var cancel = new CancellationTokenSource();
        Throws<OperationCanceledException>(() => film.SaveMp4(FileName("stopped"), observer: _ => cancel.Cancel(),
            cancellation: cancel.Token), "Cancellation during encoding");
        Throws<InvalidDataException>(() => FilmMp4.ReplaceAudio(FileName("chart"), FileName("wrong"), new(64, 64, 30, 90), audio),
            "Reject mismatched stream");
        Check(Directory.EnumerateFiles(directory).Count() == 4, "No failed output, no leftover staging file");
    }
}
