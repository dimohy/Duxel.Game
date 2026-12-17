using Duxel.Game;
using Duxel.Game.Content;
using static System.MathF;

internal sealed partial class Pass
{
    // Original sound effects. The clip's foot contacts drive the edits even after a speed change.
    private const int Hz = FilmFormat.SampleRate;
    public void AddSounds(List<FilmRegion> effects, FilmScene scene, FilmFormat format)
    {
        if (_weather.Foley == 0) return;
        long first = format.AudioAt(scene.Start);
        long end = format.AudioAt(scene.End);
        var random = new Random(_weather.Seed ^ 0x4119);
        if (_weather.Wind != 0)
        {
            const int overlap = Hz;
            var bed = Grass(random);
            for (long p = first; p < end; p += bed.Frames - overlap)
            {
                long count = Math.Min(end - p, bed.Frames);
                long fade = Math.Min(overlap, count / 2);
                effects.Add(new(FilmBus.Effects, bed, p, length: count,
                    gain: _weather.Foley * Sqrt(Abs(_weather.Wind)), fadeIn: fade, fadeOut: fade));
                if (p + count == end) break;
            }
        }
        if (_weather.Walk == 0) return;
        var (left, right, period) = _walker.Contacts();
        var steps = Enumerable.Range(0, 9).Select(_ => Gravel(random)).ToArray();
        for (int cycle = 0; ; cycle++)
        {
            double time = cycle * period;
            if (first + _walker.FootstepTime(time) * Hz >= end) break;
            Step(time + right, -.08f);
            Step(time + left, -.25f);
        }

        void Step(double time, float pan)
        {
            long p = first + (long)Math.Round(_walker.FootstepTime(time) * Hz);
            if (p >= end) return;
            var clip = steps[random.Next(steps.Length)];
            long count = Math.Min(end - p, clip.Frames);
            float gain = _weather.Foley * R(random, .51f, .72f) / (1 + .05f * (float)time);
            effects.Add(new(FilmBus.Effects, clip, p, length: count, gain: gain,
                fadeIn: Math.Min(35, count / 3), fadeOut: Math.Min(576, count / 2), pan: pan));
        }
    }

    private static SoundClip Grass(Random random)
    {
        var data = new float[12 * Hz * 2];
        for (int side = 0; side < 2; side++)
        {
            float air = 0, low = 0, dry = 0, mid = 0;
            for (int i = side; i < data.Length; i += 2)
            {
                float t = (i >> 1) / (float)Hz;
                float x = R(random, -1, 1);
                air += .056f * (x - air);
                low += .009f * (air - low);
                dry += .45f * (x - dry);
                mid += .18f * (dry - mid);
                float gust = .68f + .22f * Sin(t * 1.21f - .34f * side) + .17f * Sin(t * 2.06f + 2.1f);
                float rustle = .52f + .19f * Sin(t * 2.58f + side) + .12f * Cos(t * 3.96f - .49f * side);
                data[i] = (.066f * (air - low) + .118f * low + .022f * rustle * (dry - mid)) * gust;
            }
        }
        // Short clusters of seed heads brushing past one another travel across the stereo field.
        for (int i = 0; i < 205; i++)
        {
            float center = R(random, 0, 12);
            float breeze = .74f + .4f * Cos(center * 1.39f) + .28f * Sin(2.12f * center);
            float level = R(random, .001f, .011f) * breeze;
            float pan = Sin(center * 1.26f + .93f * Sin(center * 3.1f));
            int duration = (int)(Hz * R(random, .027f, .38f));
            int start = (int)(Hz * center);
            float a = 0, b = 0, roll = R(random, .07f, .44f);
            for (int j = 0; j < duration && start + j < data.Length / 2; j++)
            {
                a += roll * (R(random, -1, 1) - a);
                b += .12f * (a - b);
                float sound = level * Sq(Sin(j * PI / duration)) * (a - b);
                data[2 * (start + j)] += sound * (1 - pan);
                data[2 * (start + j) + 1] += sound * (1 + pan);
            }
        }
        return new(Hz, 2, data);
    }

    private static SoundClip Gravel(Random random)
    {
        var data = new float[Hz / 2];
        float soil = 0, grit = 0, low = 0, deep = 0;
        float weightGain = R(random, .43f, .87f);
        float pressure = R(random, .37f, .94f);
        float scatter = R(random, .034f, .096f);
        float shift = R(random, .058f, .127f);
        float pace = R(random, .78f, 1.28f);
        for (int i = 0; i < data.Length; i++)
        {
            float t = i * pace / Hz;
            float x = R(random, -1, 1);
            grit += .29f * (x - grit);
            soil += .081f * (grit - soil);
            low += .016f * (soil - low);
            deep += .006f * (low - deep);
            float weight = weightGain * Smooth(0, .031f, t) * Exp(-20 * t);
            float roll = pressure * Smooth(shift - .051f, shift, t) * Exp(-14 * Max(0, t - shift));
            float crunch = .26f * Sin(t * 92 + Sin(t * 67) + shift * 43);
            data[i] = ((low - deep) * 1.77f + (soil - low) * .44f) * weight +
                ((soil - low) * .29f + (grit - soil) * scatter) *
                (roll + .76f * weight) * (1 + crunch);
        }
        // Short irregular transients as small grains shift under the sole.
        for (int n = 0; n < 92; n++)
        {
            int start = (int)(Hz * (.019f + .259f * Sq(R(random)) + (n % 4 == 0 ? shift : 0)));
            float gain = R(random, .016f, .11f) * Exp(-start / 8300f);
            float rate = R(random, .19f, .86f);
            float sand = 0;
            for (int j = 0; j < 440; j++)
            {
                sand += rate * (R(random, -1, 1) - sand);
                data[start + j] += sand * gain * Exp(-.0097f * j);
            }
        }
        return new(Hz, 1, data);
    }
}
