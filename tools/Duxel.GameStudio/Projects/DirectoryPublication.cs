namespace Duxel.GameStudio.Projects;

internal static partial class ProjectIO
{
    // Windows also reports ERROR_ACCESS_DENIED when a reader opens a child without
    // FILE_SHARE_DELETE. Retry the same rename briefly. Never copy, replace or change ACLs.
    internal static void PublishDirectory(string source, string destination,
        CancellationToken token = default, Action? validateRetry = null)
    {
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                Directory.Move(source, destination);
                return;
            }
            catch (IOException e) when (OperatingSystem.IsWindows() && attempt < 5 &&
                (uint)e.HResult is 0x80070005 or 0x80070020 or 0x80070021 &&
                Directory.Exists(source) && !Path.Exists(destination))
            {
                token.WaitHandle.WaitOne(20 << attempt);
                token.ThrowIfCancellationRequested();
                if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0 ||
                    (File.GetAttributes(Path.GetDirectoryName(destination)!) & FileAttributes.ReparsePoint) != 0)
                    throw;
                validateRetry?.Invoke();
            }
        }
    }
}