using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;
using static System.MathF;

/// <summary>The sample's rig contract. Clothes deform on the Blender skeleton. The painted
/// accessories use the same pose. The body used to check the walk has a placeholder head and hands.</summary>
internal sealed class Walker
{
    private static readonly Matrix4x4 Path = Matrix4x4.CreateRotationY(-.034f) *
        Matrix4x4.CreateTranslation(-.354f, 0, 0);
    private readonly GltfMotion _motion;
    private readonly FilmPendulum _swing;
    private readonly FilmStrand[] _tails;
    public const int TailSegments = 16;
    private readonly double _speed;
    private const int LeadIn = 3;
    private readonly List<(UiMeshGeometry Mesh, FilmMaterial Response, uint Tint)> _outfit = [];
    private readonly int _root, _waist, _chest, _neck, _skull;
    private readonly Sockets _left, _right;
    private readonly record struct Sockets(int Shoulder, int Elbow, int Wrist, int Hip, int Knee, int Ankle, int Ball);

    public float Phase { get; private set; }
    public Vector3 TrackPosition => _motion.TrackPosition;
    public Vector3 Hip => Point(_root);
    public Vector3 Thigh(bool right) => Point((right ? _right : _left).Hip);
    public Vector3 Waist => Point(_waist);
    public Vector3 Chest => Point(_chest);
    public Vector3 Neck => Point(_neck);
    public Vector3 Head => Point(_skull);
    public Vector3 Shoulders => Vector3.Normalize(Point(_right.Shoulder) - Point(_left.Shoulder));
    public Vector3 Pelvis => Vector3.Normalize(Point(_right.Hip) - Point(_left.Hip));
    public ReadOnlySpan<Matrix4x4> Joints => _motion.Palette(0);
    public void DrawSkeleton(UiOffscreenSurface target, Camera3D camera) => _motion.DrawSkeleton(target, camera);

    public Walker(GltfModel model, uint coat, float speed, float wind, double duration)
    {
        if (model.SkinCount != 1 || model.Clips.Length != 1)
            throw new InvalidDataException("Use one skinned traveller with one baked walk cycle.");
        _motion = new(model, "spine");
        _root = model.FindNode("spine");
        _waist = model.FindNode("spine.001");
        _chest = model.FindNode("spine.003");
        _neck = model.FindNode("spine.004");
        _skull = model.FindNode("spine.006");
        Sockets Side(string side) => new(model.FindNode("upper_arm" + side), model.FindNode("forearm" + side),
            model.FindNode("hand" + side), model.FindNode("thigh" + side), model.FindNode("shin" + side),
            model.FindNode("foot" + side), model.FindNode("toe" + side));
        _left = Side(".L");
        _right = Side(".R");

        int suit = model.FindNode("Travelling clothes"), vest = model.FindNode("Torso");
        foreach (var part in model.Parts)
        {
            if (part.Node != suit && part.Node != vest) continue;
            if (part.Skin != 0 || part.Image >= 0)
                throw new InvalidDataException("Use the traveller's skinned, solid-color garments.");
            var type = part.MaterialName switch
            {
                "Linen" or "Weave" or "Bodice" => FilmMaterial.Fabric,
                "Trim" => FilmMaterial.Metal,
                "Skin" => FilmMaterial.Skin,
                "Belt" or "Hide" or "Sole" => FilmMaterial.Leather,
                _ => throw new InvalidDataException($"Unknown outfit material '{part.MaterialName}'.")
            };
            var c = part.Material.Color * 255;
            uint rgb = (uint)Round(c.X) << 16 | (uint)Round(c.Y) << 8 | (uint)Round(c.Z);
            _outfit.Add((part.Geometry, type, part.MaterialName == "Bodice" ? coat : rgb));
        }
        if (_outfit.Count == 0) throw new InvalidDataException("The traveller has no garments.");
        _speed = speed;

        // Begin before the shot so the lamp already responds to the arm on frame zero.
        const int rate = 120;
        var pivots = new Vector3[checked(1 + (int)Math.Ceiling((LeadIn + duration) * rate))];
        var anchors = new Vector3[pivots.Length];
        for (int i = 0; i < pivots.Length; i++)
        {
            Sample((double)i / rate - LeadIn);
            pivots[i] = Grip;
            anchors[i] = Neck;
        }
        _swing = new(pivots, rate, .253f, 4.7f);
        FilmStrand Tail(float length, float shift) => new(anchors, rate, length, TailSegments, 7.8f,
            (seconds, v) =>
            {
                float t = (float)seconds - LeadIn;
                float gust = 3.6f * t - 6.3f * v + shift;
                float breeze = 8.1f + 2.3f * Sin(1.86f * t - v) + 3.8f * Sin(gust);
                return new(-wind * breeze, Abs(wind) * (-.5f + 4.7f * Cos(gust)),
                    2.6f * speed + Abs(wind) * (1.2f + 1.85f * Sin(gust - .7f)));
            });
        _tails = [Tail(.85f, 0), Tail(.57f, 1.05f)];
        Sample(0);
    }

