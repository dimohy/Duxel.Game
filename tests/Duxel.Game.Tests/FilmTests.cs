using System.Numerics;
using Duxel.App;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;
using Duxel.Platform.Linux;
using Duxel.Platform.Windows;

internal static partial class Program
{
    private static void FilmTests()
    {
        FilmTimingTests();
        FilmMixerTests();
        FilmEnvelopeTests();
        FilmSurfaceTests();
        FilmPaintingTests();
        FilmFinishTests();
        Nv12Tests();
        FilmContourTests();
        FilmMotionTests();
        FilmDiagramTests();
        FilmPixelTests();
    }

    private static void FilmEnvelopeTests()
    {
        var sparse = FilmEnvelope.Parse("""{"points":[{"offset":480,"level":0},{"offset":1440,"level":0.604864}]}"""u8);
        var grid = FilmEnvelope.Parse("""{"step":480,"levels":[null,0,null,0.604864,null]}"""u8);
        Check(grid.SequenceEqual(sparse) && grid.SequenceEqual([new FilmGain(480, 0), new(1440, .604864f)]),
            "A skipped grid sample is not a zero level. Legacy and fixed-step envelopes agree.");
        var clip = new SoundClip(48000, 1, Enumerable.Repeat(1f, 1500).ToArray());
        var audio = new FilmAudio([new FilmRegion(FilmBus.Music, clip, curve: grid)]);
        var buffer = new float[2];
        audio.Mix(960, buffer);
        Check(buffer[0] == .302432f && buffer[1] == buffer[0], "Interpolate between the retained sample frames");
        foreach (var bad in new[]
        {
            """{"step":0,"levels":[1]}""", """{"step":-1,"levels":[1]}""", """{"step":480,"levels":[null]}""",
            """{"levels":[1,0.2]}""", """{"points":[]}""", """{"points":[],"step":100,"levels":[1]}"""
        })
            Throws<InvalidDataException>(() => FilmEnvelope.Parse(System.Text.Encoding.UTF8.GetBytes(bad)), "Malformed gain grid");
        Throws<System.Text.Json.JsonException>(
            () => FilmEnvelope.Parse("""{"step":1,"step":2,"levels":[1]}"""u8), "Reject duplicate envelope metadata");
    }

