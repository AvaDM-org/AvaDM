#if DEBUG
using System.Net;
using AvaDM.Core;

namespace AvaDM.UI.Debug;

/// <summary>
/// Debug-only demo content for screenshots (<c>--demo</c>): seeds the download index with one row per
/// display status, and starts a few real downloads from a local throttled HTTP server so Running,
/// Starting and Paused rows have live handles. Run it with <c>XDG_DATA_HOME</c> pointing at a scratch
/// folder so the real database is never touched.
/// </summary>
public static class DemoData
{
    /// <summary>Port of the local throttled server once started (0 before).</summary>
    public static int Port { get; private set; }

    /// <summary>With <c>--many N</c>: seeds N extra completed rows for the "very long list" check.</summary>
    public static int Many { get; set; }

    private const long FileSize = 400L * 1024 * 1024;

    public static async Task SeedAsync(DownloadSettings settings)
    {
        var repo = new DownloadRepository(settings.GetResolvedRepositoryPath());
        await repo.InitializeAsync();
        if ((await repo.GetAllAsync()).Count > 0)
            return;

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string P(string folder, string name) => Path.Combine(home, folder, name);

        async Task<Guid> Add(string url, string path, DownloadState state, long total, long done, int ageMinutes, long? limit = null, Guid? queue = null)
        {
            var id = Guid.NewGuid();
            await repo.InsertAsync(id, url, path, state, total, limit, queue);
            await repo.UpdateProgressAsync(id, state, done, total);
            return id;
        }

        const long Mb = 1024 * 1024;

        // A disabled queue keeps its downloads Queued (it never opens), and a run-once queue gives a
        // Queued row with a start time, so the demo shows every queued variant.
        var night = new QueueRecord(Guid.NewGuid(), "Night downloads", Enabled: false, IsDefault: false, QueueDays.None, null, null, null,
            QueueFinishedAction.DoNothing, 1);
        await repo.InsertQueueAsync(night);
        var tomorrow = DateTime.Now.AddDays(1);
        var once = new QueueRecord(Guid.NewGuid(), "Scheduled: linux-6.17.tar.xz", Enabled: true, IsDefault: false, QueueDays.None,
            new TimeOnly(1, 0), null, null, QueueFinishedAction.DoNothing, 2, DateOnly.FromDateTime(tomorrow));
        await repo.InsertQueueAsync(once);

        await Add("https://example.com/udemy.part1.rar", P("Downloads/Courses", "Udemy_Blender_Environment_Artist_Create_Realistic_Worlds_5.1.part1.rar"), DownloadState.Paused, 1200 * Mb, 730 * Mb, 20);
        await Add("https://example.com/udemy.part2.rar", P("Downloads/Courses", "Udemy_Blender_Environment_Artist_Create_Realistic_Worlds_5.1.part2.rar"), DownloadState.QueuedPaused, 1200 * Mb, 0, 20, queue: night.Id);
        await Add("https://example.com/udemy.part3.rar", P("Downloads/Courses", "Udemy_Blender_Environment_Artist_Create_Realistic_Worlds_5.1.part3.rar"), DownloadState.Queued, 1200 * Mb, 0, 20, queue: night.Id);
        await Add("https://example.com/linux.tar.xz", P("Downloads", "linux-6.17.tar.xz"), DownloadState.Queued, 146 * Mb, 0, 20, queue: once.Id);
        await Add("https://example.com/nextcloud.zip", P("Downloads", "nextcloud-33.0.1.zip"), DownloadState.Running, 212 * Mb, 90 * Mb, 30);
        await Add("https://example.com/ubuntu.iso", "/data/vm/ubuntu-26.04-desktop-amd64.iso", DownloadState.Failed, 6100 * Mb, 2000 * Mb, 60);
        await Add("https://example.com/debian.iso", "/data/vm/debian-13.1.0-amd64-netinst.iso", DownloadState.Cancelled, 754 * Mb, 0, 90);
        for (var i = 1; i <= 4; i++)
            await Add($"https://example.com/req{i}.rar", $"/data/New Volume/Games/requiem/Resident.Evil.Requiem.FitGirl-DLFOX.part0{i}.rar", DownloadState.Completed, 3000 * Mb, 3000 * Mb, 120);
        for (var i = 0; i < Many; i++)
            await Add($"https://example.com/bulk-{i}.bin", P("Downloads/bulk", $"bulk-archive-{i:D5}-part.rar"), DownloadState.Completed, (50 + i % 900) * Mb, (50 + i % 900) * Mb, 200 + i);
        await Add("https://example.com/a-very-long-name.tar.xz",
            P("Downloads", "the-quick-brown-fox-jumps-over-the-lazy-dog-and-keeps-running-until-the-very-end-of-the-extremely-long-file-name-v2.4.17-final.tar.xz"),
            DownloadState.Completed, 146 * Mb, 146 * Mb, 130);
    }

    /// <summary>Starts a throttled local server and adds a few real downloads (Running, Starting, Paused).</summary>
    public static async Task StartLiveDownloadsAsync(DownloadManager manager, DownloadSettings settings)
    {
        var port = StartServer();
        Port = port;
        var dir = Path.Combine(Path.GetTempPath(), "avadm-demo-downloads");
        Directory.CreateDirectory(dir);

        var running = await manager.AddDownloadAsync(new Uri($"http://127.0.0.1:{port}/blender-5.2.2-linux-x64.tar.xz"), Path.Combine(dir, "blender-5.2.2-linux-x64.tar.xz"));
        await Task.Delay(800);
        var second = await manager.AddDownloadAsync(new Uri($"http://127.0.0.1:{port}/fedora-44-workstation-live.iso"), Path.Combine(dir, "fedora-44-workstation-live.iso"));
        await Task.Delay(1500);
        second.Handle?.Pause();
    }

    private static int StartServer()
    {
        var listener = new HttpListener();
        int port;
        var rnd = new Random();
        while (true)
        {
            port = rnd.Next(20000, 40000);
            try
            {
                listener.Prefixes.Clear();
                listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                listener.Start();
                break;
            }
            catch (HttpListenerException) { }
        }

        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                var ctx = await listener.GetContextAsync();
                _ = Task.Run(() => Serve(ctx));
            }
        });
        return port;
    }

    private static async Task Serve(HttpListenerContext ctx)
    {
        try
        {
            var response = ctx.Response;
            if (ctx.Request.Url!.AbsolutePath.Contains("expired"))
            {
                response.StatusCode = 404;
                response.Close();
                return;
            }

            response.AddHeader("Accept-Ranges", "bytes");
            long start = 0, end = FileSize - 1;
            if (ctx.Request.Headers["Range"] is { } range && range.StartsWith("bytes="))
            {
                var parts = range[6..].Split('-');
                start = long.Parse(parts[0]);
                if (parts.Length > 1 && parts[1].Length > 0) end = long.Parse(parts[1]);
                response.StatusCode = 206;
                response.AddHeader("Content-Range", $"bytes {start}-{end}/{FileSize}");
            }

            response.ContentLength64 = end - start + 1;
            if (ctx.Request.HttpMethod == "HEAD")
            {
                response.Close();
                return;
            }

            var buffer = new byte[16 * 1024];
            for (var sent = 0L; sent <= end - start;)
            {
                var n = (int)Math.Min(buffer.Length, end - start + 1 - sent);
                await response.OutputStream.WriteAsync(buffer.AsMemory(0, n));
                sent += n;
                await Task.Delay(40); // ~400 KB/s per connection
            }

            response.Close();
        }
        catch
        {
            // Client went away (pause, cancel, exit).
        }
    }
}
#endif
