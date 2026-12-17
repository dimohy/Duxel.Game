using Duxel.App;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;

internal static partial class Program
{
    private static void FilmProxyTests(string output, string font, IPlatformTextBackend backend)
    {
        var root = Directory.CreateDirectory(Path.Join(output, "proxy")).FullName;
        string pool = Directory.CreateDirectory(Path.Join(root, "store")).FullName;
        string Plate(string name, int width, int height)
        {
            string folder = Directory.CreateDirectory(Path.Join(root, name)).FullName;
            var frame = new UiOffscreenSurface(width, height);
            for (int i = 0; i < 2; i++)
            {
                frame.Clear(i == 0 ? new(0,0,0) : new(30, 75, 120));
                DuxelFrameCapture.SavePng(Path.Join(folder, $"00000{i + 1}.png"), frame.View.Snapshot());
            }
            var anchors = new Dictionary<string, FilmPanelKey[]>
            {
                ["dial"] = [new(1, [width/4, 4, width*3/4, 4, width*3/4, height/2, width/4, height/2])]
            };
            byte[] data = FilmPlate.Describe(folder, new(width,height,30,2), default, anchors);
            string descriptor = name + ".plate.json";
            File.WriteAllBytes(Path.Join(root, descriptor), data);
            Directory.Move(folder, Path.Join(pool, FilmPlate.Key(data)));
            return descriptor;
        }

        var strict = new FilmProject(root, backend, pool);
        var lenient = new FilmProject(root, backend, pool) { AllowProxyPlates = true };
        File.Copy(font, Path.Join(root, "font.ttf"));
        var panel = new FilmPanel(100, 56, null,
            new([new FilmFigure(FilmFigureKind.Bar, 0, 0, "#ffd944") { Width = 94, Height = 51 }])) { Anchor = "dial" };
        var shot = new FilmScene("dial", 0, 1)
        {
            FirstImage = 1, Plate = Plate("low", 96, 64), Panels = [panel]
        };
        var film = new FilmDocument(240,160,30,1,[shot])
        {
            Font = "font.ttf", FontSize = 24, CenterY = 117, Captions = [new(0, 1, "막배와 우산", "우산")]
        };
        Throws<InvalidDataException>(() => strict.Create(film), "Lower resolution requires opt-in");
        Throws<InvalidDataException>(() => lenient.Create(film with { Width = 242 }), "No stretching in draft previews");
        Throws<InvalidDataException>(() => lenient.Create(film with { FrameRate = 24 }), "Do not retime a proxy");
        Throws<InvalidDataException>(() => lenient.Create(film with { Width = 48, Height = 32 }), "Reject a larger plate");
        var draft = lenient.Create(film);
        var image = draft.Preview(0);
        Check(draft.UsesProxyPlates && image.Width == 240 && image.Height == 160,
            "Proxy reports the actual destination size");
        var original = shot with { Plate = Plate("full",240,160) };
        byte[] descriptor = File.ReadAllBytes(Path.Join(root, original.Plate!));
        var format = FilmPlate.ReadFormat(descriptor);
        var background = new UiColor(33, 44, 55);
        var probe = FilmPlate.Probe(pool, descriptor, 1, 1, background).Single();
        string actual = Path.Join(pool, FilmPlate.Key(descriptor), "000002.png");
        static string Digest(ReadOnlySpan<byte> data) =>
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));
        var ungraded = strict.Create(film with { Scenes = [original with { Panels = [] }], Captions = [] });
        Check(probe.Index == 1 && probe.PngSha256 == Digest(File.ReadAllBytes(actual)).ToLowerInvariant() &&
            probe.RgbaSha256 == Digest(ungraded.Preview(0).RgbaPixels),
            "Plate inspection checks the PNG and hashes normal ungraded playback pixels");
        Throws<ArgumentOutOfRangeException>(() => FilmPlate.Probe(pool, descriptor, 0, 0, background),
            "Do not approve an empty probe");
        Throws<ArgumentOutOfRangeException>(() => FilmPlate.Probe(pool, descriptor, int.MaxValue, 2, background),
            "Reject overflow in source probes");
        Throws<OperationCanceledException>(() => FilmPlate.Probe(pool, descriptor, 0, 1, background, new(true)),
            "Cancel a plate probe before decoding");
        var alphaDir = Directory.CreateDirectory(Path.Join(root, "half")).FullName;
        var alpha = new UiOffscreenSurface(2, 2);
        alpha.Clear(new UiColor(211, 68, 81, 128));
        DuxelFrameCapture.SavePng(Path.Join(alphaDir, "000001.png"), alpha.View.Snapshot());
        var half = FilmPlate.Describe(alphaDir, new(2, 2, 30, 1));
        Directory.Move(alphaDir, Path.Join(pool, FilmPlate.Key(half)));
        var composite = FilmPlate.Probe(pool, half, 0, 1, background).Single();
        Check(composite.RgbaSha256 == Digest([122,56,68,255, 122,56,68,255, 122,56,68,255, 122,56,68,255]),
            "A transparent source is checked over the selected shot's background");
        var targetFormat = new FilmFormat(240, 160, 30, 8);
        FilmPlate.ValidateShot(original, format, targetFormat);
        Check(format.Frames == 2 && format.Width == 240 && format.Height == 160,
            "Allow the last plate frame even when the film is longer");
        Throws<InvalidDataException>(() => FilmPlate.ValidateShot(original with { FirstImage = int.MaxValue }, format, targetFormat),
            "An excessive plate offset cannot wrap");
        Throws<InvalidDataException>(() => FilmPlate.ValidateShot(original with { FirstImage = -1 }, format, targetFormat),
            "Preflight rejects a negative plate offset");
        Throws<InvalidDataException>(() => FilmPlate.ValidateShot(original with { End = 2 }, format, targetFormat),
            "Count the requested offset in the shot's duration");
        Throws<InvalidDataException>(() => FilmPlate.ValidateShot(original with { End = 2 }, format, new(240, 160, 30, 1)),
            "Do not extend a shot beyond the film");
        Throws<InvalidDataException>(() => lenient.Create(film with { Scenes = [shot with { FirstImage = 2 }] }),
            "Proxy playback uses the same range check as export");
        // Use a final-sized explicit key. It must agree with the scaled plate anchor at FirstImage=1.
        var placed = panel with { Anchor = null, Keys = [new(0,[60,10,180,10,180,80,60,80])] };
        var reference = film with { Scenes = [original with { Panels = [placed] }] };
        var final = lenient.Create(reference);
        Check(!final.UsesProxyPlates && image.RgbaPixels.SequenceEqual(final.Preview(0).RgbaPixels),
            "Proxy and final must agree on Korean type, colors, first-image offset and panel position");
        var manual = lenient.Create(film with { Scenes = [shot with { Panels = [placed] }] });
        Check(image.RgbaPixels.SequenceEqual(manual.Preview(0).RgbaPixels),
            "Do not rescale explicit display coordinates twice");
        var plain = lenient.Create(film with { Scenes = [shot with { Panels = [] }] });
        Check(!image.RgbaPixels.SequenceEqual(plain.Preview(0).RgbaPixels),
            "The anchored display must actually be visible");
        var bare = lenient.Create(film with { Captions = [] });
        Check(!image.RgbaPixels.SequenceEqual(bare.Preview(0).RgbaPixels), "Korean captions are visible");
        var target = Path.Join(root, "exports");
        Throws<InvalidOperationException>(() => draft.Render(0, 1, _ => { }), "No sink render using proxy plates");
        Throws<InvalidOperationException>(() => FilmExport.Run(draft, new(FilmAction.Render), target),
            "Reject draft movie export before opening an encoder");
        Throws<ArgumentException>(() => FilmExport.Run(final, new(FilmAction.Render) { AllowProxyPlates = true }, target),
            "Movie requests cannot opt in to proxies");
        Throws<InvalidOperationException>(() => FilmExport.Run(draft, new(FilmAction.Preview), target),
            "A request cannot accidentally publish a draft as a full-quality poster");
        Check(!Directory.Exists(target), "Rejected requests must not create an output directory");
        var receipt = FilmExport.Run(draft, new(FilmAction.Preview) { AllowProxyPlates = true }, target);
        Check(receipt.UsesProxyPlates && File.Exists(Path.Join(target, "frame.png")) && !File.Exists(Path.Join(target,"movie.mp4")),
            "A draft is explicitly marked and can produce a preview PNG only");
        string entry = Path.Join(pool, FilmPlate.Key(File.ReadAllBytes(Path.Join(root, shot.Plate!))), "000002.png");
        File.WriteAllBytes(entry, [1,2,3]);
        try
        {
            draft.Preview(0);
            throw new InvalidOperationException("Preview accepted a modified plate.");
        }
        catch (FilmFrameException e) when (e.InnerException is InvalidDataException cause)
        {
            Check(cause.Message.Contains("000002.png", StringComparison.Ordinal),
                "A proxy must still match the stored frame hash and report the changed input");
        }
    }
}