    private static void FilmTimingTests()
    {
        var format = new FilmFormat(4, 3, 30, 5289);
        var edge = new FilmFormat(1, 1, 30, 32);
        var one = new Film(edge, [new("a", 0, edge.SecondsAt(31)), new("b", edge.SecondsAt(31), edge.Duration)],
            new Dictionary<string, FilmDraw> { ["a"] = (_, _) => { }, ["b"] = (s, _) => s.Clear(new(17, 0, 0)) });
        Check(one.Preview(31).RgbaPixels[0] == 17, "One-frame shot on a non-exact floating boundary");
        Check(format.Ticks == 21156 && format.AudioFrames == 8462400 && format.Duration == 176.3, "176.3 second timeline");
        var unusual = new FilmFormat(2, 2, 59, 59 * 17);
        long previous = 0, audio = 0;
        for (int i = 0; i < unusual.Frames; i++)
        {
            var time = unusual.At(i);
            if (time.Timestamp != previous || time.FirstSample != audio) throw new Exception("Discontinuous film.");
            previous += time.Duration;
            audio += time.SampleCount;
        }
        Check(previous == 17 * TimeSpan.TicksPerSecond && audio == 17 * 48000, "No per-frame rounding drift");
        Check(format.At(480).Phase(480) == 0 && format.At(479).Phase(480) == 479d / 480, "Exclude a duplicated loop endpoint");
        Throws<ArgumentOutOfRangeException>(() => format.At(5289), "Reject one-past-end preview");
        int a = 0, b = 0;
        long ticks = 0;
        var scenes = new Dictionary<string, FilmDraw>
        {
            ["first"] = (surface, t) =>
            {
                if (ticks != t.Frame.Tick || t.Frame.FirstSample != t.Frame.Index * 1600L) throw new Exception("Out of sync");
                surface.Clear(new((byte)(ticks % 255), 31, 0), .25f);
                a++;
            },
            ["second"] = (surface, t) =>
            {
                if (ticks != t.Frame.Tick || t.Seconds != t.Frame.Index / 30d) throw new Exception("Frozen frame");
                surface.Clear(new(0, 41, (byte)(ticks % 255)), .75f);
                b++;
            }
        };
        FilmShot[] shots = [new("first", 0, 9.3004), new("second", 7.64, format.Duration)];
        var film = new Film(format, shots, scenes, simulation: new(() => ticks = 0, t => {
            if (ticks++ != t.Index) throw new Exception("Skipped tick");
        }));
        Throws<ArgumentException>(() => new Film(format, [new("hourglass", 0, format.Duration)], scenes),
            "Missing scene reported before any rendering");
        Throws<ArgumentException>(() => new Film(format, [new("first", 0, 1), new("second", 2, format.Duration)], scenes),
            "Reject gaps");
        Throws<ArgumentException>(() => new Film(format, [new("first", 0, 2), new("second", 1, 3), new("first", 1.5, format.Duration)], scenes),
            "Reject triple overlap");
        Check(a == 0 && b == 0 && ticks == 0, "Preflight never ran scene code");
        int seen = 0;
        byte[]? middle = null;
        film.Render(0, format.Frames, f =>
        {
            if (seen++ != f.Time.Index || f.Image.Stride != 16 || f.Image.RgbaPixels.Length != 48 ||
                f.Stereo.Length != 3200 || f.PixelFormat != "RGBA8") throw new Exception("Bad frame");
            if (f.Time.Index == 254)
            {
                Thread.Sleep(30);
                middle = f.Image.RgbaPixels.ToArray();
                Check(f.Image.Depth[0] is > .48f and < .52f, "Dissolve carries both depths");
            }
        });
        Check(a == 280 && b == 5059 && seen == 5289 && ticks == 21156, "Slow sink consumes every frame and both shots in overlap");
        Check(film.Preview(254).RgbaPixels.AsSpan().SequenceEqual(middle), "Seek is identical after simulation reset");
        film.Render(253, 3, f =>
        {
            if (f.Time.Index == 254) Check(f.Image.RgbaPixels.SequenceEqual(middle), "Range matches full film");
        });
        try
        {
            film.Render(252, 10, f => { if (f.Time.Index == 255) throw new InvalidDataException("stop"); });
            throw new Exception("Expected sink failure");
        }
        catch (FilmFrameException ex)
        {
            Check(ex.Frame == 255 && ex.InnerException is InvalidDataException, "Report failing source frame and error");
        }
        using var cancel = new CancellationTokenSource();
        Throws<OperationCanceledException>(() => film.Render(0, 2, _ => cancel.Cancel(), cancel.Token), "Cancel between samples");
        Check(film.Preview(254).RgbaPixels.AsSpan().SequenceEqual(middle), "Restart after cancellation");
        Console.WriteLine($"Timeline {seen} frames / {format.Ticks} ticks / {format.AudioFrames} stereo frames, overlap 230..279, seek 254");
    }

