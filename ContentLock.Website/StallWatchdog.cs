// DIAGNOSTIC for #176, on a draft branch only: never merge.
//
// When STALL_DIAG_DIR is set, logs every request slower than 1 s, and when a request has been in flight for 3 s,
// dumps this process's managed thread stacks with dotnet-stack (STALL_DIAG_TOOL) into STALL_DIAG_DIR.
using System.Collections.Concurrent;
using System.Diagnostics;

public static class StallWatchdog
{
    private sealed record InFlight(string Method, string Path, Stopwatch Timer)
    {
        public bool Dumped { get; set; }
    }

    private static readonly ConcurrentDictionary<long, InFlight> Requests = new();
    private static long _nextId;
    private static int _dumps;
    private const int MaxDumps = 12;

    public static void UseStallWatchdog(this WebApplication app)
    {
        var dir = Environment.GetEnvironmentVariable("STALL_DIAG_DIR");
        if (string.IsNullOrEmpty(dir)) return;

        Directory.CreateDirectory(dir);
        var tool = Environment.GetEnvironmentVariable("STALL_DIAG_TOOL") ?? "dotnet-stack";
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("StallWatchdog");
        logger.LogWarning("StallWatchdog on: writing to {Dir}", dir);

        // STALL_DIAG_THRESHOLD_MS lowers the 3 s threshold, only to check locally that dumping works
        var thresholdMs = int.TryParse(Environment.GetEnvironmentVariable("STALL_DIAG_THRESHOLD_MS"), out var t) ? t : 3000;

        app.Use(async (context, next) =>
        {
            // SignalR hubs (ContentLockHub, Umbraco's server events) hold a request open for the whole session
            if (context.WebSockets.IsWebSocketRequest
                || context.Request.Path.Value?.Contains("hub", StringComparison.OrdinalIgnoreCase) is true)
            {
                await next();
                return;
            }

            var id = Interlocked.Increment(ref _nextId);
            var entry = new InFlight(context.Request.Method, context.Request.Path + context.Request.QueryString, Stopwatch.StartNew());
            Requests[id] = entry;
            try
            {
                await next();
            }
            finally
            {
                Requests.TryRemove(id, out _);
                if (entry.Timer.ElapsedMilliseconds > 1000)
                {
                    logger.LogWarning("SLOW REQUEST {Method} {Path} took {Ms} ms (status {Status})",
                        entry.Method, entry.Path, entry.Timer.ElapsedMilliseconds, context.Response.StatusCode);
                }
            }
        });

        // Checks in-flight requests twice a second, on its own thread so a starved thread pool can't delay it
        var thread = new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(500);
                var stalled = Requests.Values.Where(r => r.Dumped is false && r.Timer.ElapsedMilliseconds > thresholdMs).ToList();
                if (stalled.Count == 0 || _dumps >= MaxDumps) continue;

                foreach (var r in stalled) r.Dumped = true;
                var n = Interlocked.Increment(ref _dumps);
                var file = Path.Combine(dir, $"stack-{n:00}-{DateTime.UtcNow:HHmmss}.txt");
                var inFlight = string.Join(Environment.NewLine, Requests.Values.Select(r => $"  {r.Timer.ElapsedMilliseconds,7} ms  {r.Method} {r.Path}"));
                File.WriteAllText(file, $"In-flight requests at {DateTime.UtcNow:O}:{Environment.NewLine}{inFlight}{Environment.NewLine}{Environment.NewLine}"
                    + $"ThreadPool: threads={ThreadPool.ThreadCount} pending={ThreadPool.PendingWorkItemCount}{Environment.NewLine}{Environment.NewLine}");
                logger.LogWarning("STALL: {Count} request(s) in flight > threshold, dumping stacks to {File}: {Requests}",
                    stalled.Count, file, string.Join("; ", stalled.Select(r => $"{r.Method} {r.Path}")));
                try
                {
                    using var process = Process.Start(new ProcessStartInfo(tool, $"report -p {Environment.ProcessId}")
                    {
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                    })!;
                    var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
                    process.WaitForExit(60000);
                    File.AppendAllText(file, output);
                }
                catch (Exception e)
                {
                    File.AppendAllText(file, $"dotnet-stack failed: {e}");
                }
            }
        })
        { IsBackground = true, Name = "StallWatchdog" };
        thread.Start();
    }
}
