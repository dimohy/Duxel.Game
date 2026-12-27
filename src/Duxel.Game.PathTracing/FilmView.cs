using System.Numerics;
using Duxel.Core;

namespace Duxel.Game.PathTracing;

/// <summary>Turns linear light into the colors of the screen, as the last step of a rendered picture.</summary>
/// <remarks>All functions follow the rules of <see cref="Gpu"/>.</remarks>
public static class FilmView
{
    /// <summary>The soft view that Blender calls AgX. Bright colors fade to white instead of clipping.</summary>
    /// <param name="contrast">1 is the plain view. 1.2 is the look "Medium High Contrast". Middle grey stays as it is.</param>
    /// <param name="light">Linear light with the primaries of sRGB. .18 is middle grey.</param>
    /// <returns>sRGB from 0 to 1.</returns>
    /// <remarks>AgX is by Troy Sobotka, this form of it by Zijun Eary Zhou: github.com/EaryChow/AgX.</remarks>
    public static Vector3 AgX(Vector3 light, float contrast = 1)
    {
        light = Vector3.Clamp(light, new(-65504), new(65504));
        var wide = new Vector3(
            .627403896f * light.X + .329283038f * light.Y + .043313066f * light.Z,
            .069097289f * light.X + .919540395f * light.Y + .011362316f * light.Z,
            .016391439f * light.X + .088013308f * light.Y + .895595253f * light.Z);
        wide = Fit(wide, new(.2627f, .678f, .0593f));
        // Move the primaries inward, so that a bright color gets some of the others.
        var inner = new Vector3(
            .856627153f * wide.X + .095121241f * wide.Y + .048251606f * wide.Z,
            .137318973f * wide.X + .761241991f * wide.Y + .101439036f * wide.Z,
            .111898213f * wide.X + .076799419f * wide.Y + .811302368f * wide.Z);
        var stops = new Vector3(Stops(inner.X), Stops(inner.Y), Stops(inner.Z)) * contrast;
        var formed = new Vector3(Curve(stops.X), Curve(stops.Y), Curve(stops.Z));
        // The curve turns the hue. Go most of the way back.
        float hue = Hue(formed), turn = HueOfStops(stops) - hue;
        turn -= MathF.Floor(turn + .5f);
        formed = WithHue(formed, hue + .6f * turn);
        var outer = new Vector3(
            1.127100582f * formed.X - .110606643f * formed.Y - .016493939f * formed.Z,
            -.141329763f * formed.X + 1.157823702f * formed.Y - .016493939f * formed.Z,
            -.141329763f * formed.X - .110606643f * formed.Y + 1.251936407f * formed.Z);
        var shown = new Vector3(
            1.660491002f * outer.X - .587641139f * outer.Y - .072849863f * outer.Z,
            -.124550475f * outer.X + 1.132899897f * outer.Y - .008349422f * outer.Z,
            -.018150763f * outer.X - .100578898f * outer.Y + 1.118729661f * outer.Z);
        return Srgb(Fit(shown, new(.2126f, .7152f, .0722f)));
    }

    /// <summary>Plain sRGB. Light above 1 is cut off.</summary>
    public static Vector3 Srgb(Vector3 light) => new(Encode(light.X), Encode(light.Y), Encode(light.Z));

    private static float Encode(float x)
    {
        if (x >= 1) return 1;
        return x > .0031308f ? 1.055f * MathF.Pow(x, 1 / 2.4f) - .055f : 12.92f * MathF.Max(0, x);
    }

    /// <summary>A color outside the gamut has a negative part. White brings it back. Then it gets darker, so that it looks as bright as
    /// before.</summary>
    private static Vector3 Fit(Vector3 color, Vector3 weights)
    {
        float least = MathF.Min(color.X, MathF.Min(color.Y, color.Z));
        if (!(least < 0)) return color;
        var inside = color - new Vector3(least);
        float before = Brightness(color, weights), after = Brightness(inside, weights);
        return after > before ? inside * MathF.Max(0, before / after) : inside;
    }

    /// <summary>The luminance. Dark colors that are strong count a little more.</summary>
    private static float Brightness(Vector3 color, Vector3 weights)
    {
        float most = MathF.Max(color.X, MathF.Max(color.Y, color.Z)), least = MathF.Min(color.X, MathF.Min(color.Y, color.Z));
        float light = Vector3.Dot(color, weights), strong = light + (most - least) - Vector3.Dot(new Vector3(most) - color, weights);
        return strong + (light - strong) * MathF.Min(1, MathF.Pow(MathF.Abs(light), .08f));
    }

    /// <summary>Doublings above middle grey.</summary>
    private static float Stops(float light) => MathF.Log2(MathF.Max(1e-10f, light) / .18f);

    /// <summary>From 10 stops below middle grey to 6.5 above it, with a straight part in the middle.</summary>
    private static float Curve(float stops)
    {
        const float low = 10, all = 16.5f, slope = 2.4f, grey = .489437090f;
        // How far the curve would go without an end, for the part below and above middle grey.
        const float below = .565675607f, above = .715198286f;
        float t = slope * Math.Clamp(stops, -low, all - low) / all;
        float reach = t < 0 ? below : above, x = MathF.Abs(t) / reach;
        float y = grey + t / MathF.Pow(1 + x * MathF.Sqrt(x), 2 / 3f);
        return MathF.Pow(Math.Clamp(y, 0f, 1f), 2.4f);
    }

    /// <summary>The hue from 0 to 1. Colors whose channels differ by the same factors have the same one.</summary>
    private static float HueOfStops(Vector3 stops)
    {
        float most = MathF.Max(stops.X, MathF.Max(stops.Y, stops.Z));
        return Hue(new Vector3(MathF.Pow(2, stops.X - most), MathF.Pow(2, stops.Y - most), MathF.Pow(2, stops.Z - most)));
    }

    private static float Hue(Vector3 color)
    {
        float most = MathF.Max(color.X, MathF.Max(color.Y, color.Z)), range = most - MathF.Min(color.X, MathF.Min(color.Y, color.Z));
        if (!(range > 1e-9f)) return 0;
        float sixth = most == color.X ? (color.Y - color.Z) / range : most == color.Y ? 2 + (color.Z - color.X) / range : 4 + (color.X - color.Y) / range;
        return sixth / 6 - MathF.Floor(sixth / 6);
    }

    /// <summary>Another hue between the same least and greatest channel.</summary>
    private static Vector3 WithHue(Vector3 color, float hue)
    {
        float most = MathF.Max(color.X, MathF.Max(color.Y, color.Z)), least = MathF.Min(color.X, MathF.Min(color.Y, color.Z));
        return new Vector3(least) + (most - least) * new Vector3(Share(hue + 1), Share(hue + 2 / 3f), Share(hue + 1 / 3f));
    }

    private static float Share(float turn) => Math.Clamp(MathF.Abs((turn - MathF.Floor(turn)) * 6 - 3) - 1, 0f, 1f);
}
