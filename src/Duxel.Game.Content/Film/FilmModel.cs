using System.Numerics;
using Duxel.Core;

namespace Duxel.Game.Content;

/// <summary>Sample one glTF scene and its camera on the film clock. Textures stay resident between frames.</summary>
internal sealed class FilmModel
{
    private readonly FilmScene _scene;
    private readonly GltfPose _pose;
    private readonly MeshBatch _batch = new();
    private readonly UiTextureId[] _textures;
    private readonly UiRect _viewport;
    private readonly Camera3D? _view;
    private readonly UiColor _background;
    private readonly Lighting3D _light;
    private readonly UiOffscreenSurface? _samples;
    private readonly UiMeshFragmentShader? _shader;
    private readonly FilmLighting? _lamps;

    public FilmModel(FilmProject project, FilmScene scene, FilmFormat format)
    {
        _scene = scene;
        var model = project.ReadModel(scene.Model!);
        if (scene.ShowSkeleton && model.Skeleton.IsEmpty)
            throw new InvalidDataException("The selected model has no skin joints to display.");
        _pose = model.CreatePose();
        _pose.Sample(0, scene.Clip, scene.Loop);
        _textures = Enumerable.Range(1, model.Images.Length).Select(i => new UiTextureId((nuint)i)).ToArray();
        int width = format.Width * scene.Supersample, height = format.Height * scene.Supersample;
        _viewport = new(0, 0, width, height);
        if (scene.Supersample > 1) _samples = new(width, height);
        _background = FilmProject.Color(scene.Background);
        if (scene.View != null && scene.Camera.HasValue)
            throw new InvalidDataException("Choose one fixed view or one animated model camera.");
        if (scene.Camera is int index && (uint)index >= model.Cameras.Length)
            throw new InvalidDataException($"Camera {index} is not in the model. Found {model.Cameras.Length} camera(s).");
        if (scene.View is { } view)
            _view = Camera3D.Perspective(_viewport, V(view.Eye), V(view.Target), view.FovDegrees * MathF.PI / 180,
                view.Near, view.Far);
        else if (model.Cameras.Length == 0)
            _view = Camera3D.Perspective(_viewport, new(0, 1, 5), Vector3.Zero);
        else _ = _pose.Camera(scene.Camera ?? 0, _viewport);

        var direction = V(scene.Sun);
        if (!(direction.LengthSquared() > 1e-10f && float.IsFinite(direction.LengthSquared()) &&
            scene.Intensity >= 0 && scene.Ambient >= 0 && scene.Shadows is >= 0 and <= 1))
            throw new InvalidDataException("A model needs a nonzero sun, nonnegative lighting and shadows in [0,1].");
        if (scene.Lighting is { } lamps)
        {
            if (lamps.Subsurface is { Length: > 0 } && scene.Shadows <= 0)
                throw new InvalidDataException("Subsurface diffusion requires a positive shadow strength.");
            if (lamps.IndirectSamples > 0 && scene.Shadows <= 0)
                throw new InvalidDataException("Indirect rays require a positive shadow strength.");
            if (lamps.Denoise && (_samples == null || scene.ShowSkeleton))
                throw new InvalidDataException("Denoising needs supersampling and a clean frame without the skeleton overlay.");
            _lamps = new FilmLighting(lamps, model);
            _shader = _lamps.Shade;
            direction = _lamps.Key(scene.View is { } fixedView ? V(fixedView.Target) : Vector3.Zero);
        }
        _light = new(Vector3.Normalize(direction), new(1, .969f, .92f), scene.Ambient, scene.Intensity);
        if (scene.Shadows > 0)
        {
            // Include off-camera casters. Keep the projection stable for the entire shot.
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            foreach (var part in model.Parts)
            {
                if (_lamps != null && part.CameraOnly) continue;
                var m = _pose.NodeTransforms[part.Node];
                foreach (ref readonly var v in part.Geometry.Vertices)
                {
                    Vector3 p = Vector3.Transform(v.Position, m);
                    min = Vector3.Min(min, p);
                    max = Vector3.Max(max, p);
                }
            }
            if (min.X > max.X) min = max = Vector3.Zero;
            Vector3 center = (min + max) * .5f;
            float extent = MathF.Max(.05f, Vector3.Distance(min, max) * 1.15f);
            if (_lamps != null) _lamps.PrepareShadows(center, extent, scene.Shadows);
            else _light = _light with { ShadowMap = _light.SunShadows(center, extent, scene.Shadows, 2048) };
        }

        static Vector3 V(float[] values) => values is { Length: 3 }
            ? new(values[0], values[1], values[2]) : throw new InvalidDataException("Expected an [x,y,z] vector.");
    }

    public void Draw(UiOffscreenSurface surface, FilmSceneTime time)
    {
        _pose.Sample((float)time.LocalSeconds, _scene.Clip, _scene.Loop);
        var camera = _view ?? _pose.Camera(_scene.Camera ?? 0, _viewport);
        var render = _samples ?? surface;
        // Decide whether this frame can record light on the adapter before submitting triangles.
        _lamps?.BeginLight(render, camera.Eye);
        _lamps?.DrawShadows(_pose, _textures, Lookup);
        bool hdr = _samples != null && !_scene.ShowSkeleton && _lamps?.BeginRadiance(render, _background) == true;
        if (!hdr) render.Clear(_background);
        // All film opaque shaders preserve coverage. Complete visibility before casting secondary rays.
        if (_lamps?.NeedsDepthPass == true)
        {
            _batch.Begin(camera, _light);
            _pose.DrawFilm(_batch, _textures);
            _batch.EndDepth(render, Lookup);
        }
        _batch.Begin(camera, _light);
        _pose.DrawFilm(_batch, _textures);
        if (_shader == null) _batch.End(render, time.Seconds, texture: Lookup);
        else
        {
            _batch.EndFiltered(render, time.Seconds, _shader, Lookup);
            _lamps!.EndLight(render);
        }
        if (_scene.ShowSkeleton) _pose.DrawSkeleton(render, camera);
        if (_samples != null)
        {
            if (hdr) _lamps!.Resolve(surface, render, _background);
            else if (_scene.Lighting is { FilterWidth: > 0 and <= 1 } lamps) surface.ResolveFiltered(render, lamps.FilterWidth);
            else surface.Resolve(render);
        }
    }

    private UiImageData Lookup(UiTextureId texture) => _pose.Model.Images[checked((int)texture.Value - 1)];
}
