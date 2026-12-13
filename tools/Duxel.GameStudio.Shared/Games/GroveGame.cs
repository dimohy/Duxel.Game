using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;

namespace Duxel.GameStudio;

/// <summary>Collect the four beacons across the river, then return to the lodge.</summary>
public sealed class GroveGame : StudioGame
{
    private readonly GameScene _world;
    private readonly TileMap _ground = new(30, 20, 32,
        [default, new(default, default, true), default, default]);
    private readonly int _scout, _lodge;
    private readonly bool[] _collected;
    private readonly bool _adventure;
    private readonly int[] _order;
    private readonly IComparer<int> _depth;
    private GroveLights? _lights;
    private Vector2 _pickup;
    private double _pickupTime;
    public int Total { get; }
    public int Lit { get; private set; }
    public bool Moving { get; private set; }
    public bool FacingLeft { get; private set; }
    public Vector2 Player => _scout >= 0 ? Transforms[_scout].Translation : Center;
    public override float PlayZoom => _adventure ? 1.45f : 1;
    public override Vector2 CameraFocus => _adventure
        ? Vector2.Clamp(Player, new(320, 220), new(640, 420)) : Center;
    public override string Controls => "WASD / arrows   Move      Space   Run";
    public override string Objective => !_adventure ? Document.Name : Won ? "Home at last!"
        : Lit == Total ? "Return to the lodge" : $"Beacon lights    {Lit} / {Total}";

    public GroveGame(SceneDocument document) : base(document)
    {
        _adventure = document.Template == "Grove";
        _scout = _lodge = -1;
        _collected = new bool[Transforms.Length];
        _order = Enumerable.Range(0, Transforms.Length).ToArray();
        _depth = Comparer<int>.Create((left, right) =>
        {
            float Bottom(int i) => Transforms[i].M32 + Document.Entities[i].Size.Y * .32f;
            var order = Bottom(left).CompareTo(Bottom(right));
            return order != 0 ? order : left.CompareTo(right);
        });
        for (int i = 0; i < Transforms.Length; i++)
        {
            var node = document.Entities[i];
            if (!node.Visible) continue;
            if (node.Behavior == "Walk" && _scout < 0) _scout = i;
            if (node.Kind == "Cabin" && _lodge < 0) _lodge = i;
            if (node.Kind == "Beacon") ++Total;
        }

        if (_adventure)
        {
            for (int y = 0; y < _ground.Rows; y++)
            for (int x = 0; x < _ground.Columns; x++)
            {
                int stream = River(y);
                bool water = x >= stream && x < stream + 3;
                bool crossing = y is 5 or 6 or 13 or 14;
                bool trail = (crossing && x is >= 6 and <= 24) || (x is 10 or 11 or 21 or 22 && y is >= 5 and <= 14)
                    || (x is >= 6 and <= 11 && y is 9 or 10);
                _ground[x, y] = water ? crossing ? 2 : 1 : trail ? 3 : 0;
            }
        }
        _world = document.Instantiate(new Dictionary<string, Func<SceneNode, GameBehavior>>
        {
            ["Walk"] = _ => new Walker(this),
            ["Spin"] = _ => new Spinner()
        });
        for (int i = 0; i < Transforms.Length; i++)
            _world.Objects[i].Transform = document.Entities[i].Sample(0).Plane;
    }

    public static int River(int row) => 14 + (int)MathF.Round(MathF.Sin(row * .42f) * 1.45f);

    public override void ValidatePlay()
    {
        if (!_adventure) return;
        if (_scout < 0 || Document.Entities[_scout].Parent != null ||
            Document.Entities.Count(node => node.Visible && node.Behavior == "Walk") != 1)
            throw new InvalidDataException("Lantern Grove needs one visible character with Walk and no parent.");
        if (_lodge < 0 || Total == 0)
            throw new InvalidDataException("Place a visible Cabin and at least one Beacon to complete the route.");
    }

