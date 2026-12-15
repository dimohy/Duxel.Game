using Duxel.Core;
using Duxel.Game;
using System.Numerics;

// Complete the circuit from the sun on the left to the lamp on the right.
public sealed partial class Game : GameScript
{
    public const int Columns = 5, Rows = 4;
    private const int North = 1, East = 2, South = 4, West = 8;
    private const int StartCell = Columns, EndCell = Columns * 2 - 1;
    private readonly int[] _tiles =
    [
        East | South, West | South, East | West, South | West, South | West,
        West | East, North | West, West | South, North | West, North | South,
        South | East, North | South, East | North, West | South, North | South,
        North | East, West | North, North | East, West | North, West | East
    ];
    private readonly bool[] _powered = new bool[Columns * Rows];
    private int[] _initial = null!;
    private GameObject _selector = null!;
    private int _moves, _count;
    private float _time;
    private bool _won;
    private int Selected => Math.Clamp((int)_selector.Transform.Position.X, 0, Columns - 1) +
        Columns * Math.Clamp((int)_selector.Transform.Position.Y, 0, Rows - 1);

    public override void Start()
    {
        Input.Touch.Layout = new([new("Rotate", GameButtons.Primary), new("Reset", GameButtons.Reset)], movement: false);
        _selector = Scene.Find("Selector") ?? throw new InvalidDataException("The scene needs a Selector.");
        _initial = (int[])_tiles.Clone();
        Connect();
    }

    private void Connect()
    {
        Array.Clear(_powered);
        Span<int> queue = stackalloc int[_tiles.Length];
        int head = 0;
        _count = 0;
        if ((_tiles[StartCell] & West) != 0)
        {
            _powered[StartCell] = true;
            queue[_count++] = StartCell;
        }
        ReadOnlySpan<int> offsets = [-Columns, 1, Columns, -1];
        while (head < _count)
        {
            int current = queue[head++];
            for (int dir = 0; dir < 4; dir++)
            {
                int next = current + offsets[dir];
                if ((uint)next >= _tiles.Length || _powered[next] ||
                    (dir == 1 && current % Columns == Columns - 1) || (dir == 3 && current % Columns == 0)) continue;
                if ((_tiles[current] & (1 << dir)) == 0 || (_tiles[next] & (1 << ((dir + 2) % 4))) == 0) continue;
                _powered[next] = true;
                queue[_count++] = next;
            }
        }
        _won = _powered[EndCell] && (_tiles[EndCell] & East) != 0;
    }

    public override bool Update(GameTick tick, GameInput input)
    {
        _time = (float)tick.TimeSeconds;
        if (input.WasPressed(GameButtons.Reset))
        {
            _initial.CopyTo(_tiles, 0);
            _selector.Transform = Document.Entities.First(n => n.Name == "Selector").Transform.Plane;
            _moves = 0;
            Connect();
            return true;
        }
        if (_won) return true;
        bool rotate = input.WasPressed(GameButtons.Primary);
        if (input.Inside && input.WasPressed(GameButtons.Pointer))
        {
            var (corner, size) = Layout();
            var p = (input.Pointer - corner) / size;
            var cell = new Vector2(MathF.Floor(p.X), MathF.Floor(p.Y));
            if (cell.X >= 0 && cell.X < Columns && cell.Y >= 0 && cell.Y < Rows)
            {
                _selector.Transform = new(cell);
                rotate = true;
            }
        }
        if (rotate)
        {
            int i = Selected;
            _tiles[i] = ((_tiles[i] << 1) & 15) | (_tiles[i] >> 3);
            _moves++;
            Connect();
        }
        return true;
    }

    public override void Observe(IDictionary<string, double> state)
    {
        state["turns"] = _moves;
        state["selected"] = Selected;
        state["powered"] = _count;
        state["won"] = _won ? 1 : 0;
    }
}
