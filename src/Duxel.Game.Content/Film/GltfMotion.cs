using System.Numerics;
using Duxel.Core;

namespace Duxel.Game.Content;

/// <summary>Repeat a translating clip without returning to the origin at each loop.
/// The last pose should match the first apart from translation. Sampling is independent of playback order.</summary>
public sealed class GltfMotion
{
    private readonly GltfPose _pose;
    private readonly int _clip;
    private readonly Matrix4x4[][] _palettes;
    private readonly Vector3 _start;
    private Matrix4x4 _placement;
    public GltfModel Model => _pose.Model;
    public float Period { get; }
    public Vector3 Displacement { get; }

    /// <summary>The root's straight path at the current sample, in world space. A tracking camera
    /// can follow this point without cancelling the body's weight shifts or vertical motion.</summary>
    public Vector3 TrackPosition { get; private set; }

    public GltfMotion(GltfModel model, string root, int clip = 0)
    {
        ArgumentNullException.ThrowIfNull(model);
        if ((uint)clip >= model.Clips.Length) throw new ArgumentOutOfRangeException(nameof(clip));
        Period = model.Clips[clip].Duration;
        if (!(Period > 0 && float.IsFinite(Period))) throw new InvalidDataException("Use a clip with a positive duration.");
        int node = model.FindNode(root);
        _clip = clip;
        _pose = model.CreatePose();
        _palettes = model.Skins.Select(s => new Matrix4x4[s.Length]).ToArray();
        _pose.Sample(Period, clip, loop: false);
        var end = _pose.NodeTransforms[node].Translation;
        _pose.Sample(0, clip, loop: false);
        _start = _pose.NodeTransforms[node].Translation;
        Displacement = end - _start;
        Sample(0, Matrix4x4.Identity);
    }

    /// <summary>Place the entire path in world space. Negative times walk back through the previous cycle.</summary>
    public void Sample(double seconds, in Matrix4x4 world)
    {
        double cycles = Math.Floor(seconds / Period);
        if (cycles is < int.MinValue or > int.MaxValue || !double.IsFinite(seconds))
            throw new ArgumentOutOfRangeException(nameof(seconds));
        _pose.Sample((float)(seconds - cycles * Period), _clip, loop: false);
        _placement = Matrix4x4.CreateTranslation((float)cycles * Displacement) * world;
        TrackPosition = Vector3.Transform(_start + (float)(seconds / Period) * Displacement, world);
        for (int i = 0; i < _palettes.Length; i++)
        {
            var source = _pose.Palette(i);
            for (int j = 0; j < source.Length; j++) _palettes[i][j] = source[j] * _placement;
        }
    }

    /// <summary>World transform for a prop, piece of clothing or camera attached to an animated node.</summary>
    public Matrix4x4 Node(int index) => _pose.NodeTransforms[index] * _placement;

    /// <summary>Joint transforms include the placement and the motion accumulated over previous loops.</summary>
    public ReadOnlySpan<Matrix4x4> Palette(int skin) => _palettes[skin];

    /// <summary>Draw the joints at their current world positions, including accumulated loop travel.</summary>
    public void DrawSkeleton(UiOffscreenSurface target, Camera3D camera) => _pose.DrawSkeleton(target, camera, _placement);
}
