using System.Collections.Immutable;
using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;

namespace Duxel.GameStudio;

public static partial class StudioScenes
{
    internal static SceneNode Aerial(string name, string kind, Vector3 point, float scale = 1)
    {
        float radius = kind switch
        {
            "Ring" => WindpostGame.Radius,
            "Port" or "Mill" or "Grove" => 4,
            "Balloon" => 1.35f,
            "Cloud" => 2,
            "Courier" => 1.25f,
            _ => .85f
        };
        return new(name, kind, new(point, default, new(scale))) { Size = new(radius * 2), Behavior = kind == "Courier" ? "Fly" : null };
    }

    private static SceneDocument Windpost()
    {
        var nodes = ImmutableArray.CreateBuilder<SceneNode>();
        nodes.Add(Aerial("Aster", "Courier", new(0, 3.2f, 0)));
        nodes.Add(Aerial("Sunpost", "Port", new(-8.2f, -.7f, -8), 1.18f));
        nodes.Add(Aerial("Amber mill", "Mill", new(8.5f, -.5f, -13), 1.32f));
        nodes.Add(Aerial("Juniper", "Grove", new(4.6f, -1.15f, -2), .71f));
        nodes.Add(Aerial("Dawn ferry", "Balloon", new(6.4f, 8.01f, -22), 1.3f));
        nodes.Add(Aerial("Cirrus", "Cloud", new(-8.2f, -6, .8f), 1.23f));
        var route = new Vector3[]
        {
            new(0, 3.2f, -12), new(-4.4f, 5.7f, -33), new(4.3f, 4.3f, -55),
            new(1.3f, 2.1f, -75), new(-5.4f, 3.9f, -94), new(-2, 7.6f, -113),
            new(4.9f, 5.6f, -133), new(0, 3.4f, -155)
        };
        for (int i = 0; i < route.Length; i++)
        {
            var gate = route[i];
            nodes.Add(Aerial($"Airway {i + 1:00}", "Ring", gate));
            if (i == 0) continue;
            int side = i % 2 == 0 ? 1 : -1;
            nodes.Add(Aerial($"Island {i + 1:00}", i % 3 == 0 ? "Mill" : "Port",
                gate + new Vector3(8.8f * side, -4.5f, 3), 1.13f + i % 3 * .19f));
            nodes.Add(Aerial($"Haven {i + 1:00}", "Grove", gate + new Vector3(side * -8, -6, -3), 1 + i % 4 * .16f));
            if (i % 2 != 0)
                nodes.Add(Aerial($"Sky liner {i}", "Balloon", gate + new Vector3(-11, 4.4f, -9), 1.7f));
        }
        nodes.Add(Aerial("Harbor light", "Port", new(0, -1.3f, -172), 2.2f));
        return new("Windpost", nodes.ToImmutable()) { Template = "Windpost" };
    }
}

/// <summary>Guide a courier through the route. Progress comes only from crossing the plane of each ring.</summary>
public sealed class WindpostGame : StudioGame
{
    public static readonly string[] Palette = ["Ring", "Port", "Mill", "Grove", "Balloon", "Cloud", "Box", "Courier"];
    public const float Radius = Duxel.Scenes.WindpostScene.RingRadius;
    private readonly int _player = -1;
    private readonly int _couriers;
    private readonly int[] _rings;
    private readonly WindpostArt _art = new();
    private Vector2 _velocity;
    private float _speed = 9, _roll;
    private Camera3D? _editorView;
    public Vector3 Position { get; private set; }
    public int Delivered { get; private set; }
    public int Passed { get; private set; }
    public int Misses => Passed - Delivered;
    public int Total => _rings.Length;
    public int Next => Passed < Total ? _rings[Passed] : -1;
    public float Speed => _speed;
    public float LastStamp { get; private set; } = -10;
    public bool LastHit { get; private set; }
    public int BatchedDraws => _art.Batch.DrawCalls;
    public long Triangles => _art.Batch.Triangles;
    public int Culled => _art.Batch.Culled;
    public override string Controls => "Steer   WASD / arrows / drag       Boost   Space";
    public override string Objective => Lost ? "Route interrupted" : Won ? $"Delivered   {Delivered} / {Total}" :
        $"Air mail     {Delivered} / {Total}     ·     {Math.Min(3, Total) - Misses} lives";

    public WindpostGame(SceneDocument document) : base(document)
    {
        var rings = new List<int>();
        for (int i = 0; i < Transforms.Length; i++)
        {
            var node = document.Entities[i];
            if (!node.Visible) continue;
            if (node.Kind == "Courier") { _couriers++; _player = i; }
            if (node.Kind == "Ring") rings.Add(i);
        }
        if (_player >= 0) Position = SpatialTransforms[_player].Translation;
        _rings = rings.OrderByDescending(i => SpatialTransforms[i].M43).ToArray();
    }

    public override void ValidatePlay()
    {
        if (_couriers != 1 || Document.Entities[_player].Parent != null)
            throw new InvalidDataException("Windpost needs one visible, unparented courier.");
        if (Total == 0 || SpatialTransforms[Next].M43 >= Position.Z)
            throw new InvalidDataException("Place at least one ring and keep all rings ahead of the courier (lower Z).");
        foreach (int index in _rings)
        {
            var node = Document.Entities[index];
            var m = SpatialTransforms[index];
            if (node.Parent != null || !node.Keys.IsEmpty || MathF.Abs(m.M13) + MathF.Abs(m.M23) > .0001f)
                throw new InvalidDataException("Route rings must stay in the XY plane without parents or keyframes.");
        }
    }

