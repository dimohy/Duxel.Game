using Duxel.Game.Server;
using System.Runtime.InteropServices;

// With a backup directory configured the service manager can request a checkpoint
// without an admin HTTP endpoint. Never expose filesystem paths to game clients.
internal static class LiveBackup
{
    public static IDisposable? Install(string? directory, GameInstance game)
    {
        if (directory == null) return null;
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("SIGHUP backups require Linux.");
        var folder = Directory.CreateDirectory(Path.GetFullPath(directory));
        int active = 0;
        return PosixSignalRegistration.Create(PosixSignal.SIGHUP, context =>
        {
            context.Cancel = true;
            if (Interlocked.Exchange(ref active, 1) != 0) return;
            try
            {
                string file = $"{game.Id}-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}.zip";
                game.Database.Backup(Path.Combine(folder.FullName, file));
                Console.WriteLine($"Saved {file}.");
            }
            catch (Exception e) { Console.Error.WriteLine($"Backup failed ({e.GetType().Name})."); }
            finally { Volatile.Write(ref active, 0); }
        });
    }
}
