using Duxel.Core;

namespace Duxel.Game;

/// <summary>Immutable authoring parameters. The renderer derives camera-dependent values
/// like the light projection from these settings at draw time.</summary>
public sealed record SceneEffects
{
    public static SceneEffects Default { get; } = new();
    public const int MaximumParticles = 512;
    public float SunAngle { get; init; }
    public float SunIntensity { get; init; } = .56f;
    public float Ambient { get; init; } = .63f;
    public float PointIntensity { get; init; } = .58f;
    public bool Shadows { get; init; } = true;
    public float ShadowStrength { get; init; } = .76f;
    public int ShadowResolution { get; init; } = 1024;
    public bool PostProcessing { get; init; } = true;
    public UiMeshPostEffects Post { get; init; } = new(.05f, .08f, .15f, .09f);

    public bool Particles { get; init; } = true;
    public int ParticleCount { get; init; } = 72;
    public float ParticleSize { get; init; } = 2.15f;
    public float ParticleSpeed { get; init; } = 12;
    public float Night { get; init; }
    public float EdgeShade { get; init; }

    public SceneEffects Validate()
    {
        static void Range(float n, float min, float max, string name)
        {
            if (!float.IsFinite(n) || n < min || n > max)
                throw new InvalidDataException($"Expected {name} from {min} to {max}.");
        }
        Range(SunAngle, -180, 180, nameof(SunAngle));
        Range(SunIntensity, 0, 2, nameof(SunIntensity));
        Range(Ambient, 0, 1, nameof(Ambient));
        Range(PointIntensity, 0, 3, nameof(PointIntensity));
        Range(ShadowStrength, 0, 1, nameof(ShadowStrength));
        if (ShadowResolution is not (256 or 512 or 1024 or 2048))
            throw new InvalidDataException("Shadow resolution must be 256, 512, 1024 or 2048.");
        Range(Post.Exposure, -4, 4, nameof(Post.Exposure));
        Range(Post.Saturation, -1, 1, nameof(Post.Saturation));
        Range(Post.Vignette, 0, 1, nameof(Post.Vignette));
        Range(Post.Glow, 0, 1, nameof(Post.Glow));
        Range(ParticleCount, 0, MaximumParticles, nameof(ParticleCount));
        Range(ParticleSize, .5f, 6, nameof(ParticleSize));
        Range(ParticleSpeed, 0, 60, nameof(ParticleSpeed));
        Range(Night, 0, 1, nameof(Night));
        Range(EdgeShade, 0, 1, nameof(EdgeShade));
        return this;
    }
}
