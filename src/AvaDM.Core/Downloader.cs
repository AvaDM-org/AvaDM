using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.Win32.SafeHandles;
using Polly;
using Polly.Timeout;

namespace AvaDM.Core;

/// <summary>
/// Downloads files over HTTP, splitting into concurrent Range-request chunks when the server
/// supports it. Holds no per-download mutable state - every call to <see cref="StartDownload"/>
/// produces an independent <see cref="DownloadHandle"/>, so one <see cref="Downloader"/> (and
/// the <see cref="HttpClient"/>/pipeline it wraps) can safely drive any number of downloads at
/// once, each internally running its own parallel chunks.
///
/// Every download writes to a <c>&lt;destination&gt;.avadm</c> working file: payload bytes at
/// their natural <c>[0, TotalBytes)</c> offsets, followed by a self-describing binary footer
/// (see <see cref="DownloadFooter"/>) that a later process can use to resume without any other
/// state. A previous run's sidecar is detected and validated against a fresh HEAD before it's
/// trusted; anything that doesn't check out falls back to starting over rather than throwing.
/// </summary>
public class Downloader
{
    private const int BufferSize = 81920;
    private const string FallbackFileName = "download";
    private const string WorkingFileSuffix = ".avadm";
    private const int FooterLengthFieldSize = 8;
    private static readonly TimeSpan FooterCheckpointInterval = TimeSpan.FromSeconds(5);

    private readonly HttpClient _client;
    private readonly DownloadSettings _settings;

    public Downloader(HttpClient client, DownloadSettings settings)
    {
        _client = client;
        _settings = settings;
        GlobalSpeedLimiter = new SpeedLimiter(settings.DefaultSpeedLimitBytesPerSecond);
    }

    /// <summary>Bucket shared by every download this engine runs; each chunk read must also clear
    /// its own download's <see cref="DownloadHandle.SpeedLimiter"/> (the tighter limit wins).</summary>
    internal SpeedLimiter GlobalSpeedLimiter { get; }

    public DownloadHandle StartDownload(Uri uri, string? destinationPath, DownloadOptions? options = null)
    {
        options ??= new DownloadOptions();
        var mergedOptions = options with
        {
            ChunkCount = options.ChunkCount ?? _settings.DefaultChunkCount,
        };
        var resolvedPath = ResolveDestinationPath(uri, destinationPath);
        var handle = new DownloadHandle(uri, resolvedPath, mergedOptions);
        handle.Start(ct => RunAsync(uri, resolvedPath, mergedOptions, handle, ct));
        return handle;
    }

    internal string ResolveDestinationPath(Uri uri, string? destinationPath)
    {
        if (string.IsNullOrWhiteSpace(destinationPath))
            return Path.Combine(_settings.DefaultDownloadDirectory, FileNameFromUri(uri));

        if (LooksLikeDirectory(destinationPath))
            return Path.Combine(destinationPath, FileNameFromUri(uri));

        return destinationPath;
    }

    /// <summary>Whether a caller-supplied destination means "put the URL's filename inside this
    /// directory" rather than "this exact path is the file": it already exists as a directory, or ends
    /// in a separator. Nothing is guessed from a missing extension - <c>LICENSE</c> and <c>Makefile</c>
    /// are ordinary file names, and guessing saved them as <c>LICENSE/LICENSE</c> (#108).</summary>
    private static bool LooksLikeDirectory(string path) =>
        Directory.Exists(path) ||
        path.EndsWith(Path.DirectorySeparatorChar) ||
        path.EndsWith(Path.AltDirectorySeparatorChar);

    private static string FileNameFromUri(Uri uri) => SuggestFileName(uri);

    /// <summary>The on-disk file name the engine would pick for <paramref name="uri"/> when the
    /// caller gives only a directory (or nothing) as the destination: the last URL path segment,
    /// or <c>"download"</c> when the URL has no usable segment. Public so the UI's Add Download
    /// form can pre-fill an editable file-name field with the same value the engine would use.</summary>
    public static string SuggestFileName(Uri uri)
    {
        var name = Path.GetFileName(uri.LocalPath);
        return string.IsNullOrEmpty(name) ? FallbackFileName : name;
    }

