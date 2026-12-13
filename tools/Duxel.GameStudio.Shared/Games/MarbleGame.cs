using System.Collections.Immutable;
using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;

namespace Duxel.GameStudio;

public static partial class StudioScenes
{
    private static SceneDocument Marble()
    {
        var nodes = ImmutableArray.CreateBuilder<SceneNode>();
        void Place(string name, string kind, float x, float y) => nodes.Add(Prop(name, kind, new(x, y)));
        void Rail(string name, float x, float y, float width, float height, float angle = 0)
        {
            var rail = Prop(name, "Rail", new(x, y));
            nodes.Add(rail with
            {
                Transform = rail.Transform with { Rotation = new(0, 0, angle) },
                Size = new(width, height), Collider = new(width, height)
            });
        }

        Place("Pearl", "Orb", 118, 153);
        Place("Zenith", "Nova", 522, 153);
        Place("Equinox", "Nova", 582, 330);
        Place("Solstice", "Nova", 403, 511);
        Place("Observatory", "Gate", 829, 512);
        Place("Abyss", "Void", 351, 107);
        Place("Eclipse", "Void", 422, 375);
        Place("Drift", "Void", 638, 468);
        Place("Polaris", "Bumper", 217, 205);
        Place("Altair", "Bumper", 696, 119);
        Place("Antares", "Bumper", 251, 284);
        Place("Vega", "Bumper", 801, 381);
        Place("Sirius", "Bumper", 231, 516);
        Place("Arcturus", "Bumper", 551, 554);
        Place("Crater", "Moon", 119, 310);
        Place("North stud", "Pin", 853, 119);
        Place("South stud", "Pin", 106, 553);
        Place("Twin east", "Pin", 731, 288);
        Place("Twin west", "Pin", 681, 288);
        Rail("Northern rim", 480, 66, 888, 18);
        Rail("Southern rim", 480, 592, 888, 18);
        Rail("Western rim", 44, 329, 18, 510);
        Rail("Eastern rim", 916, 329, 18, 510);
        Rail("North arc", 294, 242, 494, 20);
        Rail("North spur", 608, 227, 151, 20, -12);
        Rail("South arc", 666, 418, 494, 20);
        Rail("South spur", 351, 430, 151, 20, -10);
        Rail("Slingshot", 878, 204, 94, 19, -53);
        Rail("Perigee", 79, 440, 90, 19, -52);
        return new("Starfall Circuit", nodes.ToImmutable()) { Template = "Marble" };
    }
}

public sealed class MarbleGame : StudioGame
{
    private readonly PhysicsWorld2D _world = new(96);
    private readonly Dictionary<Body2D, int> _nodes = new();
    private readonly Body2D?[] _bodies;
    private readonly int _player = -1;
    private readonly double[] _hits;
    private readonly Layer _board = new();
    private readonly Dictionary<int, Layer> _scenery = [];
    private readonly (Matrix3x2 World, bool Hot)[] _appearance;
    private readonly Vector2[] _trail = new Vector2[24];
    private int _head;
    private int _marbles, _gates;
    public Vector2 Position => _player >= 0 ? _bodies[_player]!.Position : Center;
    public Vector2 Velocity => _player >= 0 ? _bodies[_player]!.Velocity : default;
    public int Stars { get; private set; }
    public int Total { get; }
    public override string Objective => Lost ? "Lost in the void" : Won ? "Constellation complete!"
        : Stars == Total ? "Roll into the open gate" : $"Collect stars     {Stars} / {Total}";
    public override string Controls => "Tilt   WASD / arrows / drag       Brake   Space";
    public static bool RoundCollider(string kind) => kind is "Orb" or "Nova" or "Void" or "Gate" or "Bumper" or "Pin";

    public MarbleGame(SceneDocument doc) : base(doc)
    {
        _bodies = new Body2D[Transforms.Length];
        _hits = new double[_bodies.Length];
        _appearance = new (Matrix3x2, bool)[_bodies.Length];
        Array.Fill(_hits, -100);
        for (int i = 0; i < Transforms.Length; i++)
        {
            var item = doc.Entities[i];
            if (!item.Visible || item.Collider is not { } bounds) continue;
            var m = Transforms[i];
            var size = bounds * new Vector2(new Vector2(m.M11, m.M12).Length(), new Vector2(m.M21, m.M22).Length());
            bool orb = item.Kind == "Orb";
            if (orb) { _player = i; _marbles++; }
            if (item.Kind == "Nova") Total++;
            if (item.Kind == "Gate") _gates++;
            var body = RoundCollider(item.Kind)
                ? Body2D.Circle(m.Translation, MathF.Min(size.X, size.Y) * .5f, orb ? 1 : 0)
                : Body2D.Box(m.Translation, size, angle: MathF.Atan2(m.M12, m.M11));
            body.Restitution = item.Kind switch { "Bumper" or "Orb" => .93f, "Pin" => .77f, _ => .46f };
            body.Friction = .13f;
            body.IsSensor = item.Kind is "Nova" or "Void" or "Gate";
            _nodes.Add(body, i);
            _bodies[i] = _world.Add(body);
        }
        Array.Fill(_trail, Position);
    }

    public override void ValidatePlay()
    {
        if (_marbles != 1 || _gates == 0)
            throw new InvalidDataException("Starfall requires one visible Orb and at least one Gate with colliders.");
    }

