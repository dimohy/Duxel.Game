using Duxel.GameStudio.Projects;

internal static partial class Program
{
    private static void PublicationTests(string output)
    {
        string root = Directory.CreateDirectory(Path.Join(output, "publication")).FullName;
        string Source(string name)
        {
            var folder = Directory.CreateDirectory(Path.Join(root, name)).FullName;
            File.WriteAllText(Path.Join(folder, "marker"), name);
            return folder;
        }

        string target = Path.Join(root, "result");
        string source = Source("complete");
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        try { ProjectIO.PublishDirectory(source, target, stop.Token); }
        catch (OperationCanceledException) { }
        Check(Directory.Exists(source) && !Path.Exists(target), "Cancellation leaves the staged directory alone");
        ProjectIO.PublishDirectory(source, target);
        string duplicate = Source("duplicate");
        try { ProjectIO.PublishDirectory(duplicate, target); }
        catch (IOException) { }
        Check(!Directory.Exists(source) && File.ReadAllText(Path.Join(target, "marker")) == "complete" &&
            File.ReadAllText(Path.Join(duplicate, "marker")) == "duplicate",
            "A completed directory is published once and never replaced");

        if (!OperatingSystem.IsWindows()) return;
        FileStream Lock(string dir) => File.Open(Path.Join(dir, "marker"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        string locked = Source("locked");
        string recovered = Path.Join(root, "recovered");
        using (var handle = Lock(locked))
        {
            int retries = 0;
            ProjectIO.PublishDirectory(locked, recovered, validateRetry: () => { retries++; handle.Dispose(); });
            Check(retries > 0 && !Directory.Exists(locked) && File.ReadAllText(Path.Join(recovered, "marker")) == "locked",
                "Windows publishes a staged project after a reader releases its child");
        }
        string failed = Path.Join(root, "failed");
        using (var handle = Lock(duplicate))
        {
            int retries = 0;
            try { ProjectIO.PublishDirectory(duplicate, failed, validateRetry: () => retries++); }
            catch (IOException) { }
            Check(retries is > 0 and <= 5 && Directory.Exists(duplicate) && !Path.Exists(failed),
                "A persistent reader stops publication without exposing an incomplete result");
            bool conflict = false;
            try
            {
                ProjectIO.PublishDirectory(duplicate, failed, validateRetry: () =>
                {
                    handle.Dispose();
                    throw new InvalidDataException("Revision changed");
                });
            }
            catch (InvalidDataException) { conflict = true; }
            Check(conflict && Directory.Exists(duplicate) && !Path.Exists(failed), "Recheck the input revision before retrying a publish");
        }
    }
}