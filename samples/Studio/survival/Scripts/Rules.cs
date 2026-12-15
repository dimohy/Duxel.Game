using Duxel.Game;

// Repair the sea wall, then keep the lighthouse alight until the rescue boat arrives.
public sealed partial class Game
{
    private const int Dusk = 90 * 60, Dawn = 120 * 60, Burn = 10 * 60, Required = 3;
    private const int SaveVersion = 1;
    private HashSet<VoxelCoord> _wall = [];
    private int _stock, _time;
    private bool _lost;
    private bool Won => _time == Dawn;
    private string SaveFile => Path.Combine(SaveDirectory, "Watch.sav");
    private static GameTouchButton[] RuleButtons => [new("Sunset", GameButtons.Pause)];
    private const string TouchHelp = "Tap to gather. Hold to build.";
    private string Help => "Left  Gather     •     Right  Build     •     R  Reset view";
    private float Night => Math.Clamp(Math.Min(_time - Dusk + 600, Dawn - _time) / 600f, 0, 1);

    private bool UpdateRules(GameInput input)
    {
        if (_lost || Won)
        {
            if (input.WasPressed(GameButtons.Reset))
            {
                using var file = File.OpenRead(Path.Combine(AssetDirectory, "World.dxv"));
                _world = VoxelWorld.Load(file);
                _time = _stock = _choice = 0;
                _wall.Clear();
                _lost = false;
                _hit = null;
                _until = 0;
                Home();
            }
            return false;
        }

        if (input.WasPressed(GameButtons.Pause) && _time < Dusk - 600)
        {
            if (_wall.Count >= Required && _stock >= 3) _time = Dusk - 601;
            else Notice("Build 3 blocks and keep 3 supplies first");
        }
        _time++;
        if (_time == Dusk - 600) Notice("Dusk in 10 seconds");
        if (_time >= Dusk && !Won)
        {
            bool burn = (_time - Dusk) % Burn == 0;
            if (_wall.Count < Required || (burn && _stock == 0))
            {
                _lost = true;
                return false;
            }
            if (burn)
            {
                _stock--;
                Notice("Beacon lit   /   1 supply used");
            }
        }
        return !Won;
    }

    private void Edit(VoxelCoord cell, byte material)
    {
        if (material != 0 && _stock == 0) { Notice("Gather a block first"); return; }
        if (material == 0 && _time >= Dusk && _wall.Count == Required && _wall.Contains(cell))
        {
            Notice("Keep the wall standing until dawn");
            return;
        }
        if (!_world.Set(cell, material)) return;
        if (material == 0)
        {
            _wall.Remove(cell);
            _stock++;
        }
        else
        {
            _wall.Add(cell);
            _stock--;
        }
        _hit = null;
    }

    private void WriteWorld(Stream stream)
    {
        _world.Save(stream);
        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(SaveVersion);
        writer.Write(_time);
        writer.Write(_stock);
        writer.Write(_wall.Count);
        foreach (var block in _wall)
        {
            writer.Write(block.X);
            writer.Write(block.Y);
            writer.Write(block.Z);
        }
    }

    private void ReadRules(Stream stream, VoxelWorld restored)
    {
        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        if (reader.ReadInt32() != SaveVersion) throw new InvalidDataException("Unknown watch save.");
        int time = reader.ReadInt32(), stock = reader.ReadInt32(), count = reader.ReadInt32();
        if (time is < 0 or >= Dawn || stock < 0 || stock > time || count < 0 || count > time ||
            count > restored.BlockCount || (time >= Dusk && count < Required) || stream.Length - stream.Position != count * 12L)
            throw new InvalidDataException("Invalid survival state.");
        HashSet<VoxelCoord> wall = [];
        for (int i = 0; i < count; i++)
        {
            var cell = new VoxelCoord(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
            if (restored[cell] == 0 || !wall.Add(cell)) throw new InvalidDataException("Invalid wall.");
        }
        _time = time;
        _stock = stock;
        _wall = wall;
        _lost = false;
        Home();
    }

    private void ObserveRules(IDictionary<string, double> state)
    {
        state["supplies"] = _stock;
        state["wall"] = _wall.Count;
        state["elapsed"] = _time;
        state["night"] = _time >= Dusk && !Won ? 1 : 0;
        state["won"] = Won ? 1 : 0;
        state["lost"] = _lost ? 1 : 0;
    }
}