    public void Tail(int index, double seconds, Span<Vector3> points) =>
        _tails[index].Sample(seconds + LeadIn, points);

    // Slow down during the glance at the fox, then resume the original cadence.
    // The same monotone map drives the joints, ground travel and sound cues.
    private double ClipTime(double time)
    {
        double u = Math.Clamp((time - 3.1) / 3.8, 0, 1);
        return _speed * (time - .48 * u * u * (3 - 2 * u));
    }

    public double FootstepTime(double clip)
    {
        if (_speed == 0) throw new InvalidOperationException("A stationary traveller has no footsteps.");
        double lo = clip / _speed, hi = lo + .48;
        for (int i = 0; i < 24; i++)
        {
            double mid = (lo + hi) * .5;
            if (ClipTime(mid) < clip) lo = mid;
            else hi = mid;
        }
        return (lo + hi) * .5;
    }

    public float Sample(double time)
    {
        double seconds = ClipTime(time);
        SampleClip(seconds);
        return (float)(-_motion.Displacement.Z * seconds / _motion.Period);
    }

    private void SampleClip(double seconds)
    {
        _motion.Sample(seconds, Path);
        Phase = (float)(Math.Tau * seconds / _motion.Period);
    }

    public void Dress(FilmMeshBuilder builder)
    {
        foreach (var (mesh, response, tint) in _outfit)
        {
            builder.Material = response;
            builder.Append(mesh, tint);
        }
    }

    private Vector3 Point(int node) => _motion.Node(node).Translation;

    public (Vector3 Wrist, Vector3 Palm) Hand(bool right)
    {
        var s = right ? _right : _left;
        var wrist = Point(s.Wrist);
        return (wrist, wrist + Vector3.Normalize(wrist - Point(s.Elbow)) * .036f);
    }

    public Vector3 Grip => Hand(true).Palm + new Vector3(.032f, -.011f, -.007f);
    public Vector3 Light(double time) => Grip + _swing.Offset(time + LeadIn);

    public (Vector3 Knee, Vector3 Ankle, Vector3 Ball, Vector3 Heel) Leg(bool right)
    {
        var s = right ? _right : _left;
        var ankle = Point(s.Ankle);
        var ball = Point(s.Ball);
        // Rotate the rest offset (108 mm forward, 55 mm down) back into the sole's frame.
        var axis = Vector3.Normalize(Vector3.Cross(ball - ankle, Vector3.UnitY));
        var forward = Vector3.Transform(Vector3.Normalize(ball - ankle),
            Quaternion.CreateFromAxisAngle(axis, Atan2(.055f, .108f)));
        var up = Vector3.Cross(axis, forward);
        return (Point(s.Knee), ankle, ball, ankle - forward * .056f - up * .077f);
    }

    /// <summary>Find the beginning of each sustained heel plant in a cycle, including across its seam.</summary>
    public (double Left, double Right, double Period) Contacts()
    {
        double First(bool right)
        {
            const int samples = 240;
            double dt = _motion.Period / (double)samples;
            SampleClip(-dt);
            var previous = Leg(right).Heel;
            int longest = 0, start = -1, span = 0;
            for (int i = 0; i < 2 * samples; i++)
            {
                SampleClip(i * dt);
                var heel = Leg(right).Heel;
                bool stationary = heel.Y < .002f && Vector3.Distance(previous, heel) < .07 * dt;
                previous = heel;
                span = stationary ? span + 1 : 0;
                if (span <= longest) continue;
                longest = span;
                start = i - span + 1;
            }
            if (longest < samples / 10 || longest >= samples)
                throw new InvalidDataException("Footsteps require a moving rig with planted heels.");
            return start % samples * dt;
        }
        var result = (First(false), First(true), _motion.Period);
        Sample(0);
        return result;
    }
}
