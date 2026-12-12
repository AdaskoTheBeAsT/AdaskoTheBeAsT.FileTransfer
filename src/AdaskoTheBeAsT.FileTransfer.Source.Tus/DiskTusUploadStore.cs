using System.Security.Cryptography;
using System.Text.Json;

namespace AdaskoTheBeAsT.FileTransfer.Source.Tus;

/// <summary>Configuration for <see cref="DiskTusUploadStore"/>.</summary>
public sealed class DiskTusUploadStoreOptions
{
    /// <summary>Private application-owned directory where partial Tus uploads are staged.</summary>
    public required string Directory { get; init; }

    /// <summary>Maximum cumulative declared bytes across all active resumable sessions.</summary>
    public long ByteBudget { get; init; } = 10L * 1024 * 1024 * 1024;

    /// <summary>Maximum number of concurrent active resumable sessions.</summary>
    public int MaxConcurrentSessions { get; init; } = 256;

    /// <summary>Clock used for session expiration checks. Defaults to <see cref="TimeProvider.System"/>.</summary>
    public TimeProvider? TimeProvider { get; init; }
}

/// <summary>Disk-backed <see cref="ITusUploadStore"/> enforcing byte budgets, session concurrency, owner isolation, and atomic metadata updates.</summary>
public sealed class DiskTusUploadStore : ITusUploadStore
{
    private const int CopyBufferSize = 81920;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _directory;
    private readonly long _byteBudget;
    private readonly int _maxConcurrentSessions;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, SessionSlot> _slots = new(StringComparer.Ordinal);
    private long _reservedBytes;
    private bool _initialized;