    private async Task RunAsync(
        Uri uri,
        string destinationPath,
        DownloadOptions options,
        DownloadHandle handle,
        CancellationToken cancellationToken)
    {
        // Built fresh per download (not shared/cached) so a settings change picks up on the next
        // download started, the same way DefaultChunkCount and DefaultSpeedLimitBytesPerSecond do.
        // Cheap relative to the download itself, and onRetry needs to close over this handle.
        var pipeline = ChunkResiliencePipelineFactory.Create(
            _settings.DefaultMaxRetryAttempts,
            _settings.DefaultRetryBaseDelay,
            onRetry: (attempt, delay, ex) =>
                handle.LogDiagnostic($"Request failed (attempt {attempt}), retrying in {delay.TotalSeconds:0.0}s: {ex?.Message}"));

        var (contentLength, supportsRanges) = await pipeline.ExecuteAsync(
            async ct => await ReadSizeAsync(uri, handle, ct), cancellationToken);

        var directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var workingPath = destinationPath + WorkingFileSuffix;

        if (contentLength is null)
        {
            // No size to split on, preallocate, or place a footer at - this is always a single,
            // non-resumable stream, the same way the no-Range-support fallback below is, and for
            // largely the same reason. Unlike that fallback, there's no reserved footer region to
            // checkpoint into (the working file's length just *is* the payload length, growing as
            // it downloads), so no footer is written at all; a crash leaves a footer-less .avadm,
            // which TryReadResumeFooterAsync below already treats as "start fresh".
            handle.Log("Server did not report a size for this download; downloading as a single, non-resumable stream.");
            var fileHandle = OpenFreshWorkingFile(workingPath, requiredLength: 0);
            long finalBytes;
            try
            {
                handle.InitializeChunks([(0, -1)]);
                finalBytes = await DownloadWholeFileUnknownSizeAsync(fileHandle, uri, handle, pipeline, cancellationToken);
            }
            finally
            {
                fileHandle.Dispose();
            }

            handle.FinalizeUnknownSizeDownload(finalBytes);
            handle.Log($"Download complete ({finalBytes} bytes).");
            File.Move(workingPath, destinationPath, overwrite: true);
            return;
        }

        long size = contentLength.Value;
        handle.TotalBytes = size;

        if (!supportsRanges)
        {
            handle.Log("Server does not support range requests; falling back to a single sequential download.");
            await DownloadAsSingleStreamAsync(uri, workingPath, destinationPath, size, handle, pipeline, cancellationToken);
            return;
        }

        var resumeFooter = await TryReadResumeFooterAsync(workingPath, uri, size, handle, cancellationToken);

        SafeFileHandle rangedFileHandle;
        (long Start, long End)[] ranges;

        if (resumeFooter is not null)
        {
            var candidateRanges = resumeFooter.Chunks.Select(c => (c.Start, c.End)).ToArray();
            var footerSize = DownloadFooter.ComputeSize(uri, candidateRanges.Length);
            var reopened = TryOpenResumableWorkingFile(workingPath, size + footerSize, handle);
            if (reopened is not null)
            {
                rangedFileHandle = reopened;
                ranges = candidateRanges;
                handle.InitializeChunksFromFooter(resumeFooter.Chunks);
                var alreadyDownloaded = resumeFooter.Chunks.Sum(c => c.BytesDownloaded);
                handle.Log($"Resuming '{destinationPath}': {alreadyDownloaded} of {size} bytes already on disk.");
            }
            else
            {
                (rangedFileHandle, ranges) = OpenFreshChunkedWorkingFile(uri, workingPath, size, options.ChunkCount!.Value);
                handle.InitializeChunks(ranges);
            }
        }
        else
        {
            (rangedFileHandle, ranges) = OpenFreshChunkedWorkingFile(uri, workingPath, size, options.ChunkCount!.Value);
            handle.InitializeChunks(ranges);
        }

        var rangesIgnored = false;
        // Lets one chunk stop the others once it finds out that the server ignores Range.
        using var chunksCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            var chunkTasks = new Task[ranges.Length];
            for (var i = 0; i < ranges.Length; i++)
                chunkTasks[i] = RunChunkAsync(i);

            await RunWithFooterCheckpointingAsync(
                rangedFileHandle, uri, size, resumable: true, handle,
                _ => Task.WhenAll(chunkTasks),
                cancellationToken);
        }
        catch (Exception) when (Volatile.Read(ref rangesIgnored))
        {
            // Handled below, once the working file is closed; a user's cancel is rethrown there.
        }
        finally
        {
            rangedFileHandle.Dispose();
        }

