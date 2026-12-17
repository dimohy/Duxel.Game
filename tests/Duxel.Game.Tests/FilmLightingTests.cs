using Duxel.Core;
using Duxel.Game.Content;

internal static partial class Program
{
    private static void FilmLightingTests(FilmProject project)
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
        Check(!film.Preview(7).RgbaPixels.SequenceEqual(first.RgbaPixels), "Refit lighting rays to the current animation");
        Check(film.Preview(0).RgbaPixels.SequenceEqual(first.RgbaPixels), "Rewinding the pose restores the same lighting");
        var black = project.Create(Document(shot with
        {
            Lighting = rig with { Environment = [0, 0, 0], Lamps = [light with { Energy = 0 }] }
        })).Preview(0);
        Check(!black.RgbaPixels.SequenceEqual(first.RgbaPixels), "A model responds to the exported lamps and environment");
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DUXEL_OIDN")))
        {
            var denoised = project.Create(Document(shot with { Lighting = rig with { Denoise = true } }));
            var photo = denoised.Preview(0);
            Check(!photo.RgbaPixels.SequenceEqual(first.RgbaPixels) && photo.RgbaPixels.AsSpan(0, 4).SequenceEqual(first.RgbaPixels.AsSpan(0, 4)),
                "Denoise the live model without replacing the custom background.");
        }
        foreach (var invalid in new[]
        {
            rig with { TraceShadows = false }, rig with { IndirectSamples = -1 }, rig with { IndirectSamples = 33 },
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
