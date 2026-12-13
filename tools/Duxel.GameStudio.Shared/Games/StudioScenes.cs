using System.Collections.Immutable;
using System.Numerics;
using Duxel.Game.Content;

namespace Duxel.GameStudio;

public static partial class StudioScenes
{
    public static readonly string[] Templates = ["Grove", "Marble", "City", "Windpost", "Canvas"];
    public static SceneDocument New(string template) => template switch
    {
        "Grove" => Grove(),
        "Marble" => Marble(),
        "City" => City(),
        "Windpost" => Windpost(),
        "Canvas" => new SceneDocument("Untitled", []),
        _ => throw new ArgumentException($"Unknown scene template '{template}'.")
    };

    public static SceneNode Prop(string name, string kind, Vector2 center)
    {
        var prop = new SceneNode(name, kind, new Pose(new(center, 0)));
        return kind switch
        {
            "Road" or "Plaza" or "Home" or "Park" or "Solar" or "Tower" or "Shop" => prop with { Size = new(64, 32) },
            "Orb" => prop with { Size = new(32), Collider = new(32) },
            "Rail" => prop with { Size = new(138, 20), Collider = new(138, 20) },
            "Bumper" => prop with { Size = new(53), Collider = new(53) },
            "Nova" => prop with { Size = new(41), Collider = new(27) },
            "Void" => prop with { Size = new(50), Collider = new(18) },
            "Gate" => prop with { Size = new(72), Collider = new(32) },
            "Pin" => prop with { Size = new(22), Collider = new(22) },
            "Moon" => prop with { Size = new(50) },
            "Scout" => prop with { Size = new(44), Behavior = "Walk" },
            "Beacon" => prop with { Size = new(36) },
            "Pine" => prop with { Size = new(84, 104), Collider = new(32, 28) },
            "Maple" => prop with { Size = new(102, 108), Collider = new(34, 28) },
            "Stone" => prop with { Size = new(54, 44), Collider = new(38, 26) },
            "Cabin" => prop with { Size = new(132, 128) },
            "Sign" => prop with { Size = new(44) },
            "Flower" => prop with { Size = new(34) },
            _ => prop with { Size = new(52) }
        };
    }

    private static SceneDocument Grove()
    {
        var nodes = ImmutableArray.CreateBuilder<SceneNode>();
        void Add(string name, string kind, float x, float y) => nodes.Add(Prop(name, kind, new(x, y)));
        Add("Pip", "Scout", 368, 320);
        Add("Wayfarer lodge", "Cabin", 224, 262);
        Add("Crossing", "Sign", 405, 183);
        Add("Brook", "Beacon", 336, 144);
        Add("Hilltop", "Beacon", 784, 176);
        Add("Orchard", "Beacon", 688, 496);
        Add("Meadow", "Beacon", 208, 496);
        Add("Windfall", "Maple", 118, 205);
        Add("Evergreen", "Pine", 262, 110);
        Add("Cedar", "Pine", 308, 92);
        Add("Copper", "Maple", 620, 287);
        Add("Forest", "Pine", 822, 345);
        Add("Fern", "Pine", 751, 380);
        Add("Boulder", "Stone", 383, 412);
        Add("Pebble", "Stone", 596, 388);
        Add("Spruce", "Pine", 254, 415);
        Add("Juniper", "Pine", 141, 392);
        Add("Aspen", "Maple", 319, 526);
        Add("Harvest", "Maple", 803, 523);
        Add("Willow", "Pine", 630, 92);
        Add("Morning star", "Flower", 156, 312);
        Add("Heather", "Flower", 664, 352);
        var spark = Prop("Firefly", "Spark", new(182, 198)) with { Size = new(15) };
        nodes.Add(spark.SetKey(0, spark.Transform).SetKey(2, new(new(268, 184, 0))).SetKey(4, spark.Transform));
        return new("Lantern Grove", nodes.ToImmutable()) { Template = "Grove" };
    }
}