    private static void FilmMixerTests()
    {
        var tone = new SoundClip(48000, 1, Enumerable.Repeat(.25f, 800).ToArray());
        var first = new FilmRegion(FilmBus.Music, tone, length: 500, fadeOut: 100);
        var second = new FilmRegion(FilmBus.Music, tone, 400, 100, 600, fadeIn: 100);
        var voice = new FilmRegion(FilmBus.Narration, new SoundClip(24000, 1, [0, 1, 0, 0]), 511, gain: .2f);
        var fx = new FilmRegion(FilmBus.Effects, new SoundClip(48000, 2, [0, 0, .5f, -.5f]), 107, sourceStart: 1);
        var audio = new FilmAudio(first, second, voice, fx);
        float[] samples = new float[2000];
        audio.Mix(0, samples, FilmBus.Music);
        Check(samples.All(v => Math.Abs(v - .25f) < 1e-6f), "Complementary crossfade, no gap or peak");
        Check(audio.Mix(0, samples) == .75f && samples[214] == .75f && samples[215] == -.25f &&
            Math.Abs(samples[1024] - .35f) < 1e-6f && Math.Abs(samples[1026] - .45f) < 1e-6f,
            "Mono resampling and sample-accurate trimmed stereo effect");
        var range = new float[280];
        audio.Mix(391, range);
        Check(samples.AsSpan(782, 280).SequenceEqual(range), "Seek within music fade and speech");
        var replacement = audio.Replace(FilmBus.Music, new FilmRegion(FilmBus.Music, tone, curve: [new(0, 0), new(60, 1), new(600, .2f)]));
        replacement.Mix(0, range, FilmBus.Music);
        Check(range[0] == 0 && range[60] == .125f && range[120] == .25f, "Timed gain ramp");
        var clean = new float[2000];
        audio.Mix(0, samples, FilmBus.Narration | FilmBus.Effects);
        replacement.Mix(0, clean, FilmBus.Narration | FilmBus.Effects);
        Check(samples.SequenceEqual(clean), "Bus replacement preserves narration and effects");
        new FilmAudio(new FilmRegion(FilmBus.Effects, tone, pan: -1)).Mix(0, range);
        Check(Math.Abs(range[0] - MathF.Sqrt(2) * .25f) < 1e-6f && range[1] == 0, "Pan a mono source without moving it");
        Throws<ArgumentOutOfRangeException>(() => new FilmRegion(FilmBus.Music, tone, pan: float.NaN), "Reject invalid pan");
        Throws<ArgumentException>(() => new FilmRegion(FilmBus.Music, tone, curve: [new(0, 1), new(0, 2)]), "Repeated gain point");
        Throws<ArgumentOutOfRangeException>(() => new FilmRegion(FilmBus.Effects, tone, sourceStart: 799, length: 2), "Read past clip");
        Throws<ArgumentException>(() => audio.Replace(FilmBus.Music, voice), "Wrong replacement bus");
        Throws<ArgumentNullException>(() => new FilmRegion(FilmBus.Effects, null!), "Missing sound before render");
        Throws<ArgumentException>(() => new Film(new(4, 4, 120, 1), [new("shot", 0, 1d / 120)],
            new Dictionary<string, FilmDraw> { ["shot"] = (_, _) => { } }, audio), "Trim audio to the film");
        Console.WriteLine("Audio crossfade 400..499, narration 511, stereo effect 107, trim, gain, bus isolation");
    }

    private static void FilmSurfaceTests()
    {
        var surface = new UiOffscreenSurface(96, 96);
        var camera = Camera3D.Perspective(new(0, 0, 96, 96), new(0, 0, 2), Vector3.Zero, near: .1f, far: 10);
        var batch = new MeshBatch();
        int fragments = 0;
        Vector4 Shade(in UiMeshFragment f, in UiMeshInstance instance, in UiMeshView view)
        {
            fragments++;
            return new((float)f.Seconds, f.Depth, f.BaseColor.Z, 1);
        }
        var near = Material3D.Solid(new(20, 40, 255), UiMeshShader.Unlit);
        var far = Material3D.Solid(new(255, 20, 30));
        var mesh = TestQuad();
        batch.Begin(camera, Lighting3D.Daylight);
        batch.Draw(mesh, Matrix4x4.Identity, near);
        batch.Draw(mesh, Matrix4x4.CreateTranslation(0, 0, -.6f), far);
        batch.End(surface, .25, Shade);
        int center = 48 * 96 + 48;
        var color = UiOffscreenSurface.Unpack(surface.Colors[center]);
        Check(fragments > 0 && Math.Abs(color.X - .25f) < .004f && color.Z == 1 &&
            Math.Abs(surface.Depth[center] - color.Y) < .004f && surface.Depth[center] < 1, "Material time, depth and occlusion");
        var filtered = new UiOffscreenSurface(96, 96);
        filtered.ApplyEffects(surface, new(-1, 0, 0, 0));
        Check(filtered.Depth.SequenceEqual(surface.Depth) && filtered.Colors[center] != surface.Colors[center], "Effects retain depth");
        Throws<ArgumentException>(() => surface.Composite(surface, filtered, 0, 0, UiOffscreenSurface.Dissolve), "No in-place feedback");
        // Every vertex uses the second joint at 75%. Translate the rigid quad by that
        // amount over the same existing depth buffer and compare the entire silhouette.
        var expected = new UiOffscreenSurface(96, 96);
        expected.ApplyEffects(surface, new(-1, 0, 0, 0));
        batch.Begin(camera, Lighting3D.Daylight);
        batch.Draw(mesh, Matrix4x4.CreateTranslation(.75f * .1f, 0, 0), near);
        batch.End(expected, 0);
        batch.Begin(camera, Lighting3D.Daylight);
        batch.Draw(TestQuad(true), Matrix4x4.Identity, near, [Matrix4x4.Identity, Matrix4x4.CreateTranslation(.1f, 0, 0)]);
        batch.End(filtered, 0);
        Check(filtered.Colors[center] == new UiColor(20, 40, 255), "Offline skinning");
        Check(expected.RgbaPixels.SequenceEqual(filtered.RgbaPixels), "Skinning matches the weighted displacement");
        filtered.Clear(default);
        var builder = new MeshBuilder();
        builder.Triangle(new(-1, -.5f, 0), new(1, -.5f, 0), new(0, .5f, 2.1f));
        batch.Begin(camera, Lighting3D.Daylight);
        batch.Draw(builder.Build(), Matrix4x4.Identity, near);
        batch.End(filtered, 0);
        Check(filtered.Depth[center] is > 0 and < 1 && !filtered.Depth.Contains(float.NaN), "Near-plane clipping");
        Console.WriteLine("Offscreen mesh, z-order, shader time, post effect, skinning, clipping");
    }