    public DiskTusUploadStore(DiskTusUploadStoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Directory);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.ByteBudget);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxConcurrentSessions);

        _directory = Path.GetFullPath(options.Directory);
        _byteBudget = options.ByteBudget;
        _maxConcurrentSessions = options.MaxConcurrentSessions;
        _timeProvider = options.TimeProvider ?? TimeProvider.System;
    }

    public async Task<TusUploadSession> CreateAsync(
        TusCreateSessionRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.OwnerId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.UploadLength);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(request.Expiration, TimeSpan.Zero);

        EnsureInitialized();
        var now = _timeProvider.GetUtcNow();
        var id = Guid.NewGuid().ToString("N");
        var session = new TusUploadSession(
            id,
            request.OwnerId,
            request.FileName,
            request.FieldName,
            request.UploadLength,
            0,
            now,
            now.Add(request.Expiration),
            request.Fields,
            request.OperationId);

        var slot = new SessionSlot(session);
        lock (_gate)
        {
            if (_slots.Count >= _maxConcurrentSessions || request.UploadLength > _byteBudget - _reservedBytes)
            {
                throw new UploadRejectedException(UploadError.Busy, "Resumable upload store is at capacity.");
            }

            _slots.Add(id, slot);
            _reservedBytes += request.UploadLength;
        }

        try
        {
            Directory.CreateDirectory(_directory);
            await using (new FileStream(
                             PartPath(id),
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             4096,
                             useAsync: true))
            {
            }

            await WriteMetadataAsync(session, cancellationToken).ConfigureAwait(false);
            return session;
        }
        catch
        {
            RemoveSlot(id, slot);
            TryDeleteFiles(id);
            throw;
        }
    }

    public async Task<TusUploadSession?> GetAsync(
        string id,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsValidId(id))
        {
            return null;
        }

        EnsureInitialized();
        SessionSlot? slot;
        lock (_gate)
        {
            _slots.TryGetValue(id, out slot);
        }

        if (slot is null)
        {
            return null;
        }

        var session = slot.Session;
        if (IsExpired(session))
        {
            await DeleteAsync(id, cancellationToken).ConfigureAwait(false);
            return null;
        }

        return session;
    }

    public async Task<TusAppendResult> AppendAsync(
        string id,
        string ownerId,
        long expectedOffset,
        Stream content,
        long? contentLength,
        TusChecksum? checksum,
        IProgress<long>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        ArgumentNullException.ThrowIfNull(content);
        if (!IsValidId(id) || expectedOffset < 0)
        {
            return new TusAppendResult(TusAppendStatus.NotFound);
        }

        EnsureInitialized();
        SessionSlot? slot;
        lock (_gate)
        {
            _slots.TryGetValue(id, out slot);
        }

        if (slot is null)
        {
            return new TusAppendResult(TusAppendStatus.NotFound);
        }

        if (!slot.Lock.Wait(0))
        {
            return new TusAppendResult(TusAppendStatus.OffsetConflict, slot.Session.UploadOffset, slot.Session);
        }

        try
        {
            var session = slot.Session;
            if (IsExpired(session))
            {
                RemoveSlot(id, slot);
                TryDeleteFiles(id);
                return new TusAppendResult(TusAppendStatus.NotFound);
            }

            if (!string.Equals(session.OwnerId, ownerId, StringComparison.Ordinal))
            {
                return new TusAppendResult(TusAppendStatus.Forbidden);
            }

            if (session.UploadOffset != expectedOffset)
            {
                return new TusAppendResult(TusAppendStatus.OffsetConflict, session.UploadOffset, session);
            }

            var remaining = session.UploadLength - expectedOffset;
            if (contentLength is > 0 && contentLength.Value > remaining)
            {
                throw new UploadRejectedException(UploadError.TooLarge, "Chunk exceeds the declared Upload-Length.");
            }

            if (remaining == 0 && (contentLength is null or 0))
            {
                var probe = new byte[1];
                var extra = await content.ReadAsync(probe, cancellationToken).ConfigureAwait(false);
                if (extra > 0)
                {
                    throw new UploadRejectedException(
                        UploadError.TooLarge,
                        "Chunk exceeds the declared Upload-Length.");
                }

                if (checksum is not null)
                {
                    var emptyHash = SHA256.HashData(ReadOnlySpan<byte>.Empty);
                    if (!CryptographicOperations.FixedTimeEquals(emptyHash, checksum.ExpectedDigest))
                    {
                        return new TusAppendResult(TusAppendStatus.ChecksumMismatch, expectedOffset, session);
                    }
                }

                return new TusAppendResult(TusAppendStatus.Appended, expectedOffset, session);
            }

            using var hasher = checksum is not null ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
            var buffer = new byte[CopyBufferSize];
            long appended = 0;

            var partPath = PartPath(id);
            await using var file = new FileStream(
                partPath,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.None,
                CopyBufferSize,
                FileOptions.Asynchronous);
            file.Seek(expectedOffset, SeekOrigin.Begin);

            try
            {
                while (true)
                {
                    var read = await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    if (appended + read > remaining)
                    {
                        file.SetLength(expectedOffset);
                        await file.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                        throw new UploadRejectedException(
                            UploadError.TooLarge,
                            "Chunk exceeds the declared Upload-Length.");
                    }

                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    hasher?.AppendData(buffer, 0, read);
                    appended += read;
                    progress?.Report(expectedOffset + appended);
                }

                if (checksum is not null)
                {
                    var actualHash = hasher!.GetHashAndReset();
                    if (!CryptographicOperations.FixedTimeEquals(actualHash, checksum.ExpectedDigest))
                    {
                        file.SetLength(expectedOffset);
                        await file.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                        return new TusAppendResult(TusAppendStatus.ChecksumMismatch, expectedOffset, session);
                    }
                }

                await file.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (checksum is null && appended > 0)
            {
                // Preserve committed partial bytes on disconnect when no atomic checksum was requested.
                await file.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                var partialSession = session with { UploadOffset = expectedOffset + appended };
                slot.Session = partialSession;
                await WriteMetadataAsync(partialSession, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
            catch (Exception) when (checksum is not null)
            {
                file.SetLength(expectedOffset);
                await file.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }

            var updated = session with { UploadOffset = expectedOffset + appended };
            slot.Session = updated;
            await WriteMetadataAsync(updated, cancellationToken).ConfigureAwait(false);
            return new TusAppendResult(TusAppendStatus.Appended, updated.UploadOffset, updated);
        }
        finally
        {
            slot.Lock.Release();
        }
    }

    public Task<Stream> OpenReadAsync(
        string id,
        string ownerId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsValidId(id))
        {
            throw new FileNotFoundException("Upload session was not found.");
        }

        EnsureInitialized();
        SessionSlot? slot;
        lock (_gate)
        {
            _slots.TryGetValue(id, out slot);
        }

        if (slot is null || !string.Equals(slot.Session.OwnerId, ownerId, StringComparison.Ordinal))
        {
            throw new FileNotFoundException("Upload session was not found.");
        }

        Stream stream = new FileStream(
            PartPath(id),
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            CopyBufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Task.FromResult(stream);
    }

    public async Task DeleteAsync(
        string id,
        CancellationToken cancellationToken)
    {
        if (!IsValidId(id))
        {
            return;
        }

        EnsureInitialized();
        SessionSlot? slot;
        lock (_gate)
        {
            _slots.TryGetValue(id, out slot);
        }

        if (slot is null)
        {
            TryDeleteFiles(id);
            return;
        }

        await slot.Lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RemoveSlot(id, slot);
            TryDeleteFiles(id);
        }
        finally
        {
            slot.Lock.Release();
        }
    }

    public async Task<int> RemoveExpiredAsync(CancellationToken cancellationToken)
    {
        EnsureInitialized();
        List<string> expiredIds;
        lock (_gate)
        {
            expiredIds = [];
            foreach (var (id, slot) in _slots)
            {
                if (IsExpired(slot.Session))
                {
                    expiredIds.Add(id);
                }
            }
        }

        var removed = 0;
        foreach (var id in expiredIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await DeleteAsync(id, cancellationToken).ConfigureAwait(false);
            removed++;
        }

        return removed;
    }

    private void EnsureInitialized()
    {
        lock (_gate)
        {
            if (_initialized)
            {
                return;
            }

            _initialized = true;
            if (!Directory.Exists(_directory))
            {
                return;
            }

            foreach (var metaFile in Directory.EnumerateFiles(_directory, "*.meta.json"))
            {
                var fileName = Path.GetFileName(metaFile);
                var id = fileName[..^".meta.json".Length];
                if (!IsValidId(id) || !File.Exists(PartPath(id)))
                {
                    continue;
                }

                try
                {
                    var json = File.ReadAllText(metaFile);
                    var session = JsonSerializer.Deserialize<TusUploadSession>(json, JsonOptions);
                    if (session is null || !string.Equals(session.Id, id, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (IsExpired(session))
                    {
                        TryDeleteFiles(id);
                        continue;
                    }

                    var actualLength = new FileInfo(PartPath(id)).Length;
                    var normalized = session with { UploadOffset = Math.Min(session.UploadOffset, actualLength) };
                    _slots[id] = new SessionSlot(normalized);
                    _reservedBytes += normalized.UploadLength;
                }
                catch (Exception)
                {
                    // Ignore corrupted metadata files; cleanup can remove them.
                }
            }
        }
    }

    private bool IsExpired(TusUploadSession session) => _timeProvider.GetUtcNow() >= session.ExpiresAtUtc;

    private void RemoveSlot(
        string id,
        SessionSlot slot)
    {
        lock (_gate)
        {
            if (_slots.TryGetValue(id, out var existing) && ReferenceEquals(existing, slot))
            {
                _slots.Remove(id);
                _reservedBytes -= slot.Session.UploadLength;
            }
        }
    }

    private async Task WriteMetadataAsync(
        TusUploadSession session,
        CancellationToken cancellationToken)
    {
        var tempPath = Path.Combine(_directory, $"{session.Id}.{Guid.NewGuid():N}.tmp");
        var metaPath = MetaPath(session.Id);
        try
        {
            await using (var stream = new FileStream(
                             tempPath,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             4096,
                             useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, session, JsonOptions, cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, metaPath, overwrite: true);
        }
        finally
        {
            try
            {
                File.Delete(tempPath);
            }
            catch (IOException) { }
        }
    }

    private void TryDeleteFiles(string id)
    {
        TryDeleteFile(PartPath(id));
        TryDeleteFile(MetaPath(id));
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private string PartPath(string id) => Path.Combine(_directory, id + ".part");

    private string MetaPath(string id) => Path.Combine(_directory, id + ".meta.json");

    private static bool IsValidId(string id) =>
        id is { Length: 32 } && Guid.TryParseExact(id, "N", out _);

    private sealed class SessionSlot(TusUploadSession session)
    {
        public TusUploadSession Session { get; set; } = session;
        public SemaphoreSlim Lock { get; } = new(1, 1);
    }
}