        if (rangesIgnored)
        {
            cancellationToken.ThrowIfCancellationRequested();
            handle.Log("Server ignored the range request and sent the whole file; starting over as a single sequential download.");
            await DownloadAsSingleStreamAsync(uri, workingPath, destinationPath, size, handle, pipeline, cancellationToken);
            return;
        }

        await FinalizeAsync(workingPath, destinationPath, size);

        async Task RunChunkAsync(int index)
        {
            try
            {
                await DownloadChunkAsync(rangedFileHandle, uri, index, ranges[index].Start, ranges[index].End, size, handle, pipeline, chunksCts.Token);
            }
            catch (RangeIgnoredException)
            {
                Volatile.Write(ref rangesIgnored, true);
                chunksCts.Cancel();
                throw;
            }
        }
    }

    /// <summary>One attempt at asking the server for the file's size and Range support. Run inside the
    /// retry pipeline and under the stall watchdog like every other request: a server that accepted the
    /// connection and never answered used to leave the download Running forever (#114).</summary>
    private async Task<(long? Size, bool SupportsRanges)> ReadSizeAsync(Uri uri, DownloadHandle handle, CancellationToken cancellationToken)
    {
        var stallTimeout = _settings.DefaultInactivityTimeout;
        using var stallCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stallCts.CancelAfter(stallTimeout);

        using (var head = new HttpRequestMessage(HttpMethod.Head, uri))
        using (var response = await SendWithStallWatchdogAsync(head, stallCts, stallTimeout, cancellationToken))
        {
            if (response.IsSuccessStatusCode)
                return (response.Content.Headers.ContentLength, response.Headers.AcceptRanges.Contains("bytes"));

            // A server that refuses HEAD (404/403/405...) still answers it with a body - its error
            // page - and that page's Content-Length says nothing about the file. Trusting it once
            // made a multi-GB download "complete" as a 14-byte file (#94). Ask with a GET instead.
            handle.Log($"Server answered the size check with HTTP {(int)response.StatusCode}; asking with a range request instead.");
        }

        // One byte is enough: a server with Range support answers 206 and gives the full size in
        // Content-Range. The Add download dialog's LinkProbe asks the same way (#115).
        using var get = new HttpRequestMessage(HttpMethod.Get, uri);
        get.Headers.Range = new RangeHeaderValue(0, 0);
        using var ranged = await SendWithStallWatchdogAsync(get, stallCts, stallTimeout, cancellationToken);
        switch (ranged.StatusCode)
        {
            case HttpStatusCode.PartialContent:
                return ranged.Content.Headers.ContentRange is { From: 0, Length: { } total } ? (total, true) : (null, false);
            case HttpStatusCode.OK:
                // The whole file, Range ignored: the size is real, but it can't be split or resumed.
                return (ranged.Content.Headers.ContentLength, false);
            case HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError:
                ranged.EnsureSuccessStatusCode(); // throws; the retry pipeline decides
                break;
        }

        // Refused as well, perhaps only because of the Range header: the plain GET that follows has
        // its own status check.
        return (null, false);
    }

    /// <summary>Downloads a file of known size with one plain GET. It re-requests the entire body on every
    /// attempt, so it can never resume - any prior <c>.avadm</c> for this destination is simply replaced.</summary>
    private async Task DownloadAsSingleStreamAsync(
        Uri uri, string workingPath, string destinationPath, long size, DownloadHandle handle, ResiliencePipeline pipeline, CancellationToken cancellationToken)
    {
        var fileHandle = OpenFreshWorkingFile(workingPath, size + DownloadFooter.ComputeSize(uri, 1));
        try
        {
            handle.InitializeChunks([(0, size - 1)]);
            await RunWithFooterCheckpointingAsync(
                fileHandle, uri, size, resumable: false, handle,
                ct => DownloadWholeFileAsync(fileHandle, uri, size, handle, pipeline, ct),
                cancellationToken);
        }
        finally
        {
            fileHandle.Dispose();
        }

        await FinalizeAsync(workingPath, destinationPath, size);
    }

    /// <summary>The server answered a Range request with 200 and the whole file, although its HEAD
    /// advertised range support. Never retried: the download starts over as a single stream.</summary>
    private sealed class RangeIgnoredException() : Exception("The server ignored the range request.");

    /// <summary>Checks that <paramref name="response"/> really carries the bytes from <paramref name="offset"/>
    /// on. Writing anything else at that offset would corrupt the file without any error (#106).</summary>
    private static void EnsureRangeHonored(HttpResponseMessage response, long offset, long totalSize)
    {
        if (response.StatusCode != HttpStatusCode.PartialContent)
            throw new RangeIgnoredException();

        if (response.Content.Headers.ContentRange is not { } range)
            return;

        if (range.From is { } from && from != offset)
            throw new InvalidDataException($"The server sent bytes from {from} when asked for bytes from {offset}.");
        if (range.Length is { } length && length != totalSize)
            throw new InvalidDataException($"The file on the server is now {length} bytes instead of {totalSize}.");
    }

    private static (long Start, long End)[] ComputeRanges(long totalSize, int chunkCount)
    {
        long bytesPerChunk = totalSize / chunkCount;
        var ranges = new (long Start, long End)[chunkCount];
        for (var i = 0; i < chunkCount; i++)
        {
            long start = i * bytesPerChunk;
            long end = (i == chunkCount - 1) ? totalSize - 1 : start + bytesPerChunk - 1;
            ranges[i] = (start, end);
        }
        return ranges;
    }

    private static (SafeFileHandle FileHandle, (long Start, long End)[] Ranges) OpenFreshChunkedWorkingFile(
        Uri uri, string workingPath, long totalSize, int chunkCount)
    {
        var ranges = ComputeRanges(totalSize, chunkCount);
        var footerSize = DownloadFooter.ComputeSize(uri, ranges.Length);
        var fileHandle = OpenFreshWorkingFile(workingPath, totalSize + footerSize);
        return (fileHandle, ranges);
    }

    /// <summary>Creates (or replaces) the working file at its final size - payload region plus
    /// the footer that will be checkpointed after it. Used both for a first attempt and whenever
    /// an existing <c>.avadm</c> turned out to be unusable for resume.</summary>
    private static SafeFileHandle OpenFreshWorkingFile(string workingPath, long requiredLength)
    {
        return File.OpenHandle(
            workingPath,
            mode: FileMode.Create,
            access: FileAccess.ReadWrite,
            share: FileShare.ReadWrite,
            options: FileOptions.Asynchronous,
            preallocationSize: requiredLength);
    }

    /// <summary>Reopens an existing <c>.avadm</c> whose footer already passed validation, for
    /// continued writing. Returns <c>null</c> (after logging and disposing) if the file's actual
    /// length doesn't match what the footer implies - corruption we can detect cheaply without
    /// reading the whole payload.</summary>
    private static SafeFileHandle? TryOpenResumableWorkingFile(string workingPath, long requiredLength, DownloadHandle handle)
    {
        var fileHandle = File.OpenHandle(
            workingPath,
            mode: FileMode.Open,
            access: FileAccess.ReadWrite,
            share: FileShare.ReadWrite,
            options: FileOptions.Asynchronous);

        if (RandomAccess.GetLength(fileHandle) != requiredLength)
        {
            handle.Log("Existing resume data has an unexpected file size; starting this download over from scratch.");
            fileHandle.Dispose();
            return null;
        }

        return fileHandle;
    }

    /// <summary>Reads and validates a previous run's footer from <paramref name="workingPath"/>,
    /// if one exists. Returns <c>null</c> (after logging) on any missing file, parse failure, or
    /// mismatch against the fresh HEAD (<paramref name="totalSize"/>/<paramref name="uri"/>) or
    /// a cleared resumable flag - callers treat that uniformly as "start fresh", never throw.</summary>
    private static async Task<DownloadFooterData?> TryReadResumeFooterAsync(
        string workingPath, Uri uri, long totalSize, DownloadHandle handle, CancellationToken cancellationToken)
    {
        if (!File.Exists(workingPath))
            return null;

        try
        {
            await using var stream = new FileStream(workingPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (stream.Length < FooterLengthFieldSize)
                return null;

            var lengthBuffer = new byte[FooterLengthFieldSize];
            stream.Seek(-FooterLengthFieldSize, SeekOrigin.End);
            await stream.ReadExactlyAsync(lengthBuffer, cancellationToken);
            var footerLength = BinaryPrimitives.ReadInt64BigEndian(lengthBuffer);

            if (footerLength <= 0 || footerLength > stream.Length)
                return null;

            var footerBuffer = new byte[footerLength];
            stream.Seek(-footerLength, SeekOrigin.End);
            await stream.ReadExactlyAsync(footerBuffer, cancellationToken);

            var footer = DownloadFooter.Deserialize(footerBuffer);

            if (!footer.Resumable || footer.TotalBytes != totalSize || footer.SourceUri.AbsoluteUri != uri.AbsoluteUri)
            {
                handle.Log("Existing resume data does not match this download (URL or size changed); starting over.");
                return null;
            }

            return footer;
        }
        catch (Exception ex) when (ex is FormatException or IOException or EndOfStreamException or ArgumentException)
        {
            handle.Log($"Could not read resume data from '{workingPath}': {ex.Message}. Starting over.");
            return null;
        }
    }

    /// <summary>Runs <paramref name="runChunks"/> alongside a background footer-checkpoint loop,
    /// so the sidecar reflects real progress every few seconds without any chunk task writing to
    /// the footer region itself. The loop keeps running across pause and only stops once
    /// <paramref name="runChunks"/> finishes (success, failure, or cancellation), always doing one
    /// last write first so the footer is never more than one interval stale.</summary>
    private static async Task RunWithFooterCheckpointingAsync(
        SafeFileHandle fileHandle,
        Uri uri,
        long totalSize,
        bool resumable,
        DownloadHandle handle,
        Func<CancellationToken, Task> runChunks,
        CancellationToken cancellationToken)
    {
        using var footerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var footerLoop = RunFooterCheckpointLoopAsync(fileHandle, uri, totalSize, resumable, handle, footerCts.Token);
        try
        {
            await runChunks(cancellationToken);
        }
        finally
        {
            footerCts.Cancel();
            await footerLoop;
        }
    }

    private static async Task RunFooterCheckpointLoopAsync(
        SafeFileHandle fileHandle, Uri uri, long totalSize, bool resumable, DownloadHandle handle, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(FooterCheckpointInterval, cancellationToken);
                await WriteFooterAsync(fileHandle, uri, totalSize, resumable, handle, CancellationToken.None);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected: cancelled once the chunk downloads stop, for any reason. The final write
            // below (always run, success or not) captures wherever things actually landed.
        }
        finally
        {
            await WriteFooterAsync(fileHandle, uri, totalSize, resumable, handle, CancellationToken.None);
        }
    }

    private static async Task WriteFooterAsync(
        SafeFileHandle fileHandle, Uri uri, long totalSize, bool resumable, DownloadHandle handle, CancellationToken cancellationToken)
    {
        var chunks = handle.Chunks
            .Select(c => new ChunkFooterData(c.StartByte, c.EndByte, c.BytesDownloaded, c.Status))
            .ToArray();
        var footer = DownloadFooter.Serialize(new DownloadFooterData(uri, totalSize, resumable, chunks));
        await RandomAccess.WriteAsync(fileHandle, footer, totalSize, cancellationToken);
    }

    /// <summary>Closes off a successful download: truncates away the footer (the shared handle
    /// must be closed first - there's no <c>RandomAccess.SetLength</c>) and renames the working
    /// file onto its final destination.</summary>
    private static void FinalizeAsync_Sync(string workingPath, string destinationPath, long totalSize)
    {
        using (var fs = new FileStream(workingPath, FileMode.Open, FileAccess.Write))
            fs.SetLength(totalSize);
        File.Move(workingPath, destinationPath, overwrite: true);
    }

    private static Task FinalizeAsync(string workingPath, string destinationPath, long totalSize)
    {
        FinalizeAsync_Sync(workingPath, destinationPath, totalSize);
        return Task.CompletedTask;
    }

    /// <summary>Sends <paramref name="request"/> on <paramref name="stallCts"/>'s token, so a
    /// connect/response-headers phase that never gets anywhere is cancelled after
    /// <paramref name="stallTimeout"/> - converted to <see cref="TimeoutRejectedException"/>
    /// (handled by the resilience pipeline's retry policy) rather than a bare cancellation, which
    /// would otherwise be indistinguishable from <paramref name="cancellationToken"/> firing for
    /// a real pause/cancel and must never be retried. Disarms the watchdog on success; each
    /// body read arms it again for itself.</summary>
    private async Task<HttpResponseMessage> SendWithStallWatchdogAsync(
        HttpRequestMessage request,
        CancellationTokenSource stallCts,
        TimeSpan stallTimeout,
        CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stallCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutRejectedException($"No response after {stallTimeout.TotalSeconds:0}s of inactivity.");
        }

        stallCts.CancelAfter(Timeout.InfiniteTimeSpan);
        return response;
    }

    /// <summary>Same idea as <see cref="SendWithStallWatchdogAsync"/>, for one body read: only a
    /// read that returns nothing at all for <paramref name="stallTimeout"/> counts as stalled, so a
    /// transfer that's merely slow-but-steady is never penalized for its total duration. The
    /// watchdog runs only while the read is waiting for the server: left armed between reads, it
    /// also counted a connection's wait for its share of a low speed limit as silence (#116).</summary>
    private static async Task<int> ReadWithStallWatchdogAsync(
        Stream stream,
        Memory<byte> buffer,
        CancellationTokenSource stallCts,
        TimeSpan stallTimeout,
        CancellationToken cancellationToken)
    {
        int bytesRead;
        stallCts.CancelAfter(stallTimeout);
        try
        {
            bytesRead = await stream.ReadAsync(buffer, stallCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutRejectedException($"No data received for {stallTimeout.TotalSeconds:0}s.");
        }

        stallCts.CancelAfter(Timeout.InfiniteTimeSpan);
        return bytesRead;
    }

    private async Task DownloadChunkAsync(
        SafeFileHandle fileHandle,
        Uri uri,
        int chunkIndex,
        long start,
        long end,
        long totalSize,
        DownloadHandle handle,
        ResiliencePipeline pipeline,
        CancellationToken cancellationToken)
    {
        var chunkSize = end - start + 1;
        var alreadyDownloaded = handle.Chunks[chunkIndex].BytesDownloaded;
        if (alreadyDownloaded >= chunkSize)
        {
            // Fully downloaded in a previous run - no HTTP request needed at all.
            handle.SetChunkStatus(chunkIndex, ChunkStatus.Completed);
            return;
        }

        long currentOffset = start + alreadyDownloaded;
        var stallTimeout = _settings.DefaultInactivityTimeout;

        handle.SetChunkStatus(chunkIndex, ChunkStatus.Downloading);
        try
        {
            // The wait for resume deliberately sits outside pipeline.ExecuteAsync, on the
            // download's own (not time-boxed) cancellationToken - never on the per-attempt `ct`
            // Polly hands the delegate below, or the stall watchdog's own linked token. Either of
            // those firing mid-pause would trip TimeoutRejectedException, get retried, and
            // immediately hit the still-paused wait again - a fast retry loop that burns every
            // attempt while paused. Instead, a pause request ends the current attempt cleanly
            // (IsPaused check below, no exception raised) and the next attempt's Range request
            // just continues from wherever currentOffset landed, once resumed.
            while (currentOffset <= end)
            {
                await handle.PauseTokenSource.WaitWhilePausedAsync(cancellationToken);

                await pipeline.ExecuteAsync(async ct =>
                {
                    using var stallCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    stallCts.CancelAfter(stallTimeout);

                    var req = new HttpRequestMessage(HttpMethod.Get, uri);
                    req.Headers.Range = new RangeHeaderValue(currentOffset, end);

                    using var resp = await SendWithStallWatchdogAsync(req, stallCts, stallTimeout, ct);
                    resp.EnsureSuccessStatusCode();
                    EnsureRangeHonored(resp, currentOffset, totalSize);

                    await using var stream = await resp.Content.ReadAsStreamAsync(ct);

                    var attemptStart = currentOffset;
                    var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                    try
                    {
                        while (!handle.PauseTokenSource.IsPaused)
                        {
                            var bytesRead = await ReadWithStallWatchdogAsync(stream, buffer, stallCts, stallTimeout, ct);
                            if (bytesRead == 0)
                            {
                                // A server may send less than asked for; the outer loop then requests the
                                // rest. Sending nothing at all counts as a failed attempt, so it is retried
                                // with a delay and a limit rather than in an endless tight loop (#106).
                                if (currentOffset == attemptStart && currentOffset <= end)
                                    throw new IOException("The server sent an empty response for a range request.");
                                break;
                            }

                            // Past the end is the next chunk's data, or the footer.
                            if (currentOffset + bytesRead > end + 1)
                                throw new InvalidDataException("The server sent more bytes than the range asked for.");

                            await SpeedLimiter.WaitForTokensAsync(handle.SpeedLimiter, GlobalSpeedLimiter, bytesRead, ct);

                            await RandomAccess.WriteAsync(fileHandle, buffer.AsMemory(0, bytesRead), currentOffset, ct);
                            currentOffset += bytesRead;
                            handle.AddChunkBytesDownloaded(chunkIndex, bytesRead);
                        }
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(buffer);
                    }
                }, cancellationToken);
            }

            handle.SetChunkStatus(chunkIndex, ChunkStatus.Completed);
        }
        catch
        {
            handle.SetChunkStatus(chunkIndex, ChunkStatus.Failed);
            throw;
        }
    }

    private async Task DownloadWholeFileAsync(
        SafeFileHandle fileHandle,
        Uri uri,
        long totalSize,
        DownloadHandle handle,
        ResiliencePipeline pipeline,
        CancellationToken cancellationToken)
    {
        const int chunkIndex = 0;
        var stallTimeout = _settings.DefaultInactivityTimeout;

        handle.SetChunkStatus(chunkIndex, ChunkStatus.Downloading);
        try
        {
            // See the matching comment in DownloadChunkAsync: the pause wait must sit outside
            // pipeline.ExecuteAsync, on the download's own cancellationToken, never on the
            // per-attempt `ct` or the stall watchdog's own linked token, or a pause outlasting
            // the inactivity timeout trips TimeoutRejectedException, gets retried, and
            // immediately re-hits the still-paused wait - a fast retry loop that burns every
            // attempt while paused. This path has no Range support, so unlike a chunk, an attempt
            // restarted after a pause always re-requests the whole body from byte 0;
            // SetChunkBytesDownloaded rolls back whatever the abandoned attempt had credited so
            // progress doesn't run ahead of the file.
            var completed = false;
            while (!completed)
            {
                await handle.PauseTokenSource.WaitWhilePausedAsync(cancellationToken);

                await pipeline.ExecuteAsync(async ct =>
                {
                    // Inside the retried delegate, so a retry after a dropped connection rolls the
                    // progress back too, not only a restart after a pause (#105).
                    handle.SetChunkBytesDownloaded(chunkIndex, 0);

                    using var stallCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    stallCts.CancelAfter(stallTimeout);

                    var req = new HttpRequestMessage(HttpMethod.Get, uri);

                    using var resp = await SendWithStallWatchdogAsync(req, stallCts, stallTimeout, ct);
                    resp.EnsureSuccessStatusCode();

                    // The size came from HEAD; the GET is what actually gets written. If the two
                    // disagree, the file on disk can't be trusted to match totalSize, so fail
                    // rather than truncate or overrun into the footer region (#94).
                    if (resp.Content.Headers.ContentLength is long getLength && getLength != totalSize)
                        throw new InvalidDataException(
                            $"The server reported {totalSize} bytes for this file but is sending {getLength}.");

                    await using var stream = await resp.Content.ReadAsStreamAsync(ct);

                    long offset = 0;
                    var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                    try
                    {
                        while (!handle.PauseTokenSource.IsPaused)
                        {
                            var bytesRead = await ReadWithStallWatchdogAsync(stream, buffer, stallCts, stallTimeout, ct);
                            if (bytesRead == 0)
                            {
                                // A body that ends early is a dropped connection: IOException
                                // lets the retry pipeline restart it.
                                if (offset != totalSize)
                                    throw new IOException(
                                        $"The server ended the download after {offset} of {totalSize} bytes.");
                                completed = true;
                                break;
                            }

                            // Never write past totalSize: the footer lives there, and the file is
                            // cut to totalSize at the end (#94).
                            if (offset + bytesRead > totalSize)
                                throw new InvalidDataException(
                                    $"The server sent more than the {totalSize} bytes it reported for this file.");

                            await SpeedLimiter.WaitForTokensAsync(handle.SpeedLimiter, GlobalSpeedLimiter, bytesRead, ct);

                            await RandomAccess.WriteAsync(fileHandle, buffer.AsMemory(0, bytesRead), offset, ct);
                            offset += bytesRead;
                            handle.AddChunkBytesDownloaded(chunkIndex, bytesRead);
                        }
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(buffer);
                    }
                }, cancellationToken);
            }

            handle.SetChunkStatus(chunkIndex, ChunkStatus.Completed);
        }
        catch
        {
            handle.SetChunkStatus(chunkIndex, ChunkStatus.Failed);
            throw;
        }

        handle.Log($"Download complete ({totalSize} bytes).");
    }

    /// <summary>Same shape as <see cref="DownloadWholeFileAsync"/> (single sequential stream,
    /// no Range support assumed, a pause always restarts the whole body from byte 0 on resume),
    /// but for the case where the server never reported a size at all: there's no
    /// <paramref name="fileHandle"/> preallocation and nothing to compare progress against while
    /// running, so it just streams until the response ends and returns however many bytes that
    /// turned out to be, for the caller to backfill into the handle via
    /// <see cref="DownloadHandle.FinalizeUnknownSizeDownload"/>.</summary>
    private async Task<long> DownloadWholeFileUnknownSizeAsync(
        SafeFileHandle fileHandle,
        Uri uri,
        DownloadHandle handle,
        ResiliencePipeline pipeline,
        CancellationToken cancellationToken)
    {
        const int chunkIndex = 0;
        long offset = 0;
        var stallTimeout = _settings.DefaultInactivityTimeout;

        handle.SetChunkStatus(chunkIndex, ChunkStatus.Downloading);
        try
        {
            var completed = false;
            while (!completed)
            {
                await handle.PauseTokenSource.WaitWhilePausedAsync(cancellationToken);

                await pipeline.ExecuteAsync(async ct =>
                {
                    // Every attempt gets the body from byte 0, so every attempt has to start writing
                    // there: left outside this delegate, a retry appended the whole file after the
                    // dropped attempt's bytes (#105). Emptying the file covers a shorter second body.
                    offset = 0;
                    RandomAccess.SetLength(fileHandle, 0);
                    handle.SetChunkBytesDownloaded(chunkIndex, 0);

                    using var stallCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    stallCts.CancelAfter(stallTimeout);

                    var req = new HttpRequestMessage(HttpMethod.Get, uri);

                    using var resp = await SendWithStallWatchdogAsync(req, stallCts, stallTimeout, ct);
                    resp.EnsureSuccessStatusCode();

                    await using var stream = await resp.Content.ReadAsStreamAsync(ct);

                    var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                    try
                    {
                        while (!handle.PauseTokenSource.IsPaused)
                        {
                            var bytesRead = await ReadWithStallWatchdogAsync(stream, buffer, stallCts, stallTimeout, ct);
                            if (bytesRead == 0)
                            {
                                completed = true;
                                break;
                            }

                            await SpeedLimiter.WaitForTokensAsync(handle.SpeedLimiter, GlobalSpeedLimiter, bytesRead, ct);

                            await RandomAccess.WriteAsync(fileHandle, buffer.AsMemory(0, bytesRead), offset, ct);
                            offset += bytesRead;
                            handle.AddChunkBytesDownloaded(chunkIndex, bytesRead);
                        }
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(buffer);
                    }
                }, cancellationToken);
            }

            handle.SetChunkStatus(chunkIndex, ChunkStatus.Completed);
        }
        catch
        {
            handle.SetChunkStatus(chunkIndex, ChunkStatus.Failed);
            throw;
        }

        return offset;
    }
}
