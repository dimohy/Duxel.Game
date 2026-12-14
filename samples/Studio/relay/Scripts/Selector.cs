using Duxel.Game;
using System.Numerics;

// Behavior names in scene.yaml are resolved to C# constructors at build time.
public sealed class Selector : GameBehavior
{
    public override void Update(GameObject entity, GameTick tick, GameInput input)
    {
        int x = (input.WasPressed(GameButtons.Right) ? 1 : 0) - (input.WasPressed(GameButtons.Left) ? 1 : 0);
        int y = (input.WasPressed(GameButtons.Down) ? 1 : 0) - (input.WasPressed(GameButtons.Up) ? 1 : 0);
        var p = entity.Transform.Position + new Vector2(x, y);
        entity.Transform = new(Vector2.Clamp(p, Vector2.Zero, new(Game.Columns - 1, Game.Rows - 1)));
    }
}
