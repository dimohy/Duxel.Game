using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;
using Duxel.Game;
using Duxel.GameStudio.Projects;
using ModelContextProtocol.Protocol;

namespace Duxel.GameStudio.Mcp;

internal sealed partial class StudioMcp
{
    private sealed record Shot(int Step, long Tick, string PixelHash, int Width, int Height);
    private sealed record ReplayData(string Project, string Revision, string Inputs, GameObservation[] Observations, Shot[] Frames);
    private sealed record Difference(int Step, string Field, string? Before, string? After);

    [Description("""
        Replay a fresh trusted game once. Pass up to eight increasing 1-based captureSteps for intermediate PNGs.
        Omit steps for playtest.json. Reuse the returned baseline ID on the same project with identical inputs and
        capture steps to compare every numeric state (1e-6 tolerance) and exact RGBA pixels across edits or builds.
        A failed assertion or difference is an error. The result includes a new baseline and up to 64 differences.
        """)]
    private Task<CallToolResult> Replay(string project, string revision, GameStep[]? steps = null,
        int[]? captureSteps = null, string? baseline = null, bool native = false, CancellationToken cancellationToken = default) =>
        Run(project, revision, async files =>
        {
            steps ??= files.PlayTest();
            GamePlayTest.Validate(steps);
            captureSteps ??= [];
            if (captureSteps.Length > 8 || !captureSteps.SequenceEqual(captureSteps.Distinct().Order()) ||
                captureSteps.Any(i => i < 1 || i > steps.Length))
                throw new ArgumentException("Use up to eight unique 1-based capture steps in increasing order.");
            var inputs = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                new { steps = steps.Select(s => s with { Expect = null }), captureSteps }, Json)));
            string root = StudioWorkspace.Child(workspace.Output, "replays");
            Directory.CreateDirectory(root);
            ReplayData? previous = null;
            if (baseline != null)
            {
                if (!Guid.TryParseExact(baseline, "N", out var key)) throw new ArgumentException("Invalid baseline ID.");
                string path = StudioWorkspace.Child(root, $"{key:N}.json");
                if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new InvalidDataException("Baseline exceeds 4 MiB.");
                previous = JsonSerializer.Deserialize<ReplayData>(File.ReadAllBytes(path), Json);
                if (previous?.Project != project || previous.Inputs != inputs ||
                    previous.Observations?.Length != steps.Length || previous.Frames == null ||
                    !previous.Frames.Select(f => f.Step).SequenceEqual(captureSteps))
                    throw new ArgumentException("Baseline requires the same project, inputs and capture steps.");
            }

            var build = await PlayerCompiler.BuildTestAsync(workspace, files, native, cancellationToken);
            await using var player = new LivePlayer(workspace, build, captureSteps.Length > 0);
            List<GameObservation> observations = [];
            List<GameMismatch> mismatches = [];
            List<Shot> frames = [];
            List<string> imagePaths = [];
            int offset = 0;
            foreach (int end in captureSteps.Append(steps.Length).Distinct())
            {
                bool capture = captureSteps.Contains(end);
                var (reply, path) = await player.SendAsync("step", steps[offset..end], capture, cancellationToken);
                if (reply.CaptureUnavailable) throw new InvalidOperationException("Cannot capture a minimized replay window.");
                observations.AddRange(reply.Result.Observations);
                mismatches.AddRange(reply.Result.Mismatches.Select(m => m with { Step = m.Step + offset }));
                if (path != null)
                {
                    frames.Add(new(end, observations[^1].Tick, reply.PixelHash!, reply.Width, reply.Height));
                    imagePaths.Add(path);
                }
                offset = end;
            }
            workspace.Read(project, revision);
            var data = new ReplayData(project, revision, inputs, observations.ToArray(), frames.ToArray());
            var differences = previous == null ? [] : Compare(previous, data).Take(65).ToArray();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(data, Json);
            if (bytes.Length > 4 * 1024 * 1024) throw new InvalidDataException("Replay exceeds 4 MiB.");
            string id = Guid.NewGuid().ToString("N");
            await File.WriteAllBytesAsync(Path.Combine(root, id + ".json"), bytes, cancellationToken);
            bool passed = mismatches.Count == 0 && differences.Length == 0;
            var result = Reply(new
            {
                passed, baseline = id, comparedTo = baseline, previousRevision = previous?.Revision,
                revision, build.Target, build.BuildInfo, build.Sha256, observations, mismatches, frames, imagePaths,
                differences = differences.Take(64), truncated = differences.Length > 64
            }, !passed);
            foreach (var path in imagePaths)
                result.Content.Add(ImageContentBlock.FromBytes(File.ReadAllBytes(path), "image/png"));
            return result;
        });

    private static IEnumerable<Difference> Compare(ReplayData before, ReplayData after)
    {
        for (int i = 0; i < after.Observations.Length; i++)
        {
            var a = before.Observations[i];
            var b = after.Observations[i];
            if (a.Tick != b.Tick) yield return new(i + 1, "tick", a.Tick.ToString(), b.Tick.ToString());
            if (a.Finished != b.Finished) yield return new(i + 1, "finished", a.Finished.ToString(), b.Finished.ToString());
            foreach (string key in a.State.Keys.Union(b.State.Keys).Order(StringComparer.Ordinal))
            {
                bool had = a.State.TryGetValue(key, out double oldValue);
                bool has = b.State.TryGetValue(key, out double newValue);
                if (had && has && Math.Abs(oldValue - newValue) <= 1e-6) continue;
                yield return new(i + 1, "state." + key, had ? JsonSerializer.Serialize(oldValue) : null,
                    has ? JsonSerializer.Serialize(newValue) : null);
            }
        }
        foreach (var (a, b) in before.Frames.Zip(after.Frames))
            if (a.Width != b.Width || a.Height != b.Height || a.PixelHash != b.PixelHash)
                yield return new(b.Step, "pixels", $"{a.Width}x{a.Height}:{a.PixelHash}", $"{b.Width}x{b.Height}:{b.PixelHash}");
    }
}
