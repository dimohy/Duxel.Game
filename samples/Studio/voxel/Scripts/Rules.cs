using Duxel.Game;

public sealed partial class Game
{
    private readonly record struct Change(VoxelCoord Cell, byte Before, byte After);
    private readonly Stack<Change> _undo = [], _redo = [];
    private string SaveFile => Path.Combine(SaveDirectory, "Harbor.dxv");
    private static GameTouchButton[] RuleButtons => [new("Undo", GameButtons.Undo), new("Redo", GameButtons.Redo)];
    private const string TouchHelp = "Tap to remove. Hold to place.";
    private string Help => "Left  Remove     •     Right  Place     •     Z / Y  Undo / Redo";
    private float Night => 0;

    private bool UpdateRules(GameInput input)
    {
        if (input.WasPressed(GameButtons.Undo)) History(_undo, _redo, true);
        if (input.WasPressed(GameButtons.Redo)) History(_redo, _undo, false);
        return true;
    }

    private void Edit(VoxelCoord cell, byte material)
    {
        var change = new Change(cell, _world[cell], material);
        if (_world.Set(cell, material))
        {
            _undo.Push(change);
            _redo.Clear();
            _hit = null;
        }
    }

    private void History(Stack<Change> from, Stack<Change> to, bool undo)
    {
        if (!from.TryPeek(out var change)) return;
        byte value = undo ? change.Before : change.After;
        if (Obstructed(change.Cell, value)) { Notice("Step aside to restore this block"); return; }
        _world[change.Cell] = value;
        to.Push(from.Pop());
        Notice(undo ? "Edit undone" : "Edit restored");
    }

    private void WriteWorld(Stream stream) => _world.Save(stream);

    private void ReadRules(Stream stream, VoxelWorld restored)
    {
        _undo.Clear();
        _redo.Clear();
    }

    private void ObserveRules(IDictionary<string, double> state) => state["edits"] = _undo.Count;
}
