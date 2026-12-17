using System.Numerics;
using System.Text.Json;
using Duxel.App;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;

internal static partial class Program
{
    private static void FilmDiagramTests()
    {
        var hand = new FilmFigure(FilmFigureKind.Line, 10, 14, "#ffffff")
        {
            Width = 30, Stroke = 3, Reveal = 0, Rotation = -90,
            Samples = new() { Reveal = [.1f, .3f, .8f, 1], Ease = FilmEasing.Linear }
        };
        var clock = new FilmScene("Clock", 0, 5) { Diagram = new([hand]) };
        var answer = new FilmScene("Answer", 5, 10) { Parameters = JsonSerializer.SerializeToElement(new { hour = 4 }) };
        var authored = new FilmDocument(128, 80, 30, 10, [clock, answer])
        {
            Captions = [new(1, 8, "새벽 4시\n누가 깼을까?") { FadeInCurve = FilmCaptionCurve.EaseOutCubic }],
            Audio = [new(FilmBus.Music, "theme.wav", Gain: 0)],
            Bloom = new(.4f, 5, .22f), Encoding = new() { Quality = 94 }
        };
        string text = FilmProject.Serialize(authored);
        var copy = FilmProject.Parse(text);
        Check(copy.Scenes[0].Parameters.ValueKind == JsonValueKind.Undefined &&
            copy.Scenes[1].Parameters.GetProperty("hour").GetInt32() == 4 &&
            copy.Scenes[0].Diagram!.Figures[0] is { Reveal: 0, Rotation: -90, Samples: { Ease: FilmEasing.Linear, Reveal: [.1f, .3f, .8f, 1] } } &&
            copy.Captions[0] == authored.Captions[0] && copy.Audio[0].Gain == 0 &&
            copy.Bloom?.Strength == .22f && copy.Encoding?.Quality == 94, "Reopen a C# timeline with and without custom parameters");
        Check(text.Contains("새벽 4시") && !text.Contains('\n') && FilmProject.Serialize(copy) == text,
            "Compact Studio JSON preserves Korean strings, inline newlines and named enums");
        Throws<ArgumentException>(() => FilmProject.Serialize(authored with { FontSize = float.NaN }),
            "Reject non-finite authored parameters");
        var view = new UiOffscreenSurface(128, 80);
        var g = new FilmCanvas(view);
        var ink = new UiColor(252, 189, 103);
        int Painted() => view.Colors.ToArray().Count(p => p.Rgba != 0);
        g.Arc(new(64, 40), 24, 0, 0, 5, ink);
        g.Bar(new(60, 32), 5, ink, ink, 0);
        g.Arrow(new(7, 7), new(7, 7), 5, 11, ink);
        Check(Painted() == 0, "No stray dot at the start of a reveal");
        g.Arc(new(64, 40), 24, 0, -MathF.PI, 4, ink);
        Check(view.Colors[16 * 128 + 64] == ink && view.Colors[64 * 128 + 64].Rgba == 0, "Negative sweep is counterclockwise");
        Throws<ArgumentException>(() => g.Arc(default, 5, 0, 7, 4, ink), "Invalid arc sweep");
        Throws<ArgumentException>(() => g.Bar(new(10, 1), 1, ink, ink), "Bar radius must fit");
        Throws<ArgumentException>(() => g.Arrow(default, Vector2.One, -1, 2, ink), "Negative arrow weight");
        view.Clear(default);
        g.Arrow(new(8, 40), new(113, 40), 2, 32, ink, true);
        int open = Painted();
        view.Clear(default);
        g.Arrow(new(8, 40), new(113, 40), 2, 32, ink);
        Check(open > 100 && open < Painted(), "Filled and open arrowheads are distinct");
        view.Clear(default);
        g.GradientEllipse(new(64, 40), new(38, 38), new(255, 0, 0), new(0, 0, 255));
        Check((byte)view.Colors[7 * 128 + 64].Rgba > 220 && (byte)view.Colors[72 * 128 + 64].Rgba < 30,
            "Ellipse tint varies with local height");
        var path = new FilmPath().RoundedRectangle(new(6,8), new(92,54), new(16,0,0,13));
        view.Clear(default);
        g.Fill(path.Points,ink);
        Check(path.Closed && view.Colors[8*128+6] == default && view.Colors[8*128+91] == ink &&
            view.Colors[53*128+91] == ink && view.Colors[53*128+6] == default, "Independent rounded corners");
        Throws<ArgumentException>(() => path.RoundedRectangle(default,new(20,20),new(11)),
            "Reject overlapping corner arcs");
        var yellow = new UiColor(255,255,0);
        var gradient = new FilmGradient(new(0,new(255,0,0)), new(.5f,yellow), new(1,new(0,0,255)));
        Throws<ArgumentException>(() => new FilmGradient(new(0,ink), new(.5f,ink), new(.5f,ink), new(1,ink)),
            "Disallow unordered color stops");
        Throws<ArgumentException>(() => new FilmGradient(new(0,ink), new(float.NaN,ink), new(1,ink)), "Reject nonfinite stops");
        Throws<ArgumentOutOfRangeException>(() => gradient.Sample(float.NaN), "Reject a nonfinite ramp parameter");
        view.Clear(default);
        g.Transform = Matrix3x2.CreateTranslation(4, 0);
        g.Fill([new(0,0),new(101,0),new(101,40),new(0,40)], new(.5f,0), new(100.5f,0), gradient);
        Check(view.Colors[54] == yellow && view.Colors[4] == new UiColor(255,0,0) &&
            view.Colors[104] == new UiColor(0,0,255), "A translated gradient passes through all key colors");
        g.Transform = Matrix3x2.Identity;
        view.Clear(default);
        g.RadialGradient(new(50.5f,40.5f), new(40,20), gradient);
        Check(view.Colors[40*128+50] == new UiColor(255,0,0) && view.Colors[40*128+70] == yellow &&
            view.Colors[50*128+50] == yellow && view.Colors[65*128+50] == default, "Elliptical radial gradient and edge");
        var format = new FilmFormat(128, 80, 30, 11);
        var shade = new FilmShade(format, ink, [new(0, 0), new(.5f, .3f), new(1, 1)]);
        view.Clear(default);
        shade.Draw(view);
        Check(view.Colors[0].Rgba >> 24 < 4 && view.Colors[^1].Rgba >> 24 > 248, "Shade follows normalized stops");
        var margins = new FilmShade(format, ink, [new(0, 1), new(1, 1)], new(.1f, .3f, .7f, .9f));
        view.Clear(default);
        margins.Draw(view);
        Check(view.Colors[0] == ink && view.Colors[^1] == ink && view.Colors[40*128].Rgba == 0
            && view.Colors[16*128].Rgba >> 24 is > 110 and < 128 &&
            view.Colors[63*128] == view.Colors[16*128], "Restore the artwork and feather both margins");
        Throws<ArgumentException>(() => new FilmShade(format, ink, [new(0,1), new(1,1)],
            new(.1f,.6f,.4f,.9f)), "Reject reversed clear interval");
        Throws<ArgumentException>(() => new FilmShade(format, ink, [new(0, 0), new(0, .5f), new(1, 1)]), "No duplicate stops");
        Throws<ArgumentException>(() => shade.Draw(new(127, 80)), "Shade dimensions match");
        Throws<ArgumentOutOfRangeException>(() => new FilmParticleCloud(30001, 0), "Individual particle budget");
        g.Transform = Matrix3x2.CreateTranslation(64, 40);
        UiColor[] Cloud(int seed, float collapse)
        {
            view.Clear(default);
            new FilmParticleCloud(1197, seed).Draw(g, .71, 51, collapse, ink, new(78, 186, 206));
            return view.Colors.ToArray();
        }
        var c = Cloud(4, .6f);
        Check(c.Count(p => p.Rgba != 0) > 100 && c.Distinct().Count() > 100 &&
            c.SequenceEqual(Cloud(4, .6f)) && !c.SequenceEqual(Cloud(5, .6f)) && !c.SequenceEqual(Cloud(4, .2f)),
            "A seeded cluster reproduces its highlights, occlusion and depth");
        FilmProjectionTests();
    }