    private static void FilmTextTests(string output, string font)
    {
        Directory.CreateDirectory(output);
        using var linux = OperatingSystem.IsLinux() ? new LinuxPlatformTextBackend() : null;
        IPlatformTextBackend backend = linux == null ? WindowsPlatformTextBackend.Instance : linux;
        FilmAssetTests(output, backend);
        FilmProxyTests(output, font, backend);
        DiagramProjectTests(output, font, backend);
        var f = new FilmFormat(720, 720, 30, 90);
        var style = new FilmCaptionStyle(font, 52, 180, 70);
        FilmCaption cue = new(20, 49, "새벽의 기도\n하루를 시작합니다.", "기도", "(시편 23:2)");
        Throws<FileNotFoundException>(() => new FilmCaptions(f, backend, style with { FontPath = Path.Combine(output, "absent.ttf") }, [cue]),
            "Missing caption font");
        Throws<ArgumentException>(() => new FilmCaptions(f, backend, style, [cue, new(48, 70, "겹침")]), "Overlapping subtitles");
        Throws<InvalidDataException>(() => new FilmCaptions(f, backend, style, [cue with { Text = "기도\u0378" }]), "Missing glyph");
        var track = new FilmCaptions(f, backend, style, [cue, new(49, 75, "따뜻한 아침을 기다리며 첫걸음을 내딛습니다.")]);
        void Scene(UiOffscreenSurface s, FilmSceneTime t) => s.Clear(new(35, 61, 90));
        var film = new Film(f, [new("a", 0, 2), new("b", 1, 3)], new Dictionary<string, FilmDraw> { ["a"] = Scene, ["b"] = Scene }, captions: track);
        var still = film.Preview(29);
        Check(film.Preview(45).RgbaPixels.SequenceEqual(still.RgbaPixels), "Draw captions exactly once over both shots");
        Check(film.Preview(19).RgbaPixels.SequenceEqual(film.Preview(75).RgbaPixels), "Exclusive last frame, no ghosting");
        film.SavePng(Path.Combine(output, "overlap.png"), 45);
        film.SavePng(Path.Combine(output, "wrapped.png"), 52);
        var path = Path.Combine(output, "range.srt");
        track.SaveSrt(path, 30, 25);
        string srt = File.ReadAllText(path);
        Check(srt.Contains("00:00:00,000 --> 00:00:00,633") && srt.Contains("00:00:00,633 --> 00:00:00,833") &&
            srt.Contains("새벽의 기도\r\n하루를 시작합니다.\r\n(시편 23:2)"), "Rebased and clipped Korean SubRip");
        Console.WriteLine($"Korean captions, overlap, wrap, PNG, SRT -> {output}");
    }
}
