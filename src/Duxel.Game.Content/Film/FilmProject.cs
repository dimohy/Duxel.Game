using System.Text.Json;
using System.Text.Json.Serialization;
using Duxel.Core;

namespace Duxel.Game.Content;

/// <summary>An author can register their own C# renderers, or supply an existing complete film.</summary>
public interface IFilmScript
{
    Film Create(FilmProject project);
}

/// <summary>Paths are relative to the asset directory. Start and End are absolute frame boundaries.</summary>
public sealed record FilmScene(string Name, int Start, int End)
{
    /// <summary>Rebuild settings for the Studio Bake command. Playback never executes the builder.</summary>
    public FilmBlenderSource? Blender { get; init; }
    /// <summary>Shade this shot before transitions. The document shade runs after transitions and grading.</summary>
    public FilmShading? Shade { get; init; }
    public string? Model { get; init; }
    public string? Sequence { get; init; }
    /// <summary>Relative descriptor path for an external bake. FirstImage is a zero-based offset for a plate.</summary>
    public string? Plate { get; init; }
    public int FirstImage { get; init; }
    public int Clip { get; init; }
    public bool Loop { get; init; }
    public bool ShowSkeleton { get; init; }
    public int? Camera { get; init; }
    public FilmCamera? View { get; init; }
    public string Background { get; init; } = "#10182b";
    public float[] Sun { get; init; } = [-.4f, .7f, .57f];
    public float Intensity { get; init; } = .75f;
    public float Ambient { get; init; } = .46f;
    public float Shadows { get; init; }
    public FilmLightRig? Lighting { get; init; }
    /// <summary>Samples per axis for the model pass. Resolve to the project size in linear light.</summary>
    public int Supersample { get; init; } = 1;
    public bool Watercolor { get; init; }
    public FilmDiagram? Diagram { get; init; }
    public FilmPanel[] Panels { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement Parameters { get; init; }

    public T Settings<T>() where T : class => Parameters.ValueKind == JsonValueKind.Object
        ? Parameters.Deserialize<T>(FilmProject.Json) ?? throw new InvalidDataException($"Missing settings on '{Name}'.")
        : throw new InvalidDataException($"Expected parameters on '{Name}'.");
}

public sealed record FilmBlenderSource(string Input, int? First = null, int? Last = null, int Step = 1,
    string? Camera = null, bool BakeColors = false, int TextureSize = 0, string? RenderQuality = null,
    bool Denoise = false);

public sealed record FilmCamera(float[] Eye, float[] Target, float FovDegrees = 45, float Near = .01f, float Far = 1000);

public sealed record FilmSound(FilmBus Bus, string Path, long Start = 0, int SourceStart = 0, long? Length = null,
    float Gain = 1, long FadeIn = 0, long FadeOut = 0, FilmGain[]? Curve = null, float Pan = 0)
{
    /// <summary>Instead of an inline curve, read a generated gain envelope relative to Film/Assets.</summary>
    public string? CurvePath { get; init; }
}

/// <summary>A reusable gain envelope. FilmRegion validates offsets against each actual source clip.</summary>
public sealed record FilmEnvelope(FilmGain[]? Points = null, int? Step = null, float?[]? Levels = null)
{
    /// <summary>On a fixed grid, null leaves a gap for linear interpolation. It never means silence.</summary>
    public static FilmGain[] Parse(ReadOnlySpan<byte> data)
    {
        var envelope = JsonSerializer.Deserialize<FilmEnvelope>(data, FilmProject.Json);
        if (envelope is { Points: { Length: > 0 } points, Step: null, Levels: null })
            return points;
        if (envelope is { Points: null, Step: > 0, Levels: { Length: > 0 } samples })
        {
            long step = envelope.Step.Value;
            int count = samples.Count(static v => v.HasValue);
            if (count > 0)
            {
                var result = new FilmGain[count];
                for (int i = 0, at = 0; i < samples.Length; i++)
                    if (samples[i] is float level) result[at++] = new FilmGain(i * step, level);
                return result;
            }
        }
        throw new InvalidDataException("Supply points or a positive sample step and levels with at least one value.");
    }
}

/// <summary>A separately timed typography layer. Labels do not leak into spoken subtitles.</summary>
public sealed record FilmLabelTrack(int CenterY, float FontSize, FilmCaption[] Cues)
{
    public int? CenterX { get; init; }
    public float LetterSpacing { get; init; }
    public float FocusOpacity { get; init; } = 1;
    public float ShadowOpacity { get; init; } = 205 / 255f;
    public float Stroke { get; init; } = .18f;
    public string? Font { get; init; }
    public string Color { get; init; } = "#FFFDF3";
    public string Accent { get; init; } = "#85F5D7";
    public int? BaselineSpacing { get; init; }
    public int? SideMargin { get; init; }
}

public sealed record FilmDocument(int Width, int Height, int FrameRate, int Frames, FilmScene[] Scenes)
{
    public int TickRate { get; init; } = 120;
    public bool Watercolor { get; init; }
    public FilmOilPaint? OilPaint { get; init; }
    public UiBloom? Bloom { get; init; }
    public FilmShading? Shade { get; init; }
    public FilmLabelTrack[] Labels { get; init; } = [];
    public string? FocusColor { get; init; }
    public string? FocusAccent { get; init; }
    public float CaptionStroke { get; init; } = .18f;
    public float CaptionLetterSpacing { get; init; }
    public int? CaptionSideMargin { get; init; }
    public string? CaptionColor { get; init; }
    public string? CaptionAccent { get; init; }
    public string? Font { get; init; }
    public int? CenterY { get; init; }
    public float? FontSize { get; init; }
    public int? BaselineSpacing { get; init; }
    public FilmCaption[] Captions { get; init; } = [];
    public FilmSound[] Audio { get; init; } = [];
    public FilmMp4Options? Encoding { get; init; }
}

/// <summary>Strict JSON timeline, reusable text backend and named assets for a local film project.</summary>
public sealed class FilmProject
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.Strict,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        Converters = { new JsonStringEnumConverter<FilmBus>(allowIntegerValues: false),
            new JsonStringEnumConverter<FilmCaptionCurve>(allowIntegerValues: false),
            new JsonStringEnumConverter<FilmFigureKind>(allowIntegerValues: false),
            new JsonStringEnumConverter<FilmGlobeStyle>(allowIntegerValues: false),
            new JsonStringEnumConverter<FilmEasing>(allowIntegerValues: false) }
    };

    public string Assets { get; }
    public IPlatformTextBackend Text { get; }

    public string? PlateRoot { get; }
    /// <summary>Accept smaller plates of the same aspect ratio for still previews only.
    /// Matching full-size plates keep the normal render path.</summary>
    public bool AllowProxyPlates { get; init; }

    public FilmProject(string assets, IPlatformTextBackend text) : this(assets, text, null) { }

    public FilmProject(string assets, IPlatformTextBackend text, string? plateRoot)
    {
        PlateRoot = plateRoot == null ? null : Path.GetFullPath(plateRoot);
        Text = text ?? throw new ArgumentNullException(nameof(text));
        Assets = Path.GetFullPath(assets);
        if (!Directory.Exists(Assets)) throw new DirectoryNotFoundException(Assets);
    }

    public string Asset(string relative)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relative);
        string path = Assets;
        foreach (string part in relative.Split('/'))
        {
            if (part is "" or "." or ".." || part.Contains('\\') || part.Contains(':') || part.Trim() != part ||
                part.EndsWith('.') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidDataException($"Expected a relative asset path: '{relative}'.");
            path = Path.Join(path, part);
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException($"Asset links are not supported: '{relative}'.");
        }
        if (!File.Exists(path)) throw new FileNotFoundException("Missing film asset.", relative);
        return path;
    }

    /// <summary>Resolve a film model and its dependencies inside the project. Convert linear tints to display RGB.</summary>
    public GltfModel ReadModel(string name)
    {
        using var stream = File.OpenRead(Asset(name));
        string prefix = name[..(name.LastIndexOf('/') + 1)];
        return GltfModel.Read(stream, uri => File.ReadAllBytes(Asset(prefix + Uri.UnescapeDataString(uri))),
            displayColors: true);
    }

    public FilmDocument Read(string name = "film.json") => Parse(File.ReadAllText(Asset(name)));

    public static FilmDocument Parse(string json) =>
        JsonSerializer.Deserialize<FilmDocument>(json, Json)
        ?? throw new InvalidDataException("Supply a film document.");

    // A zero pose is meaningful (e.g. reveal = 0). Do not suppress default numbers or booleans.
    private static readonly JsonSerializerOptions Output = new(Json)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)
    };

    /// <summary>Write an editable Studio film.json from a C# timeline, with named enums and no formatting whitespace.</summary>
    public static string Serialize(FilmDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return JsonSerializer.Serialize(document, Output);
    }

    public static UiColor Color(string hex)
    {
        if (hex is not { Length: 7 } || hex[0] != '#' ||
            !uint.TryParse(hex.AsSpan(1), System.Globalization.NumberStyles.AllowHexSpecifier,
                System.Globalization.CultureInfo.InvariantCulture, out uint rgb))
            throw new InvalidDataException("A film color must be #RRGGBB.");
        return new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    /// <summary>Bind built-in models and image sequences or give each authored shot its own renderer.
    /// Validate all scene bindings, captions and sounds before returning the film.</summary>
    public Film Create(FilmDocument document, Func<FilmScene, FilmFormat, FilmDraw>? custom = null,
        UiSurfacePass? finish = null, FilmSimulation? simulation = null, Func<FilmAudio, FilmAudio>? arrange = null,
        Action<UiOffscreenSurface, FilmTime>? overlay = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        var format = new FilmFormat(document.Width, document.Height, document.FrameRate, document.Frames, document.TickRate);
        if (document.Scenes is not { Length: > 0 } || document.Captions == null || document.Labels == null || document.Audio == null)
            throw new InvalidDataException("Provide scenes. Use arrays for captions and audio.");
        var wash = new FilmWatercolor();
        var renderers = new Dictionary<string, FilmDraw>(StringComparer.Ordinal);
        var timeline = new List<FilmShot>();
        bool hasProxies = false;
        foreach (var item in document.Scenes)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.Name) || renderers.ContainsKey(item.Name) ||
                item.Start < 0 || item.End <= item.Start || item.End > format.Frames)
                throw new InvalidDataException("Each shot needs a distinct name and a non-empty frame range inside the film.");
            if (item.ShowSkeleton && item.Model == null)
                throw new InvalidDataException("Set showSkeleton on a model scene with a skinned mesh.");
            if (item.Model == null && (item.Lighting != null || item.Supersample != 1))
                throw new InvalidDataException("Lighting and supersampling require a model scene.");
            if (item.Supersample is < 1 or > 4 ||
                item.Supersample > 1 && (long)format.Width * format.Height * item.Supersample * item.Supersample > 40_000_000)
                throw new InvalidDataException("Set supersample to 1–4 and keep the sample buffer under 40 megapixels.");
            if (item.Panels is not { Length: <= 8 } || item.Panels.Any(p => p == null))
                throw new InvalidDataException("A scene accepts up to eight displays.");
            FilmSequence? sequence = null;
            FilmDraw? renderer = (item.Model, item.Sequence, item.Plate) switch
            {
                (not null, null, null) => new FilmModel(this, item, format).Draw,
                (null, not null, null) or (null, null, not null) => (sequence = new FilmSequence(this, item, format)).Draw,
                (null, null, null) when item.Diagram != null || item.Panels.Length != 0 => null,
                (null, null, null) when custom != null => custom(item, format),
                _ => throw new InvalidDataException($"Select one model, sequence, plate or C# renderer for '{item.Name}'.")
            };
            hasProxies |= sequence?.IsProxy == true;
            foreach (var panel in item.Panels)
                renderer = panel.Bind(item, format, renderer, sequence?.Anchors, Prepare);
            renderer = item.Diagram?.Bind(item, format, renderer) ?? renderer;
            if (renderer == null) throw new InvalidDataException("A renderer is required.");
            if (item.Shade is { } local)
            {
                var layer = local.Create(format);
                var draw = renderer;
                renderer = (surface, time) =>
                {
                    draw(surface, time);
                    layer.Draw(surface);
                };
            }
            renderers.Add(item.Name, renderer);
            timeline.Add(new(item.Name, format.SecondsAt(item.Start), format.SecondsAt(item.End),
                item.Watercolor ? wash.Transition : null));
        }
        FilmCaptions Prepare(FilmLabelTrack layer, FilmFormat canvas)
        {
            if (layer is not { Cues.Length: > 0 })
                throw new InvalidDataException("Provide a nonempty list of cues for every label track.");
            if (!(layer.FocusOpacity >= 0 && layer.FocusOpacity <= 1))
                throw new InvalidDataException("Label focusOpacity must be between zero and one.");
            if (!(layer.ShadowOpacity is >= 0 and <= 1))
                throw new InvalidDataException("Label shadowOpacity must be between zero and one.");
            var font = (layer.Font ?? document.Font) is { } path ? Asset(path) : SystemFont();
            float size = layer.FontSize;
            var style = new FilmCaptionStyle(font, size, layer.CenterY, layer.SideMargin ?? canvas.Width / 16)
            {
                Stroke = layer.Stroke, LetterSpacing = layer.LetterSpacing, ShadowRadius = Math.Clamp((int)(size * .035f), 1, 9),
                ShadowBlur = Math.Clamp((int)(size * .09f), 0, 10),
                Shadow = new(8, 13, 32, (byte)MathF.Round(255 * layer.ShadowOpacity)),
                FocusColor = Color(document.FocusColor ?? "#FFD083"),
                FocusAccent = Color(document.FocusAccent ?? "#FFFBEA"),
                CenterX = layer.CenterX, Color = Color(layer.Color), Accent = Color(layer.Accent),
                BaselineSpacing = layer.BaselineSpacing ?? (int)MathF.Ceiling(size * 1.33f)
            };
            return new(canvas, Text, style, layer.Cues);
        }
        var captions = document.Captions.Length == 0 ? null :
            Prepare(new(document.CenterY ?? format.Height / 5, document.FontSize ?? format.Width * .052f, document.Captions)
            {
                Stroke = document.CaptionStroke, SideMargin = document.CaptionSideMargin, LetterSpacing = document.CaptionLetterSpacing,
                BaselineSpacing = document.BaselineSpacing, Color = document.CaptionColor ?? "#FFFDF3",
                Accent = document.CaptionAccent ?? "#FFDD96"
            }, format);
        var shade = document.Shade?.Create(format);
        var labels = Array.ConvertAll(document.Labels, layer => (Track: Prepare(layer, format), layer.FocusOpacity));
        void DrawOverlay(UiOffscreenSurface surface, FilmTime time)
        {
            shade?.Draw(surface);
            overlay?.Invoke(surface, time);
            bool focus = captions?.IsFocus(time.Index) == true;
            foreach (var label in labels) label.Track.Draw(surface, time.Index, focus ? label.FocusOpacity : 1);
        }
        var audio = ReadAudio(document.Audio);
        if (arrange != null)
            audio = arrange(audio) ?? throw new InvalidDataException("An audio edit must return a mix.");
        if (document.OilPaint is { } oil)
        {
            if (finish != null) throw new InvalidDataException("Choose one final pass.");
            finish = oil.Finish;
        }
        if (finish != null && document.Watercolor) throw new InvalidDataException("Choose one final pass.");
        if (document.Watercolor) finish = wash.Finish;
        return new(format, timeline.ToArray(), renderers, audio, captions, simulation, finish)
        {
            Encoding = document.Encoding ?? new(), Bloom = document.Bloom, UsesProxyPlates = hasProxies,
            Overlay = overlay == null && labels.Length == 0 && shade == null ? null : DrawOverlay
        };
    }

    public FilmAudio ReadAudio(IEnumerable<FilmSound> sounds) =>
        ReadAudio(sounds, name => File.ReadAllBytes(Asset(name)));

    /// <summary>Resolve edits against a snapshot before committing or rendering it.
    /// The resolver must restrict untrusted asset names to the supplied project.</summary>
    public static FilmAudio ReadAudio(IEnumerable<FilmSound> sounds, Func<string, byte[]> readAsset)
    {
        ArgumentNullException.ThrowIfNull(sounds);
        ArgumentNullException.ThrowIfNull(readAsset);
        var clips = new Dictionary<string, SoundClip>(StringComparer.Ordinal);
        var regions = new List<FilmRegion>();
        var curves = new Dictionary<string, FilmGain[]>(StringComparer.Ordinal);
        foreach (var cue in sounds)
        {
            ArgumentNullException.ThrowIfNull(cue);
            var curve = cue.Curve;
            if (cue.CurvePath != null)
            {
                if (curve != null) throw new InvalidDataException("Choose curve or curvePath, not both.");
                string source = cue.CurvePath;
                if (!curves.TryGetValue(source, out curve))
                    curves.Add(source, curve = FilmEnvelope.Parse(readAsset(source)));
            }
            string path = cue.Path;
            if (!clips.TryGetValue(path, out var clip)) clips.Add(path, clip = SoundClip.DecodeWave(readAsset(path)));
            regions.Add(new(cue.Bus, clip, cue.Start, cue.SourceStart, cue.Length, cue.Gain,
                cue.FadeIn, cue.FadeOut, curve, cue.Pan));
        }
        return new(regions.ToArray());
    }

    private static string SystemFont()
    {
        if (OperatingSystem.IsWindows())
            return Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "malgun.ttf");
        const string noto = "/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc";
        if (File.Exists(noto)) return noto;
        throw new FileNotFoundException("Set font to the file in the film's asset directory.");
    }
}
