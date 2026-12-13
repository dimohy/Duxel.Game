using Duxel.Game.Content;

namespace Duxel.GameStudio;

public static class WindpostAssets
{
    private static readonly Lazy<GltfModel> SharedCourier = new(() =>
    {
        using var stream = OpenCourier();
        return GltfModel.Read(stream);
    });

    public static GltfModel Courier => SharedCourier.Value;
    public static Stream OpenCourier() => typeof(WindpostAssets).Assembly
        .GetManifestResourceStream("Duxel.GameStudio.Aster.gltf") ?? throw new InvalidDataException("Missing courier model.");
}
