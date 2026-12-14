using System.Text;
using Duxel.Game.Server;
using Microsoft.Extensions.DependencyInjection;

/// <summary>Take one to three stones. Two players alternate until one takes the last stone.</summary>
public sealed class Stones : IServerGame
{
    public string Kind => "stones";
    private GameDatabase _database = null!;
    public void Configure(GameInstance instance, IServiceCollection services) => _database = instance.Database;

    public ValueTask<byte[]> HandleAsync(GamePlayer player, byte command, byte[] body, CancellationToken ct)
    {
        static byte[] State(GameDataView data) => data.Get([1]) ?? [15, 0];
        if (command == 2) return ValueTask.FromResult(_database.Read(State));
        if (command != 1) throw new GameError(400, "unknown");
        return ValueTask.FromResult(_database.Update(0, data =>
        {
            byte[] state = State(data);
            if (body.Length != 1 || body[0] is < 1 or > 3 || body[0] > state[0])
                throw new GameError(400, "invalid_move");
            byte turn = state[1];
            byte[] id = Encoding.ASCII.GetBytes(player.Id);
            byte[] seat = [2, turn];
            if (data.Get(seat) is { } owner)
            {
                if (!owner.AsSpan().SequenceEqual(id)) throw new GameError(409, "not_your_turn");
            }
            else
            {
                byte[] opposite = [2, (byte)(turn ^ 1)];
                if (id.AsSpan().SequenceEqual(data.Get(opposite))) throw new GameError(409, "not_your_turn");
                data.Put(seat, id);
            }
            state[0] -= body[0];
            if (state[0] > 0) state[1] ^= 1;
            data.Put([1], state);
            return state;
        }));
    }
}
