using System.Runtime.ExceptionServices;
using System.Text.Json;
using Duxel.GameStudio;

internal static partial class Program
{
    private static void ProjectPollTests(string output)
    {
        string workspace = Path.Combine(output, "poll");
        var browser = (IStudioProjects)Activator.CreateInstance(System.Reflection.Assembly.Load("Duxel.GameStudio")
            .GetType("Duxel.GameStudio.Projects.ProjectBrowser", true)!, true)!;
        using (var project = browser.Open(Path.Combine(workspace, "Idle"), "blank")!)
        {
            using var details = JsonDocument.Parse(project.BuildDetails()!);
            var host = details.RootElement.GetProperty("host");
            Check(details.RootElement.GetProperty("lastPlayer").ValueKind == JsonValueKind.Null &&
                host.GetProperty("studio").GetProperty("name").GetString() == "Duxel.GameStudio" &&
                host.GetProperty("duxel").GetProperty("name").GetString() == "Duxel.Core" &&
                host.GetProperty("game").GetProperty("sha256").GetString()?.Length == 64,
                "A newly opened project shows the installed engines without claiming a player was built");
            int thrown = 0, thread = Environment.CurrentManagedThreadId;
            void Count(object? sender, FirstChanceExceptionEventArgs e)
            {
                if (Environment.CurrentManagedThreadId == thread) thrown++;
            }
            project.Poll();
            // A late file event can still reload the project, which probes a few optional folders.
            AppDomain.CurrentDomain.FirstChanceException += Count;
            try
            {
                for (int i = 0; i < 100; i++)
                {
                    project.Poll();
                    Thread.Sleep(5);
                }
            }
            finally { AppDomain.CurrentDomain.FirstChanceException -= Count; }
            Check(project.Frame == null && project.TakeMessage() == null && thrown < 25,
                $"Polling a project without a captured frame does not throw every time ({thrown} in 100 polls)");
        }

        using (var project = browser.Open(Path.Combine(workspace, "Still"), "film")!)
        {
            string record = Path.Combine(workspace, ".duxel", "Still.preview.json");
            void Write(long tick) => File.WriteAllBytes(record, JsonSerializer.SerializeToUtf8Bytes(
                new StudioProjectFrame("Still-1.png", project.Revision, "Managed", true, tick, 1, ["ticks  1"])));
            bool Within(int milliseconds, Func<bool> done)
            {
                long end = Environment.TickCount64 + milliseconds;
                while (Environment.TickCount64 < end)
                {
                    project.Poll();
                    if (done()) return true;
                    Thread.Sleep(5);
                }
                return false;
            }

            Write(3);
            Check(Within(5000, () => project.Frame is { Tick: 3 }) && project.Frame!.Image.EndsWith("Still-1.png", StringComparison.Ordinal),
                "A frame captured by another process appears without a project change");
            Write(4);
            File.SetLastWriteTimeUtc(record, DateTime.UtcNow.AddMinutes(1));
            Check(Within(5000, () => project.Frame is { Tick: 4 }), "A newer capture replaces the frame");
            File.WriteAllText(record, "{}");
            File.SetLastWriteTimeUtc(record, DateTime.UtcNow.AddMinutes(2));
            (string Message, bool Error)? message = null;
            Check(Within(5000, () => (message = project.TakeMessage()) != null) && message!.Value.Error &&
                message.Value.Message == "Invalid preview record.", "An invalid record is still reported");
            File.Delete(record);
            Check(Within(5000, () => project.Frame == null), "Deleting the record removes the frame");

            // The previous poll has just started the wait. A completed operation must not wait for it.
            Write(9);
            ((IStudioFilmProject)project).StartFilm(StudioFilmAction.Bake, 0);
            Check(SpinWait.SpinUntil(() => { project.Poll(); return !project.Busy; }, 30000), "The operation completes");
            project.Poll();
            Check(project.Frame is { Tick: 9 }, "A completed operation shows its capture at once");
        }

        // Unlike a film, a game preview changes no project file, so only its completion ends the wait.
        using (var project = browser.Open(Path.Combine(workspace, "Game"), "blank")!)
        {
            var action = project.GetType().GetField("_action",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            for (int i = 0; i < 100; i++)
            {
                project.Poll();
                Thread.Sleep(5);
            }
            File.WriteAllBytes(Path.Combine(workspace, ".duxel", "Game.preview.json"), JsonSerializer.SerializeToUtf8Bytes(
                new StudioProjectFrame("Game-1.png", project.Revision, "Managed", true, 7, 1, ["ticks  1"])));
            project.Poll();
            bool waited = project.Frame == null;
            action.SetValue(project, Task.FromResult("done"));
            project.Poll();
            Check(project.Frame is { Tick: 7 }, $"A completed preview shows its frame at once (waited before: {waited})");
        }
        Directory.Delete(workspace, true);
    }
}
