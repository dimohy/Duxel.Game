using System.Numerics;
using Duxel.Game;

internal static partial class Program
{
    private static void PhysicsTests()
    {
        var grid = new SpatialGrid(32);
        var result = new List<int>();
        grid.Set(1, new(-40, -36, 230, 90));
        grid.Set(2, new(122, 96, 15, 7));
        grid.Query(new(-30, -33, 150, 114), result);
        Check(result.SequenceEqual([1]), "Grid handles negative coordinates and deduplicates spanning bounds");
        grid.Set(1, new(140, 120, 4, 4));
        grid.Query(new(-30, -33, 150, 114), result);
        Check(result.Count == 0 && grid.Remove(1) && grid.Remove(2) && grid.OccupiedCells == 0, "Move and retire grid entries");
        for (int i = 0; i < 512 * 512; i++) grid.Set(i, new(i % 512 * 8, i / 512 * 8, 6, 6));
        grid.Query(new(2400, 160, 127, 127), result);
        Check(result.Count == 256 && grid.LastCandidates == 256, "Exact 16x16 selection in 262,144 entries");
        grid.Clear();
        Throws<ArgumentOutOfRangeException>(() => grid.Set(0, new(0, 0, float.MaxValue, 1)), "Bound grid iteration range");

        var circle = Body2D.Circle(new(0, 1), 3, 1);
        var box = Body2D.Box(new(0, 0), new(20, 8));
        Check(Collision2D.Intersect(circle, box, out var normal, out var depth) && normal == -Vector2.UnitY && depth == 6,
            "Contained circle chooses nearest escape face");
        circle.Position = new(12, 6);
        Check(Collision2D.Intersect(box, circle, out normal, out depth)
            && Vector2.Distance(normal, Vector2.Normalize(Vector2.One)) < .0001f && Math.Abs(depth - .171573) < .0001f,
            "Circle versus a corner uses radial distance");
        circle.Position = new(12.5f, 6.5f);
        Check(!Collision2D.Intersect(box, circle, out _, out _), "Exclude circular corner false positives");
        var angle = MathF.PI / 4;
        var obb = Body2D.Box(default, new(12, 1), angle: angle);
        var second = Body2D.Box(new(0, 2), new(12, 1), angle: angle);
        Check(!Collision2D.Intersect(obb, second, out _, out _), "Separating axis rejects rotated boxes with overlapping bounds");
        second.Angle = -angle;
        Check(Collision2D.Intersect(obb, second, out _, out _), "Crossing oriented boxes overlap");

        var world = new PhysicsWorld2D();
        var a = world.Add(Body2D.Circle(new(-1, 0), 1, 1));
        var b = world.Add(Body2D.Circle(new(1, 0), 1, 3));
        a.Restitution = b.Restitution = 1;
        a.Velocity = new(4, 0);
        world.Step(.01f);
        Check(a.Velocity.X == -2 && b.Velocity.X == 2 && world.Contacts.Length == 1
            && world.Contacts[0].Phase == ContactPhase.Enter && world.Contacts[0].ApproachSpeed == 4,
            "Elastic collision conserves linear momentum and energy across unequal masses");
        world.Step(.01f);
        Check(world.Contacts.Length == 1 && world.Contacts[0].Phase == ContactPhase.Exit, "Contact exits exactly once");
        world.Step(.01f);
        Check(world.Contacts.Length == 0 && world.Remove(b), "No stale exit after separation");
        Throws<InvalidOperationException>(() => new PhysicsWorld2D().Add(a), "Enforce single world ownership");
        a.Mask = 2;
        a.Position = a.Velocity = default;
        var sensor = world.Add(Body2D.Box(default, new(5, 4)));
        sensor.IsSensor = true;
        world.Step(.01f);
        Check(world.Contacts.IsEmpty, "Layer masks exclude pairs");
        sensor.Layer = 2;
        world.Step(.01f, 5);
        Check(world.Contacts.Length == 1 && world.Contacts[0].Other(a) == sensor && a.Position == Vector2.Zero,
            "One sensor event per tick without physical response");
        world.Step(.01f);
        Check(world.Contacts[0].Phase == ContactPhase.Stay, "Sensor stays occupied");
        sensor.Enabled = false;
        world.Step(.01f);
        Check(world.Contacts[0].Phase == ContactPhase.Exit, "Disabled sensor reports exit");

        var ramp = new PhysicsWorld2D { Gravity = new(0, 500) };
        var ball = ramp.Add(Body2D.Circle(new(0, -6), 2, 1));
        var wall = ramp.Add(Body2D.Box(default, new(80, 4), angle: .38f));
        ball.Restitution = wall.Restitution = .9f;
        for (int i = 0; i < 20 && ramp.Contacts.IsEmpty; i++) ramp.Step(1f / 120, 2);
        Check(ball.Velocity.X > 10 && ball.Velocity.Y < -10 && wall.Position == Vector2.Zero, "Deflect from inclined static rail");
        var floor = new PhysicsWorld2D { Gravity = new(0, 600) };
        var crate = floor.Add(Body2D.Box(new(0, -2), new(2), 2));
        crate.Velocity = new(8, 0);
        crate.Restitution = 0;
        floor.Add(Body2D.Box(default, new(90, 2)));
        for (int i = 0; i < 50; i++) floor.Step(1f / 120);
        Check(crate.Velocity.Length() < .001f && MathF.Abs(crate.Position.Y + 2) < .001f, "Friction settles a sliding box");
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) floor.Step(1f / 120);
        Check(bytes == GC.GetAllocatedBytesForCurrentThread(), "Steady contact solver allocates nothing");
        for (int i = 0; i < 2000; i++) floor.Add(Body2D.Box(new(300 + 200 * i, 0), new(16)));
        floor.Step(1f / 120);
        Check(floor.PairTests == 1, "Broad phase excludes 2000 distant bodies");
    }
}