    private static void FilmProjectionTests()
    {
        var src = new UiOffscreenSurface(12, 12);
        var dst = new UiOffscreenSurface(46, 42);
        var red = new UiColor(230, 0, 0);
        var blue = new UiColor(0, 8, 255);
        for (int i = 0; i < src.Colors.Length; ++i)
            src.Colors[i] = i % 12 < 6 ? red : blue;
        FilmQuad flat = new(new(2, 2), new(14, 2), new(14, 14), new(2, 14));
        flat.Draw(src, dst);
        bool same = true;
        for (int y = 0; y < 12; ++y)
            same &= src.Colors.Slice(y * 12, 12).SequenceEqual(dst.Colors.Slice((y + 2) * 46 + 2, 12));
        Check(same && dst.Colors[0].Rgba == 0, "Unit-scale display preserves source pixels and stays inside");
        // The right edge is twice as tall. The projected halfway line is x = 14, not x = 19.
        FilmQuad tilted = new(new(4, 11), new(34, 2), new(34, 38), new(4, 29));
        dst.Clear(default);
        tilted.Draw(src, dst);
        Check(dst.Colors[20 * 46 + 11] == red && dst.Colors[20 * 46 + 17] == blue &&
            dst.Colors[32 * 46 + 7].Rgba == 0, "Display follows the plane without a triangular seam");
        src.Clear(default);
        for (int i = 0; i < 12; ++i) src.Colors[i * 12 + 5] = red;
        tilted.Draw(src, dst = new(46, 42));
        Check(dst.Colors.ToArray().Any(p => p.Rgba >> 24 is > 0 and < 245 && (byte)p.Rgba == 230),
            "Thin display labels retain their color through transparent neighbors");
        FilmQuad flipped = new(flat.C, flat.D, flat.A, flat.B);
        Check(!flat.CanInterpolateTo(flipped) && flat.CanInterpolateTo(tilted), "Convex endpoints can collapse between keys");
        Throws<ArgumentException>(() => flat.Draw(src, src), "Do not sample the render target");
        Throws<ArgumentException>(() => (flat with { B = flat.D }).Draw(src, dst), "Reject a folded quadrilateral");
        Throws<ArgumentException>(() => (flat with { A = new(float.NaN, 0) }).Draw(src, dst), "Reject non-finite corners");
    }