    private sealed class Walker(GroveGame game) : GameBehavior
    {
        public override void Update(GameObject entity, GameTick tick, GameInput input)
        {
            var delta = input.Move * ((input.IsDown(GameButtons.Primary) ? 220f : 138f) * tick.DeltaSeconds);
            var position = entity.Transform.Position;
            var target = position + delta;
            if (game._adventure && entity.Parent == null)
            {
                position = Vector2.Clamp(position, new(10), game._ground.Size - new Vector2(10));
                target = game._ground.Move(position, new(10), delta);
                // Trunks and stones use centered box colliders. Resolve each axis independently.
                for (int i = 0; i < game.Transforms.Length; i++)
                {
                    var node = game.Document.Entities[i];
                    if (!node.Visible || node.Name == entity.Name || node.Collider is not { } size) continue;
                    var m = game.Transforms[i];
                    var extent = new Vector2(MathF.Abs(m.M11) * size.X + MathF.Abs(m.M21) * size.Y,
                        MathF.Abs(m.M12) * size.X + MathF.Abs(m.M22) * size.Y) * .5f + new Vector2(10);
                    var a = position - m.Translation;
                    var b = target - m.Translation;
                    if (MathF.Abs(b.X) < extent.X && MathF.Abs(a.Y) < extent.Y && MathF.Abs(a.X) >= extent.X)
                        target.X = position.X;
                    if (MathF.Abs(b.Y) < extent.Y && MathF.Abs(target.X - m.M31) < extent.X && MathF.Abs(a.Y) >= extent.Y)
                        target.Y = position.Y;
                }
            }
            if (game._scout >= 0 && game.Document.Entities[game._scout].Name == entity.Name)
            {
                game.Moving = target != position;
                if (delta.X != 0) game.FacingLeft = delta.X < 0;
            }
            entity.Transform = entity.Transform with { Position = target };
        }
    }

    private sealed class Spinner : GameBehavior
    {
        public override void Update(GameObject entity, GameTick tick, GameInput input) =>
            entity.Transform = entity.Transform with { Rotation = entity.Transform.Rotation + tick.DeltaSeconds };
    }

    public override bool Update(GameTick time, GameInput input)
    {
        float previous = (float)(Seconds % Document.Duration);
        Seconds = (double)(time.Index + 1) / time.Rate;
        float current = (float)(Seconds % Document.Duration);
        for (int i = 0; i < Transforms.Length; i++)
        {
            var node = Document.Entities[i];
            if (node.Keys.IsEmpty) continue;
            var obj = _world.Objects[i];
            var to = node.Sample(current).Plane;
            if (obj.Behavior == null) { obj.Transform = to; continue; }
            // Apply only animation deltas so that user motion and scripted rotation persist.
            var from = node.Sample(previous).Plane;
            var pose = obj.Transform;
            obj.Transform = new(pose.Position + (to.Position - from.Position), pose.Rotation + (to.Rotation - from.Rotation),
                pose.Scale * (to.Scale / from.Scale));
        }
        _world.Update(time, input);
        for (int i = 0; i < Transforms.Length; i++) Transforms[i] = _world.Objects[i].WorldMatrix;
        if (!_adventure || _scout < 0) return true;
        for (int i = 0; i < Transforms.Length; i++)
        {
            var node = Document.Entities[i];
            if (node.Kind != "Beacon" || _collected[i] || !node.Visible ||
                Vector2.DistanceSquared(Player, Transforms[i].Translation) > 32 * 32) continue;
            _collected[i] = true;
            ++Lit;
            _pickup = Transforms[i].Translation;
            _pickupTime = Seconds;
            Sound?.Invoke(node.Sound ?? "Chime", 1 + Lit * .12f);
        }
        Won = _lodge >= 0 && Lit == Total && Vector2.DistanceSquared(Player, Transforms[_lodge].Translation) < 62 * 62;
        if (Won) Sound?.Invoke("Win", 1);
        return !Won;
    }

    public override void Draw(StudioCanvas graphics, bool playing)
    {
        int ground = _adventure ? graphics.GroveGround(_ground, Camera) : 0;
        if (_adventure && graphics.Ui.IsPresentationPass)
        {
            if (!Effects.Particles || Effects.ParticleCount == 0)
            {
                _lights?.Dispose();
                _lights = null;
            }
            else
            {
                _lights ??= new(graphics.Ui, _ground.Size, Effects);
                _lights.Draw(Camera, Seconds, Lit, _pickup, _pickupTime, Effects);
            }
        }
        graphics.Begin(Camera);
        if (_adventure) graphics.GroveDetails(_ground, (float)Seconds);
        else graphics.Grid(Camera, 32);

        Array.Sort(_order, _depth);
        foreach (int i in _order)
        {
            var node = Document.Entities[i];
            if (!node.Visible || _collected[i]) continue;
            graphics.Prop(node, Transforms[i], Seconds, i == _scout && Moving, i == _scout && FacingLeft);
        }
        VisibleCount = ground + graphics.End();
        DrawAtmosphere(graphics);
    }

    public override void Dispose()
    {
        _lights?.Dispose();
        _world.Dispose();
    }
}