    public override bool Update(GameTick time, GameInput input)
    {
        if (Won || Lost) return false;
        float dt = time.DeltaSeconds;
        Seconds = (time.Index + 1d) / time.Rate;
        Vector2 move = input.Move;
        if (input.Inside && input.IsDown(GameButtons.Pointer) && Camera.Viewport.Width > 0)
        {
            var size = new Vector2(Camera.Viewport.Width, Camera.Viewport.Height);
            move = Vector2.Clamp((input.Pointer / size - new Vector2(.5f, .67f)) * 4, new(-1), new(1));
        }
        if (move.LengthSquared() > 1) move = Vector2.Normalize(move);
        move.Y = -move.Y;
        float blend = 1 - MathF.Exp(-dt * 7);
        _velocity = Vector2.Lerp(_velocity, move * 7.8f, blend);
        _speed += ((input.IsDown(GameButtons.Primary) ? 16 : 9) - _speed) * blend;
        _roll += (-_velocity.X * .075f - _roll) * blend;
        var previous = Position;
        Position += new Vector3(_velocity, -_speed) * dt;
        for (int i = 0; i < SpatialTransforms.Length; i++)
        {
            var node = Document.Entities[i];
            if (i == _player)
            {
                var flight = Matrix4x4.CreateFromYawPitchRoll(-.035f * _velocity.X, .032f * _velocity.Y, _roll);
                var body = node.Transform with { Position = default };
                Compose(i, body.Matrix * flight * Matrix4x4.CreateTranslation(Position));
            }
            else if (!node.Keys.IsEmpty || Parents[i] >= 0)
                Compose(i, node.Sample((float)(Seconds % Document.Duration)).Matrix);
        }
        while (Next >= 0 && Position.Z <= SpatialTransforms[Next].M43)
        {
            var node = Document.Entities[Next];
            var gate = SpatialTransforms[Next];
            float fraction = Math.Clamp((gate.M43 - previous.Z) / (Position.Z - previous.Z), 0, 1);
            if (!Matrix4x4.Invert(gate, out var inverse)) throw new InvalidDataException("Singular ring transform.");
            var local = Vector3.Transform(Vector3.Lerp(previous, Position, fraction), inverse);
            LastHit = local.X * local.X + local.Y * local.Y <= Radius * Radius;
            LastStamp = (float)Seconds;
            Passed++;
            if (LastHit) { Delivered++; Sound?.Invoke(node.Sound ?? "Chime", .94f + .05f * Delivered); }
            else Sound?.Invoke("Bounce", .9f);
            if (Misses >= Math.Min(3, Total)) { Lost = true; break; }
        }
        Won = Passed == Total && !Lost;
        if (Lost || Won) Sound?.Invoke(Won ? "Win" : "Lose", 1);
        return !Lost && !Won;
    }

    public static readonly Vector3 DefaultFocus = new(0, 2, -9);
    public static Camera3D Orbit(UiRect viewport, Vector3 focus, float yaw, float elevation, float zoom)
    {
        float xz = MathF.Cos(elevation);
        var offset = new Vector3(MathF.Sin(yaw) * xz, MathF.Sin(elevation), MathF.Cos(yaw) * xz);
        return Camera3D.Perspective(viewport, focus + offset * (22 / zoom), focus, .95f, .08f, 350);
    }
    public void SetEditorView(Camera3D camera) => _editorView = camera;
    public Camera3D EditorView => _editorView ?? Orbit(Camera.Viewport, DefaultFocus, .39f, .36f, 1);

    public override int Pick(UiVector2 screen)
    {
        var ray = EditorView.Ray(screen);
        float best = float.MaxValue;
        int picked = -1;
        for (int i = 0; i < SpatialTransforms.Length; i++)
        {
            var node = Document.Entities[i];
            if (!node.Visible || !Matrix4x4.Invert(SpatialTransforms[i], out var inverse)) continue;
            var size = new Vector3(node.Size, node.Size.X);
            var origin = Vector3.Transform(ray.Origin, inverse) / size;
            var direction = Vector3.TransformNormal(ray.Direction, inverse) / size;
            float t = -Vector3.Dot(origin, direction) / direction.LengthSquared();
            if (t < 0 || t >= best) continue;
            if ((origin + t * direction).LengthSquared() > .25f) continue;
            best = t;
            picked = i;
        }
        return picked;
    }

    public override void Draw(StudioCanvas graphics, bool playing)
    {
        var eye = Position + new Vector3(-_velocity.X * .085f, 2.54f, 5.85f);
        var target = Position + new Vector3(_velocity.X * .2f, .22f + _velocity.Y * .11f, -9);
        var camera = playing ? Camera3D.Perspective(Camera.Viewport, eye, target, 1.02f, .08f, 350) : EditorView;
        _art.Draw(graphics, this, camera, playing);
        VisibleCount = _art.Batch.Submitted;
    }
}