    private static void DiagramProjectTests(string output, string font, IPlatformTextBackend text)
    {
        var p = new FilmProject(output, text);
        var moving = new FilmTextRun(text, font, "한글 S극", 39, .16f);
        var canvas = new UiOffscreenSurface(220,90);
        var center = new Vector2(110,60);
        byte[] DrawAt(Vector2 baseline)
        {
            canvas.Clear(default);
            moving.Draw(canvas,baseline,new UiColor(255,255,255));
            return canvas.RgbaPixels.ToArray().Where((_,i) => i%4==3).ToArray();
        }
        byte[] same = DrawAt(center), phase = DrawAt(center + new Vector2(.5f,.5f));
        int area = same.Sum(x => (int)x);
        Check(area>10000 && !same.SequenceEqual(phase) && Math.Abs(phase.Sum(x => (int)x)-area) < area*.002,
            "Changing the subpixel phase moves the glyph without changing its weight");
        Check(DrawAt(center).SequenceEqual(same) && DrawAt(center+Vector2.UnitX).Skip(1).SequenceEqual(same.SkipLast(1)),
            "Text is stable on reverse seek and moves rigidly by a whole pixel");
        // A caption replacing a tracked label on a cut must not jump by a fraction of a pixel.
        var fixedLine = new FilmCaptions(new FilmFormat(220,90,30,12), text,
            new FilmCaptionStyle(font,39,60,0) { CenterX = 110, BaselineSpacing = 48, Stroke = .16f,
                ShadowRadius = 0, ShadowBlur = 0, Color = new(255,255,255) }, [new(0,12,"한글 S극")]);
        canvas.Clear(default);
        fixedLine.Draw(canvas,0);
        var registered = canvas.RgbaPixels.ToArray().Where((_,i)=>i%4==3).ToArray();
        Check(registered.Zip(same,(a,b)=>Math.Abs(a-b)).Sum() <= area*.0005,
            "Caption and moving label agree at the same advance center and baseline");
        var lightInk = new FilmTextRun(text,font,"한글 S극",39,.16f) { CorrectSrgb = true };
        canvas.Clear(default);
        lightInk.Draw(canvas,center,new UiColor(255,255,255));
        var adjusted = canvas.RgbaPixels.ToArray().Where((_,i) => i%4==3).ToArray();
        var calibrated = UiTextCoverage.CreateSrgbBlendTable(255,0);
        Check(adjusted.Sum(x=>(int)x)>area && adjusted.SequenceEqual(same.Select(x=>calibrated[x])),
            "Bright antialiased letters use the display transfer only when requested");
        canvas.Clear(default);
        lightInk.Draw(canvas,center,new UiColor(0,0,0));
        var reversed = UiTextCoverage.CreateSrgbBlendTable(0,255);
        Check(canvas.RgbaPixels.ToArray().Where((_,i)=>i%4==3).SequenceEqual(same.Select(x=>reversed[x])),
            "Reuse the shape with a different ink and its own transfer");
        int clipped = DrawAt(new(0,50)).Sum(x=>(int)x);
        Check(clipped > 0 && clipped < area &&
            !DrawAt(new(-400,50)).Any(x=>x!=0), "Moving type clips safely at the edge");
        Throws<ArgumentException>(() => new FilmTextRun(text,font,"two\nlines",40), "Only single-line labels");
        Throws<InvalidDataException>(() => new FilmTextRun(text,font,"\u0378",40), "Reject unavailable moving glyphs");
        Throws<ArgumentOutOfRangeException>(() => DrawAt(new(float.NaN,0)), "Reject nonfinite labels");
        var title = Path.Join(output, "diagram-test-font.ttf");
        if (!File.Exists(title)) File.Copy(font, title);
        FilmFigure bar = new(FilmFigureKind.Bar, 24, 40, "#f74c19")
        {
            Width = 22, Height = 16, Radius = 5,
            Keys = [new(2) { X = 72, Ease = FilmEasing.Linear }, new(5) { Y = 60, Scale = .5f, Ease = FilmEasing.Hold }]
        };
        FilmScene a = new("Opening", 0, 3) { Diagram = new([]) };
        FilmScene b = new("Display", 3, 12) { Diagram = new([bar]), Background = "#000000" };
        var doc = new FilmDocument(180, 144, 30, 12, [a, b]) { Font = Path.GetFileName(title) };
        Film Make(FilmScene shot) => p.Create(doc with { Scenes = [a, shot] });
        var f = Make(b);
        byte Red(int frame, int x, int y) => f.Preview(frame).RgbaPixels[(y * 180 + x) * 4];
        Check(Red(3, 24, 40) == 247 && Red(4, 48, 40) == 247 && Red(7, 72, 40) == 247 &&
            Red(8, 72, 60) == 247 && Red(8, 72, 40) == 0, "Scene-local linear, held and inherited poses");
        Film MakeTrack(FilmFigure figure) => Make(b with { Diagram = new([figure]) });
        FilmFigure sampled = bar with { Keys = [], Samples = new() { X = [30, 48, 90], Scale = [.8f, .6f, .4f] } };
        foreach (var frames in new[] { new[] { 1, 2, 3 }, new[] { 1, 3, 6 } })
        {
            var columns = MakeTrack(sampled with { Samples = sampled.Samples with { Frames = frames[2] == 3 ? null : frames } });
            var keys = MakeTrack(bar with { Keys = frames.Select((frame, i) =>
                new FilmKey(frame) { X = sampled.Samples.X![i], Scale = sampled.Samples.Scale![i] }).ToArray() });
            Check(Enumerable.Range(3, 9).Reverse().All(index => columns.Preview(index).RgbaPixels
                .SequenceEqual(keys.Preview(index).RgbaPixels)), "Sampled columns match the same keys including interpolated frames");
        }
        foreach (var bad in new FilmSamples[] {
            new(), new() { X = [1], Y = [2, 3] }, new() { X = [1], Frames = [2, 3] }, new() { X = [1], Frames = [0] },
            new() { X = [1, 2], Frames = [4, 4] }, new() { Scale = [-1] }, new() { Reveal = [1.01f] },
            new() { Opacity = [float.NaN] }, new() { X = new float[8193] }, new() { Y = [0], Frames = [9] }
        })
            Throws<InvalidDataException>(() => MakeTrack(sampled with { Samples = bad }), "Reject invalid figure samples");
        Throws<InvalidDataException>(() => MakeTrack(bar with { Samples = sampled.Samples }), "Reject keys mixed with columns");
        FilmFigure cloud = new(FilmFigureKind.Cloud, 90, 72, "#ae8964") { Radius = 83, Count = 500, Seed = 197 };
        var sky = new FilmSky("#03101e", "#114ba7");
        var skyScene = b with { Diagram = new([cloud, bar]) { Sky = sky } };
        f = Make(skyScene);
        var end = f.Preview(11).RgbaPixels;
        Check(!end.SequenceEqual(f.Preview(3).RgbaPixels) && end.SequenceEqual(f.Preview(11).RgbaPixels),
            "Star field and particles support non-monotonic seeks");
        void Invalid(FilmFigure bad) => Throws<InvalidDataException>(
            () => Make(b with { Diagram = new([bad]) }), "Reject malformed keys and invalid shape data before export");
        Invalid(bar with { Radius = 10 });
        Invalid(bar with { OpenHead = true });
        Invalid(bar with { Scale = float.NaN });
        Invalid(bar with { Keys = [new(3), new(3)] });
        Invalid(bar with { Keys = [new(2) { Reveal = 1.1f }] });
        Invalid(bar with { Keys = [new(9)] });
        Invalid(cloud with { Count = 30001 });
        Invalid(bar with { Kind = (FilmFigureKind)1234 });
        Throws<InvalidDataException>(() => Make(b with { Diagram = new(Enumerable.Repeat(cloud with { Count = 27000 }, 4).ToArray()) }),
            "Reject excessive total particle budget before allocation");
        Throws<JsonException>(() => FilmProject.Parse("""{"scenes":[{"diagram":{"figures":[{"kind":3}]}}]}"""),
            "Require named figure kinds");
        var key = new FilmPanelKey(1, [10, 22, 130, 10, 140, 118, 10, 120]);
        var turn = new FilmPanelKey(4, [32, 10, 152, 10, 152, 110, 32, 110]);
        var panel = new FilmPanel(120, 100, [key, turn], new([bar]))
        {
            End = 8, Labels = [new FilmLabelTrack(30, 18, [new(1, 5, "기록")]) { ShadowOpacity = 0 }]
        };
        var watch = b with { Diagram = null, Panels = [panel] };
        var display = Make(watch);
        var black = display.Preview(3).RgbaPixels;
        var start = display.Preview(4).RgbaPixels;
        var face = display.Preview(7).RgbaPixels;
        Check(black.SequenceEqual(display.Preview(11).RgbaPixels) && !start.SequenceEqual(black) &&
            !start.SequenceEqual(face) && start.SequenceEqual(display.Preview(4).RgbaPixels),
            "Display is visible on its first relative frame, follows the shot and leaves no ghost");
        var noText = Make(watch with { Panels = [panel with { Labels = [] }] });
        Check(!face.SequenceEqual(noText.Preview(7).RgbaPixels) &&
              display.Preview(8).RgbaPixels.SequenceEqual(noText.Preview(8).RgbaPixels),
              "Project labels until their exclusive end");
        Throws<InvalidDataException>(() => Make(skyScene with { Panels = [panel] }), "An opaque sky cannot cover an existing display");
        void BadPanel(FilmPanel other) => Throws<InvalidDataException>(
            () => Make(watch with { Panels = [other] }), "Reject invalid display geometry and keys");
        BadPanel(panel with { Keys = [turn, key] });
        BadPanel(panel with { Keys = [key with { Corners = [1, 2] }] });
        BadPanel(panel with { Keys = [key with { Opacity = -1 }] });
        BadPanel(panel with { Width = int.MaxValue });
        BadPanel(panel with { Keys = [turn, new(7, [152, 110, 32, 110, 32, 10, 152, 10])] });
        var header = new FilmLabelTrack(55, 21, [new(0, 11, "기록계")]) { CenterX = 70, ShadowOpacity = 0, FocusOpacity = 0 };
        var baseDoc = doc with
        {
            Scenes = [new("Only", 0, 12) { Background = "#000000", Diagram = new([]) }],
            FontSize = 15, CenterY = 115,
            Captions = [new(1, 4, "샘플") { Focus = true, FontSize = 21, OffsetY = -2, BaselineSpacing = 30 }],
            Labels = [header]
        };
        var titleFilm = p.Create(baseDoc);
        byte[] row = titleFilm.Preview(0).RgbaPixels;
        var loose = p.Create(baseDoc with { Labels = [header with { LetterSpacing = 5 }] });
        int[] Ink(byte[] bytes) => Enumerable.Range(0, 180).Where(x => Enumerable.Range(0, 81)
            .Any(y => bytes[(y * 180 + x) * 4] > 70)).ToArray();
        var normal = Ink(row);
        var spaced = Ink(loose.Preview(0).RgbaPixels);
        Check(normal.Length > 0 && Math.Abs(normal[^1] + normal[0] - 140) <= 5 &&
            spaced[^1] - spaced[0] >= normal[^1] - normal[0] + 8, "The raster follows the label anchor and letter spacing");
        Check(Ink(titleFilm.Preview(1).RgbaPixels).Length == 0 && titleFilm.Preview(4).RgbaPixels.SequenceEqual(row),
            "Focus opacity is local to the highlighted cue");
        Film Enter(FilmCaption c) => p.Create(baseDoc with { Captions = [], Labels = [header with { Cues = [c] }] });
        var entry = header.Cues[0] with
        {
            FadeInFrames = 5, InitialOpacity = .65f, RisePixels = 16, FadeInCurve = FilmCaptionCurve.EaseOutCubic
        };
        var intro = Enter(entry);
        int Top(byte[] data) => Enumerable.Range(0,100).First(y => Enumerable.Range(0,180)
            .Any(x=>data[(180*y+x)*4] > 75));
        int Peak(byte[] data) => data.Where((_,j) => j%4 == 0).Max();
        var at0 = intro.Preview(0).RgbaPixels;
        var at2 = intro.Preview(2).RgbaPixels;
        Check(Peak(at0) is >=162 and <=167 && Top(at0) == Top(row) + 16 &&
            Peak(at2) > 235 && Top(at2) == Top(row) + 2 && intro.Preview(4).RgbaPixels.SequenceEqual(row),
            "Cubic title arrival includes exact endpoints and a separate starting opacity");
        Throws<ArgumentException>(() => Enter(entry with { InitialOpacity = float.NaN }), "Reject NaN title alpha");
        Throws<ArgumentException>(() => Enter(entry with { FadeInFrames = 1, RisePixels = 0 }), "Two endpoints need two frames");
        Throws<ArgumentException>(() => Enter(entry with { FadeInCurve = (FilmCaptionCurve)77 }), "Reject unknown easing");
    }
}
