using System.Diagnostics;
using System.Runtime.Versioning;
#if DUXEL_PLAYER_VERIFICATION
using System.Text.Json;
#endif
using Duxel.App;
using Duxel.Core;
using Duxel.Game;

namespace StudioPlayer;

internal static partial class Entry
{
    private static string SignalName(Guid id) => @"Local\Duxel.Game.Start." + id.ToString("N");

    [SupportedOSPlatform("windows")]
    private static bool CheckUpdate(GameScript game, GameRelease channel, string saves)
    {
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        using var cancel = new CancellationTokenSource();
        var updater = new GameUpdater(Project, channel, AppContext.BaseDirectory,
            Path.Combine(saves, "updates", "win-x64"), http);
        var screen = new DownloadScreen();
        var downloading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<GameUpdateResult> update = Task.Run(() => updater.RunAsync(Launch, value =>
        {
            Volatile.Write(ref screen.Progress, value);
            downloading.TrySetResult();
        }, cancel.Token));
        screen.Work = update;
        // Startup with no changes should not create a second graphics window.
        Task.WhenAny(update, downloading.Task).GetAwaiter().GetResult();
        if (!update.IsCompleted && Task.WhenAny(update, Task.Delay(250)).GetAwaiter().GetResult() != update)
        {
            var options = game.WindowOptions(screen, Project + "  ·  Update", 520, 160);
            DuxelApp.Run(options);
            if (!screen.Completed && !update.IsCompleted) cancel.Cancel();
        }
        GameUpdateResult result;
        try { result = update.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return true; }
#if DUXEL_PLAYER_VERIFICATION
        if (Probe != null) File.WriteAllBytes(Path.Combine(Probe, "result.json"),
            JsonSerializer.SerializeToUtf8Bytes(result, Protocol.Default.GameUpdateResult));
#endif
        return result.Launched;

        async Task<bool> Launch(string file, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Guid id = Guid.NewGuid();
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, SignalName(id));
            var start = new ProcessStartInfo(file)
            {
                WorkingDirectory = Path.GetDirectoryName(file)!, UseShellExecute = false, CreateNoWindow = true,
                ArgumentList = { "--updated", id.ToString("N") }
            };
#if DUXEL_PLAYER_VERIFICATION
            if (Probe != null) { start.ArgumentList.Add("--test-update"); start.ArgumentList.Add(Probe); }
#endif
            using var child = Process.Start(start);
            if (child == null) return false;
            var timer = Stopwatch.StartNew();
            while (!ready.WaitOne(35))
            {
                if (child.HasExited) return ready.WaitOne(0) && child.ExitCode == 0;
                if (token.IsCancellationRequested || timer.Elapsed.TotalSeconds > 45)
                {
                    if (!child.HasExited)
                    {
                        try { child.Kill(); }
                        catch (InvalidOperationException) when (child.HasExited) { }
                    }
                    await child.WaitForExitAsync();
                    token.ThrowIfCancellationRequested();
                    return false;
                }
            }
#if DUXEL_PLAYER_VERIFICATION
            if (Probe != null)
            {
                await child.WaitForExitAsync(token);
                return child.ExitCode == 0;
            }
#endif
            return true;
        }
    }

    private sealed class DownloadScreen : UiScreen
    {
        public GameUpdateProgress? Progress;
        public Task Work = Task.CompletedTask;
        public bool Completed;

        public override void Render(UiImmediateContext ui)
        {
            if (Work.IsCompleted) { Completed = true; DuxelApp.Exit(); return; }
            var progress = Volatile.Read(ref Progress);
            if (progress == null) return;
            var size = ui.GetMainViewport().Size;
            float w = Math.Max(1, size.X - 64), y = size.Y * .5f;
            float ratio = (float)progress.ReadyBytes / Math.Max(1, progress.TotalBytes);
            var draw = ui.GetWindowDrawList();
            draw.AddRectFilled(new(0, 0, size.X, size.Y), new(15, 46, 53), ui.WhiteTextureId);
            draw.AddRectFilled(new(32, y + 5, w, 13), new(40, 78, 80), ui.WhiteTextureId);
            draw.AddRectFilled(new(32, y + 5, w * ratio, 13), new(137, 239, 181), ui.WhiteTextureId);
            bool ko = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ko";
            string status = ratio >= 1 ? (ko ? "게임을 시작합니다" : "Starting game")
                : (ko ? "업데이트 중" : "Updating");
            ui.DrawTextAligned(new(32, y - 45, w, 36), $"{Project}   v{progress.Version}", new(245, 249, 230),
                UiItemHorizontalAlign.Left, UiItemVerticalAlign.InkCenter, 22);
            ui.DrawTextAligned(new(32, y + 27, w, 27), $"{status}   {ratio:P0}", new(153, 243, 207),
                UiItemHorizontalAlign.Left, UiItemVerticalAlign.InkCenter, 16);
            DuxelApp.RequestFrame();
        }
    }
}
