using System.Diagnostics;
using System.Numerics;
using Duxel.Core;
using Duxel.Game;

internal static partial class Program
{
    private static void PoseBatchTests()
    {
        var context = Context();
        var camera = Camera3D.Perspective(new(0, 0, 400, 300), new(0, 0, 6), Vector3.Zero);
        var mesh = TestQuad(true);
        Matrix4x4[] first = [Matrix4x4.Identity, Matrix4x4.CreateTranslation(-1.5f, 0, 0)];
        Matrix4x4[] second = [Matrix4x4.Identity, Matrix4x4.CreateTranslation(1.5f, 0, 0)];
        var light = Lighting3D.Daylight;
        light = light with { ShadowMap = light.SunShadows(Vector3.Zero, 10, resolution: 256) };
        var batch = new MeshBatch();
        void Submit()
        {
            var material = new Material3D(Vector4.One);
            batch.Begin(camera, light);
            batch.Draw(mesh, Matrix4x4.Identity, material with { Color = new(1,0,0,1) }, first);
            batch.Draw(mesh, Matrix4x4.Identity, material with { Color = new(0,0,1,1) }, second);
            batch.Draw(mesh, Matrix4x4.CreateTranslation(0,1.5f,0), material, first);
            batch.Draw(mesh, Matrix4x4.CreateTranslation(0,-1.5f,0), material with { Texture = new(9) }, second);
        }
        using var frame = Draw(context, ui =>
        {
            batch.BatchPoses = true;
            Submit();
            batch.End(ui, "posed");
        });
        var calls = frame.DrawLists.SelectMany(list => list.Commands).Select(c => c.UserData).OfType<UiMeshBatch>().ToArray();
        Check(calls.Length == (MeshBatch.SupportsPoseBatching ? 2 : 3) && calls.Last().Texture.Value == 9 &&
            calls.Sum(c => c.Joints.Length) == 6 && calls.Sum(c => c.Instances.Length) == 4,
            $"Different poses preserve texture boundaries and share only identical palettes (supported={MeshBatch.SupportsPoseBatching})");
        byte[] DrawPose(bool combine)
        {
            var target = new UiOffscreenSurface(400, 300);
            batch.BatchPoses = combine;
            Submit();
            batch.End(target, 0, texture: _ => new(1, 1, [255,255,255,255]));
            return target.RgbaPixels.ToArray();
        }
        var reference = DrawPose(false);
        Check(batch.DrawCalls == 3 && reference.Any(b => b != 0) && reference.SequenceEqual(DrawPose(true)) &&
              batch.DrawCalls == (MeshBatch.SupportsPoseBatching ? 2 : 3), "Camera and offline shadow rendering match across batching modes");
        second[1] = Matrix4x4.CreateTranslation(.35f, .2f, 0);
        var next = DrawPose(true);
        Check(!reference.SequenceEqual(next) && next.SequenceEqual(DrawPose(false)) &&
            calls[0].Joints[^1].M41 == (MeshBatch.SupportsPoseBatching ? 1.5f : -1.5f), "New poses leave the preceding frame intact");
    }

    // Submissions only. A shared, fixed pose is a lower bound, not a replacement for the animated scene.
    private static void PoseBenchmark()
    {
        var context = Context();
        var camera = Camera3D.Perspective(new(0, 0, 800, 600), new(0, 0, 10), Vector3.Zero);
        var mesh = TestQuad(true);
        var poses = Enumerable.Range(0, 64).Select(i => new[] { Matrix4x4.Identity,
            Matrix4x4.CreateRotationZ(MathF.Sin(i * .37f) * .25f) }).ToArray();
        var transforms = Enumerable.Range(0, 64).Select(i => Matrix4x4.CreateTranslation(i % 8 - 3.5f, i / 8 - 3.5f, 0)).ToArray();
        var material = new Material3D(Vector4.One);
        foreach (int count in new[] { 1, 16, 64 })
        foreach (string path in new[] { "shared", "separate", "batched" })
        {
            var batch = new MeshBatch { BatchPoses = path == "batched" };
            void Scene(UiImmediateContext ui)
            {
                batch.Begin(camera, Lighting3D.Daylight);
                for (int i = 0; i < count; i++) batch.Draw(mesh, transforms[i], material, poses[path == "shared" ? 0 : i]);
                batch.End(ui, "poses");
            }
            Action<UiImmediateContext> submit = Scene;
            double[] samples = new double[600];
            int bytes = 0;
            for (int i = -150; i < samples.Length; i++)
            {
                long start = Stopwatch.GetTimestamp();
                using var frame = Draw(context, submit);
                if (i >= 0) samples[i] = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
                if (i == 0) bytes = frame.DrawLists.SelectMany(l => l.Commands).Select(c => c.UserData)
                    .OfType<UiMeshBatch>().Sum(b => b.Joints.Length * 64);
            }
            Array.Sort(samples);
            bool grouped = path == "shared" || path == "batched" && MeshBatch.SupportsPoseBatching;
            if (batch.DrawCalls != (grouped ? 1 : count) || bytes != (path == "shared" ? 1 : count) * 128)
                throw new InvalidOperationException("Unexpected pose draws or uploads.");
            Console.WriteLine(FormattableString.Invariant($"pose count={count} path={path} draws={batch.DrawCalls} joints={bytes} bytes submission us median={samples[299]:F2} p95={samples[569]:F2}"));
        }
    }
}
