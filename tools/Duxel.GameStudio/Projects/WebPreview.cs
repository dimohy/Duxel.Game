using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Duxel.GameStudio.Projects;

/// <summary>Serve a validated player on loopback while its project is open. Never expose the build workspace.</summary>
internal sealed class WebPreview : IDisposable
{
    private readonly HttpListener _listener;
    private readonly Dictionary<string, string> _files;
    private readonly Task _workers;
    private volatile bool _stopping;
    public string Url { get; }

    public static void Validate(string root)
    {
        foreach (var file in new[] { "index.html", "preview.html", "game.js", "duxel/duxel.js", "duxel/duxel.css", "_framework/dotnet.js" })
            if (!File.Exists(Path.Combine(root, file))) throw new InvalidDataException($"Missing web player file: {file}.");
        if (!Directory.EnumerateFiles(Path.Combine(root, "_framework"), "*.wasm").Any())
            throw new InvalidDataException("The WebAssembly runtime is missing.");
    }

    public WebPreview(PlayerBuild build, string projectFolder)
    {
        if (build.IndexHtml == null) throw new ArgumentException("Publish a web player first.", nameof(build));
        var root = build.DirectoryPath;
        Validate(root);
        _files = Directory.EnumerateFiles(root, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
        }).ToDictionary(file => "/" + Path.GetRelativePath(root, file).Replace('\\', '/'), StringComparer.Ordinal);
        _files["/"] = _files["/index.html"];

        // Keep the origin stable across rebuilt revisions so IndexedDB saves survive a preview restart.
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(projectFolder)));
        int first = BinaryPrimitives.ReadUInt16LittleEndian(hash) % 12000;
        for (int i = 0; ; ++i)
        {
            int port = 32000 + (first + i) % 12000;
            Url = $"http://127.0.0.1:{port}/";
            _listener = new HttpListener();
            _listener.Prefixes.Add(Url);
            try { _listener.Start(); break; }
            catch (HttpListenerException ex)
            {
                _listener.Close();
                if (i >= 7) throw new IOException("Unable to start a loopback preview. Serve the published wwwroot directory over HTTP.", ex);
            }
        }
        _workers = Task.WhenAll(Enumerable.Range(0, 6).Select(_ => ServeAsync()));
    }

    private async Task ServeAsync()
    {
        while (!_stopping)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync().ConfigureAwait(false); }
            catch (Exception ex) when (_stopping && ex is HttpListenerException or InvalidOperationException) { return; }
            try
            {
                await SendAsync(context).ConfigureAwait(false);
                context.Response.Close();
            }
            catch (Exception ex) when (ex is IOException or HttpListenerException or ObjectDisposedException)
            {
                // A reload or shutdown can interrupt a response before Content-Length bytes were sent.
                // Disposing that partial response would try to complete it and mask the disconnect.
                if (_stopping) return;
                try { context.Response.Abort(); }
                catch (ObjectDisposedException) when (_stopping) { return; }
            }
        }
    }

    private async Task SendAsync(HttpListenerContext context)
    {
        var request = context.Request;
        var response = context.Response;
        if (request.HttpMethod is not ("GET" or "HEAD"))
        {
            response.StatusCode = 405;
            return;
        }
        if (request.Url == null || !_files.TryGetValue(Uri.UnescapeDataString(request.Url.AbsolutePath), out var file))
        {
            response.StatusCode = 404;
            return;
        }
        response.Headers["Cache-Control"] = "no-store";
        response.ContentType = Path.GetExtension(file) switch
        {
            ".html" => "text/html; charset=utf-8",
            ".css" => "text/css",
            ".js" or ".mjs" => "text/javascript",
            ".wasm" => "application/wasm",
            ".json" => "application/json",
            ".ico" => "image/x-icon",
            ".txt" => "text/plain; charset=utf-8",
            _ => "application/octet-stream"
        };
        await using var stream = File.OpenRead(file);
        response.ContentLength64 = stream.Length;
        if (request.HttpMethod == "GET")
            await stream.CopyToAsync(response.OutputStream).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _stopping = true;
        _listener.Close();
        _workers.GetAwaiter().GetResult();
    }
}
