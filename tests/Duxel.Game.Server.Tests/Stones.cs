using Duxel.Game.Server;
using Microsoft.Extensions.DependencyInjection;

/// <summary>Take one to three stones. Two players alternate until one takes the last stone.</summary>
public sealed class Stones : IServerGame
{
    private readonly Lock _gate = new();
    private readonly List<string> _players = [];
    private int _left = 15, _turn;
    public string Kind => "stones";
    public void Configure(GameInstance instance, IServiceCollection services) { }

    public ValueTask<byte[]> HandleAsync(GamePlayer player, byte command, byte[] body, CancellationToken ct)
    {
        lock (_gate)
        {
            if (command == 1)
            {
                if (body.Length != 1 || body[0] is < 1 or > 3 || body[0] > _left)
                    throw new GameError(400, "invalid_move");
                int index = _players.IndexOf(player.Id);
                if (index < 0 && _players.Count == _turn)
                {
                    index = _players.Count;
                    _players.Add(player.Id);
                }
                if (index != _turn) throw new GameError(409, "not_your_turn");
                _left -= body[0];
                if (_left > 0) _turn ^= 1;
            }
            else if (command != 2) throw new GameError(400, "unknown");
            return ValueTask.FromResult<byte[]>([(byte)_left, (byte)_turn]);
        }
    }
}
