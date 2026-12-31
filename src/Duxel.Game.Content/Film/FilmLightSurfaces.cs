using System.Numerics;
using System.Runtime.InteropServices;
using Duxel.Core;

namespace Duxel.Game.Content;

// The parts of the model that light depends on, as plain numbers that loops on the graphics adapter can read.
internal sealed partial class FilmLighting
{
    private readonly struct Surface(in GltfModel.Part part, int first, int tangent, Diffusion profile)
    {
        public readonly Vector4 Color = part.Material.Color;
        public readonly Vector3 Emission = part.Emission, SpecularColor = part.SpecularColor, SheenColor = part.SheenColor;
        public readonly float SpecularFactor = part.SpecularFactor, SheenRoughness = part.SheenRoughness, Ior = part.Ior;
        public readonly float Metallic = part.Material.Metallic, Roughness = part.Material.Roughness, AlphaCutoff = part.Material.AlphaCutoff;
        public readonly UiMeshShader Shader = part.Material.Shader;
        /// <summary>The pictures with the base color, and with roughness in G and metallic in B. Negative if there is none.</summary>
        public readonly int Image = part.Image, Factors = part.MetallicRoughnessImage;
        /// <summary>The first corner of the part.</summary>
        public readonly int First = first;
        public readonly Diffusion Scatter = profile;
        public readonly int Tangent = tangent, DirectionMap = part.AnisotropyImage;
        public readonly float Anisotropy = part.AnisotropyStrength;
        public readonly bool CyclesAnisotropy = part.CyclesAnisotropy;
        public readonly bool VertexTangents = part.Tangents != null;
        public readonly Vector2 Rotation = new(MathF.Cos(part.AnisotropyRotation), MathF.Sin(part.AnisotropyRotation));
    }

    private readonly record struct Corner(Vector2 UV, UiColor Color);
    private readonly record struct Picture(int Width, int Height, int First);

    private readonly Surface[] _surfaces;
    private GpuArray<Corner>? _corners;
    private readonly Picture[] _pictures;
    /// <summary>The pixels of all pictures for the adapter. The CPU reads them from the model.</summary>
    private GpuArray<uint>? _texels;

    private static Surface[] Surfaces(GltfModel model, Dictionary<string, Diffusion> profiles, out int tangents)
    {
        var surfaces = new Surface[model.Parts.Length];
        tangents = 0;
        int first = 0;
        for (int i = 0; i < surfaces.Length; i++)
        {
            ref readonly var part = ref model.Parts[i];
            profiles.TryGetValue(part.MaterialName ?? "", out var profile);
            surfaces[i] = new(part, first, tangents, profile);
            int count = part.Geometry.Indices.Length;
            if (part.AnisotropyStrength > 0) tangents = checked(tangents + (part.Tangents == null ? count / 3 : count));
            first += count;
        }
        return surfaces;
    }

    private static Picture[] Pictures(GltfModel model)
    {
        var pictures = new Picture[model.Images.Length];
        int first = 0;
        for (int i = 0; i < pictures.Length; i++)
        {
            var image = model.Images[i];
            pictures[i] = new(image.Width, image.Height, first);
            first += image.Width * image.Height;
        }
        return pictures;
    }

    /// <summary>Null when the pictures take more than the 2 GB of one array.</summary>
    private GpuArray<uint>? Texels()
    {
        long size = _pictures.Sum(picture => (long)picture.Width * picture.Height);
        if (size >= 1 << 29) return null;
        var texels = new uint[size];
        for (int i = 0; i < _pictures.Length; i++)
            MemoryMarshal.Cast<byte, uint>(_model.Images[i].RgbaPixels).CopyTo(texels.AsSpan(_pictures[i].First));
        var result = new GpuArray<uint>(texels.Length);
        result.CopyFrom(texels);
        return result;
    }

    // Poses move corners. Their colors and texture coordinates stay the same.
    private static GpuArray<Corner> Corners(GltfModel model)
    {
        var corners = new List<Corner>();
        foreach (ref readonly var part in model.Parts)
        {
            var vertices = part.Geometry.Vertices;
            foreach (uint index in part.Geometry.Indices) corners.Add(new(vertices[(int)index].UV, vertices[(int)index].Color));
        }
        return new(CollectionsMarshal.AsSpan(corners));
    }

    private Vector2 SurfaceFactors(in Surface surface, Vector2 uv)
    {
        if (surface.Factors < 0) return Vector2.One;
        var map = Texture(surface.Factors, uv);
        return new(map.Y, map.Z);
    }

    private Vector4 Pigment(in MeshRayHit hit, out Vector2 uv)
    {
        ref readonly var surface = ref _surfaces[hit.Part];
        int first = surface.First + hit.FirstIndex;
        ref readonly var a = ref _corners![first];
        ref readonly var b = ref _corners[first + 1];
        ref readonly var c = ref _corners[first + 2];
        var st = hit.Coordinates;
        float start = 1 - st.X - st.Y;
        var color = (Material3D.ToVector(a.Color) * start + Material3D.ToVector(b.Color) * st.X +
            Material3D.ToVector(c.Color) * st.Y) * surface.Color;
        uv = a.UV * start + b.UV * st.X + c.UV * st.Y;
        return surface.Image < 0 ? color : color * Texture(surface.Image, uv);
    }

    /// <summary>The filter of UiImageData.SampleClamped.</summary>
    private Vector4 Texture(int image, Vector2 uv)
    {
        ref readonly var picture = ref _pictures[image];
        int width = picture.Width, height = picture.Height;
        var size = new Vector2(width, height);
        var at = Vector2.Clamp(uv * size - new Vector2(.5f), Vector2.Zero, size - Vector2.One);
        int left = (int)at.X, top = (int)at.Y;
        int start = top * width + left;
        int next = top + 1 == height ? start : start + width;
        int dx = left + 1 == width ? 0 : 1;
        return Vector4.Lerp(Vector4.Lerp(Texel(image, start), Texel(image, start + dx), at.X - left),
            Vector4.Lerp(Texel(image, next), Texel(image, next + dx), at.X - left), at.Y - top) / 255;
    }

    private Vector4 Texel(int image, int index)
    {
        if (!Gpu.IsRunning)
        {
            var pixels = _model.Images[image].RgbaPixels.AsSpan(index * 4, 4);
            return new(pixels[0], pixels[1], pixels[2], pixels[3]);
        }
        uint color = _texels![_pictures[image].First + index];
        return new(color & 255, color >> 8 & 255, color >> 16 & 255, color >> 24);
    }
}