    public override bool Update(GameTick time, GameInput input)
    {
        if (Won || Lost) return false;
        var ball = _bodies[_player]!;
        var move = input.Move;
        if (input.Inside && input.IsDown(GameButtons.Pointer))
        {
            var delta = WorldPointer(input) - ball.Position;
            move = delta / MathF.Max(75, delta.Length());
        }
        ball.LinearDrag = input.IsDown(GameButtons.Primary) ? 14 : 2.5f;
        _world.Gravity = move * 775;
        _world.Step(time.DeltaSeconds, 2);
        Seconds = (double)(time.Index + 1) / time.Rate;
        Transforms[_player].Translation = ball.Position;
        _trail[_head] = ball.Position;
        _head = (_head + 1) % _trail.Length;
        bool atGate = false;
        foreach (var contact in _world.Contacts)
        {
            if (contact.Phase == ContactPhase.Exit || contact.Other(ball) is not { } other) continue;
            int i = _nodes[other];
            var node = Document.Entities[i];
            switch (node.Kind)
            {
                case "Nova":
                    other.Enabled = false;
                    Stars++;
                    _hits[i] = Seconds;
                    Sound?.Invoke(node.Sound ?? "Chime", .95f + Stars * .18f);
                    break;
                case "Gate": atGate = true; break;
                case "Void": Lost = true; break;
                default:
                    if (contact.Phase == ContactPhase.Enter && contact.ApproachSpeed > 55)
                    {
                        _hits[i] = Seconds;
                        Sound?.Invoke(node.Sound ?? "Bounce", Math.Clamp(contact.ApproachSpeed / 160, .55f, 2.1f));
                    }
                    break;
            }
        }
        if (Position.X is < -20 or > 980 || Position.Y is < -20 or > 660) Lost = true;
        Won = !Lost && atGate && Stars == Total;
        if (Won || Lost) Sound?.Invoke(Won ? "Win" : "Lose", 1);
        return !Won && !Lost;
    }

    public override void Draw(StudioCanvas graphics, bool playing)
    {
        var ink = new OrbitArt(graphics, Camera, (float)Seconds);
        if (_board.Begin(graphics.Ui, Camera))
        {
            try { ink.Board(); }
            finally { graphics.Ui.EndLayer(); }
        }
        ink.Stars();
        VisibleCount = 0;
        for (int i = 0; i < _bodies.Length; i++)
        {
            var node = Document.Entities[i];
            if (!node.Visible || i == _player) continue;
            if (Stationary(node))
            {
                i = DrawScenery(graphics.Ui, ink, i) - 1;
                continue;
            }
            if (_bodies[i]?.Enabled == false)
            {
                ink.Burst(Transforms[i].Translation, (float)(Seconds - _hits[i]));
                continue;
            }
            ink.Draw(node, Transforms[i], Stars == Total, Seconds - _hits[i] < .15);
            VisibleCount++;
        }
        if (_player >= 0)
        {
            if (playing) ink.Trail(_trail, _head);
            ink.Draw(Document.Entities[_player], Transforms[_player], false, false);
            VisibleCount++;
        }
        DrawAtmosphere(graphics);
    }

    // Preserve painter order around animated nodes and custom textures. A flash,
    // a changed parent transform or scrubbing a key invalidates only its run.
    private static bool Stationary(SceneNode node) => node.Texture == null &&
        node.Kind is "Rail" or "Pin" or "Moon" or "Bumper";

    private int DrawScenery(UiImmediateContext ui, OrbitArt ink, int first)
    {
        if (!_scenery.TryGetValue(first, out var layer)) _scenery.Add(first, layer = new());
        int end = first;
        for (; end < _bodies.Length && Stationary(Document.Entities[end]); end++)
        {
            if (!Document.Entities[end].Visible) continue;
            var current = (Transforms[end], Seconds - _hits[end] < .15);
            if (_appearance[end] != current)
            {
                _appearance[end] = current;
                layer.Version++;
            }
            VisibleCount++;
        }
        if (layer.Begin(ui, Camera))
        {
            try
            {
                for (int i = first; i < end; i++)
                    if (Document.Entities[i].Visible)
                        ink.Draw(Document.Entities[i], _appearance[i].World, false, _appearance[i].Hot);
            }
            finally { ui.EndLayer(); }
        }
        return end;
    }

    private sealed class Layer : IDisposable
    {
        private static long _sequence;
        private readonly string _id = $"orbit/{Interlocked.Increment(ref _sequence)}";
        private UiImmediateContext? _owner;
        private UiCamera2D _view;
        internal long Version;

        internal bool Begin(UiImmediateContext ui, UiCamera2D camera)
        {
            if (!ReferenceEquals(_owner, ui))
            {
                _owner?.RemoveLayer(_id);
                _owner = ui;
            }
            if (_view.Viewport != camera.Viewport || _view.Center != camera.Center || _view.Zoom != camera.Zoom)
            {
                _view = camera;
                Version++;
            }
            var options = new UiLayerOptions(false, 1, default) { ContentVersion = Version, FontAtlasIndependent = true };
            if (ui.TryReplayLayer(_id, options)) return false;
            if (ui.BeginLayer(_id, options)) return true;
            ui.EndLayer();
            return false;
        }

        public void Dispose() => _owner?.RemoveLayer(_id);
    }

    public override void Dispose()
    {
        _board.Dispose();
        foreach (var layer in _scenery.Values) layer.Dispose();
    }
}
