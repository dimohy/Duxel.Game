using System.Numerics;
using Duxel.Core;
using static System.MathF;

internal sealed partial class LakeScene
{
    private enum Kind { Reed, Grain, Daisy }
    private readonly record struct Stem(Vector2 Root, Vector2 Lean, float Flex, float Size, float Bend, Vector3 Base,
        Vector3 Tip, Kind Kind, float Radius, int Petals, float Rotation, Vector3 Petal, float Tilt);
    private readonly List<Stem> _plants = [];

    private void PlantBank()
    {
        uint[] palette = [0xfff7b9, 0xffdb9c, 0xffecbb, 0xfffbda, 0xf8a58d, 0xc0bff3];
        bool morning = _light == LakeLight.Morning;
        int density = morning ? 445 : _light == LakeLight.Daybreak ? 218 : 353;
        for (int layer = 0; layer < (morning ? 12 : 7); layer++)
        for (int i = 0; i < density; ++i)
        {
            float x = Next(-70, Width + 70);
            float floor = Ground(x);
            float y = floor + 7 + layer * 45 + Next(0, 58);
            float size = Next(.46f, 1.06f) * (.78f + layer * .124f);
            float height = Next(78, 188) * size;
            if (_light == LakeLight.Daybreak) height *= 1.4f;
            if (y - height > Height + 60) continue;
            // The lamp sits on the stone ledge behind the first two rows.
            if (_light == LakeLight.Moonlight)
            {
                y += x > 490 ? 55 : 0;
                if (Abs(x - 1542) < 109) y = Max(y, floor + height + Next(3, 45));
            }
            float lean = Next(-54, 61) * size;
            var root = new Vector2(x, y);
            Vector3 stem = morning ? Rgb(0x0b332e) : _light == LakeLight.Daybreak ? Rgb(0x171126) : Rgb(0x070f19);
            var tip = _light switch
            {
                LakeLight.Morning => Vector3.Lerp(Rgb(0x3b6542), Rgb(0xb6bc57), Next(0, 1)),
                LakeLight.Daybreak => Rgb(0x60435a),
                _ => Vector3.Lerp(Rgb(0x203548), Rgb(0xc48945), Exp(-Abs(x - 1538) * .0033f))
            };
            var kind = morning ? (Next(0, 1) < .11f ? Kind.Daisy : Kind.Reed) :
                Next(0, 1) < (_light == LakeLight.Moonlight ? .029f : .31f) ? Kind.Grain : Kind.Reed;
            _plants.Add(new(root, new(lean, -height), Next(.6f, 1.14f), size, Next(-18, 14),
                stem * Next(.52f, 1.3f), tip * Next(.55f, 1.08f), kind, size * Next(7, 14),
                _scatter.Next(6, 12), Next(0, Tau), Rgb(palette[_scatter.Next(palette.Length)]), Next(.4f, .9f)));
        }
        _plants.Sort((a, b) => a.Root.Y.CompareTo(b.Root.Y));
    }

    private void DrawPlants(float t)
    {
        foreach (var p in _plants)
        {
            float breeze = Sin(p.Root.X * .011f + 2 * t + p.Root.Y * .012f) +
                .38f * Sin(p.Root.X * .044f + 4 * t) + .44f * Sin(p.Root.X * .006f - 3 * t);
            float angle = -.00045f * breeze * p.Lean.Y * p.Flex;
            var (sin, cos) = SinCos(angle);
            var stalk = new Vector2(p.Lean.X * cos - p.Lean.Y * sin, p.Lean.X * sin + p.Lean.Y * cos);
            var end = p.Root + stalk;
            if (end.Y > Height + 46) continue;
            var high = Color(p.Tip * (1 + breeze * .044f));
            var low = Color(p.Base);
            float width = p.Size * (p.Kind == Kind.Reed ? 3.2f : 1.69f);
            float bend = p.Bend - angle * stalk.Length() * .26f;
            Leaf(p.Root, stalk, width, bend, low, high);
            if (p.Kind == Kind.Reed) continue;
            var joint = p.Root + stalk * .57f + new Vector2(bend, 0);
            Leaf(joint, .34f * stalk + new Vector2(-25 * p.Size, 0), 3.7f * p.Size, -3, low, high);
            if (p.Kind == Kind.Daisy) Daisy(p, end, angle);
            else Ear(p, end, angle);
        }
    }

    private void Leaf(Vector2 start, Vector2 delta, float width, float bow, UiColor low, UiColor high)
    {
        var normal = Vector2.Normalize(new Vector2(-delta.Y, delta.X));
        Span<Vector2> contour = stackalloc Vector2[12];
        for (int j = 0; j <= 5; j++)
        {
            float k = j * .2f;
            float r = width * (.43f + 2.74f * k * (1 - k)) * (1 - k * k);
            var at = start + k * delta + (bow * 4 * k * (1 - k)) * normal;
            contour[j] = at + normal * r;
            contour[11 - j] = at - normal * r;
        }
        _canvas.Fill(contour, start, start + delta, low, high);
    }

    private void Daisy(in Stem p, Vector2 center, float tilt)
    {
        float radius = p.Radius;
        for (int i = 0; i < p.Petals; i++)
        {
            float a = p.Rotation + i * Tau / p.Petals + tilt;
            var (s, c) = SinCos(a);
            var ray = new Vector2(c, s * p.Tilt - .19f) * (radius * (1 + .13f * Sin(a * 7 + i)));
            var side = Vector2.Normalize(new(-ray.Y, ray.X)) * (.24f * radius);
            var tip = center + ray;
            _canvas.Fill([center, center + ray * .53f + side * .72f, center + ray * .84f + side,
                tip + side * .59f, tip - side * .59f, center + ray * .76f - side, center + ray * .4f - side * .5f],
                center, tip, Color(p.Petal * .63f), Color(p.Petal * (1 - .12f * s)));
        }
        _canvas.Ellipse(center, new(.32f * radius, .33f * radius * p.Tilt), Color(0xbb6818));
        _canvas.Ellipse(center - new Vector2(.04f, .08f) * radius, new(.22f * radius, .2f * radius * p.Tilt), Color(0xffcf4c));
    }

    private void Ear(in Stem p, Vector2 end, float angle)
    {
        var axis = new Vector2(Sin(angle), -Cos(angle));
        var normal = new Vector2(-axis.Y, axis.X);
        var grain = Color(_light == LakeLight.Daybreak ? 0xeab274u : 0xdba555u, .9f);
        for (int i = 0; i < 10; ++i)
        {
            float direction = (i % 2 == 0 ? 1 : -1) * (1 - i * .047f);
            var a = end + axis * (p.Size * (i * 3 - 8));
            var b = a + p.Size * (axis * 15 + normal * (8 * direction));
            Leaf(a, b - a, 1.98f * p.Size, .55f, Color(p.Tip), grain);
            _canvas.Line(b, b + p.Size * (axis * 12 + 4 * direction * normal), p.Size * .7f, grain);
        }
    }
}
