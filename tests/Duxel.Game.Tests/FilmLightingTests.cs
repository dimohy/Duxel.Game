using Duxel.Core;
using Duxel.Game.Content;
using Duxel.Platform.Linux;
using Duxel.Platform.Windows;

internal static partial class Program
{
    private static void DenoiserTests()
    {
        using var linux = OperatingSystem.IsLinux() ? new LinuxPlatformTextBackend() : null;
        IPlatformTextBackend text = linux == null ? WindowsPlatformTextBackend.Instance : linux;
        FilmLightingTests(new FilmProject(AppContext.BaseDirectory, text), denoiseOnly: true);
    }

    private static void FilmLightingTests(FilmProject project, bool denoiseOnly = false)
    {
        var light = new FilmLight("AREA", [-1, 3, 1], [.35f, -.42f, -.74f], [1, .75f, .55f], 24, 1.4f);
        var rig = new FilmLightRig([light], AreaSamples: 3, FilterWidth: 1.5f)
        {
            TraceShadows = true, IndirectSamples = 2, Environment = [.05f, .1f, .22f],
            PixelFilter = "blackmanHarris"
        };
        var shot = new FilmScene("Actor", 0, 8)
        {
            Model = "Wayfarer.glb", Camera = 0, Supersample = 2, Lighting = rig, Shadows = 1
        };
        FilmDocument Document(FilmScene scene) => new(72, 128, 30, 8, [scene]);
        var film = project.Create(Document(shot));
        var first = film.Preview(0);
        if (denoiseOnly || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DUXEL_OIDN")))
        {
            var denoised = project.Create(Document(shot with { Lighting = rig with { Denoise = true } }));
            var photo = denoised.Preview(0);
            Check(!photo.RgbaPixels.SequenceEqual(first.RgbaPixels) && photo.RgbaPixels.AsSpan(0, 4).SequenceEqual(first.RgbaPixels.AsSpan(0, 4)),
                "Denoise the live model without replacing the custom background.");
        }
        if (denoiseOnly) return;
        Check(!film.Preview(7).RgbaPixels.SequenceEqual(first.RgbaPixels), "Refit lighting rays to the current animation");
        Check(film.Preview(0).RgbaPixels.SequenceEqual(first.RgbaPixels), "Rewinding the pose restores the same lighting");
        var black = project.Create(Document(shot with
        {
            Lighting = rig with { Environment = [0, 0, 0], Lamps = [light with { Energy = 0 }] }
        })).Preview(0);
        Check(!black.RgbaPixels.SequenceEqual(first.RgbaPixels), "A model responds to the exported lamps and environment");
        UiImageData Render(FilmLightRig lighting) =>
            project.Create(Document(shot with { Lighting = lighting })).Preview(0);
        var extra = rig with { IndirectBounces = 3 };
        var bounced = Render(extra);
        Check(!bounced.RgbaPixels.SequenceEqual(first.RgbaPixels), "Additional diffuse paths transport light through the scene");
        var glossy = extra with { GlossyReflections = true };
        var reflected = Render(glossy);
        Check(!reflected.RgbaPixels.SequenceEqual(bounced.RgbaPixels), "Glossy paths change the lit material");
        var standard = glossy with { StandardSrgb = true };
        var linear = Render(standard);
        Check(!linear.RgbaPixels.SequenceEqual(reflected.RgbaPixels) && linear.RgbaPixels.SequenceEqual(Render(standard).RgbaPixels),
            "Standard sRGB preserves bright values deterministically");
        var roundTrip = FilmProject.Parse(FilmProject.Serialize(Document(shot with { Lighting = standard })));
        Check(roundTrip.Scenes[0].Lighting is { IndirectBounces: 3, GlossyReflections: true, StandardSrgb: true },
            "Keep indirect and display settings in film JSON");
        var profile = new FilmSubsurface("Bodice", [.016f, .008f, .004f], .72f, 6);
        var diffused = standard with { Subsurface = [profile] };
        var scattered = Render(diffused);
        Check(!scattered.RgbaPixels.SequenceEqual(linear.RgbaPixels) &&
              scattered.RgbaPixels.SequenceEqual(Render(diffused).RgbaPixels),
            "Surface diffusion changes only the configured rendering and repeats deterministically");
        var copy = FilmProject.Parse(FilmProject.Serialize(Document(shot with { Lighting = diffused })));
        Check(copy.Scenes[0].Lighting?.Subsurface is [{ Material: "Bodice", Weight: .72f, Samples: 6 } received] &&
              received.Distance.SequenceEqual(profile.Distance), "Keep per-material light transport in film JSON");
        foreach (var invalid in new[]
        {
            profile with { Material = "missing" }, profile with { Distance = [1, 1] },
            profile with { Distance = [0, .01f, .02f] }, profile with { Distance = [.01f, float.NaN, .02f] },
            profile with { Weight = -1 }, profile with { Weight = 1.1f }, profile with { Samples = 2 }, profile with { Samples = 33 }
        })
            Throws<InvalidDataException>(() => Render(rig with { Subsurface = [invalid] }), "Invalid diffusion settings rejected");
        Throws<InvalidDataException>(() => Render(rig with { Subsurface = [profile, profile] }), "Reject duplicate diffusion settings");
        Throws<InvalidDataException>(() => Render(rig with { TraceShadows = false, IndirectSamples = 0, Subsurface = [profile] }),
            "Surface diffusion requires live triangles");
        Throws<InvalidDataException>(() => project.Create(Document(shot with
            { Shadows = 0, Lighting = rig with { IndirectSamples = 0, Subsurface = [profile] } })), "Require shadows for diffusion");
        FilmTransportTests();
        foreach (var invalid in new[]
        {
            rig with { TraceShadows = false }, rig with { IndirectSamples = -1 }, rig with { IndirectSamples = 33 },
            rig with { IndirectBounces = 0 }, rig with { IndirectBounces = 5 },
            rig with { IndirectBounces = 2, IndirectSamples = 0 }, rig with { GlossyReflections = true, IndirectSamples = 0 },
            rig with { Environment = [0, 1] }, rig with { Environment = [-1, 0, 0] }, rig with { Environment = [float.NaN, 0, 0] },
            rig with { PixelFilter = "blur" }, rig with { FilterWidth = 0 }, rig with { PixelFilter = "gaussian" },
            rig with { AreaSamples = 257 }, rig with { Lamps = [light with { Energy = -1 }] }
        })
            Throws<InvalidDataException>(() => project.Create(Document(shot with { Lighting = invalid })),
                "Invalid ray or filter configuration rejected before rendering");
        Throws<InvalidDataException>(() => project.Create(Document(shot with { Shadows = 0 })),
            "Indirect paths need the live mesh");
    }
}
