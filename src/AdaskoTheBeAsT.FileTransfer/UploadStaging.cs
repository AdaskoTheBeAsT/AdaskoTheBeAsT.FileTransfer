using System.Security.Cryptography;

namespace AdaskoTheBeAsT.FileTransfer;

public sealed class UploadStaging
{
    private readonly string _directory;
    private readonly long _budget;
    private readonly int _maxConcurrent;
    private readonly bool _computeSha256;
    private readonly Lock _gate = new();
    private readonly HashSet<string> _activeDirectories = [];
    private long _reserved;

    /// <summary>Use one instance per private application-owned staging directory.</summary>
    public UploadStaging(UploadStagingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Directory);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.ByteBudget);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxConcurrent);
        _directory = Path.GetFullPath(options.Directory);
        _budget = options.ByteBudget;
        _maxConcurrent = options.MaxConcurrent;
        _computeSha256 = options.ComputeSha256;
    }

    /// <summary>Gets the canonical root directory owned by this staging instance.</summary>
    public string RootDirectory => _directory;

    /// <summary>Gets whether staged files automatically compute an incremental SHA-256 digest while streaming to disk.</summary>
    public bool ComputesSha256 => _computeSha256;

    internal UploadWorkspace Begin(UploadLimits limits)
    {
        var path = Path.Combine(_directory, "upload-" + Guid.NewGuid().ToString("N"));
        lock (_gate)
        {
            if (_activeDirectories.Count == _maxConcurrent || limits.MaxRequestBytes > _budget - _reserved)
            {
                throw new UploadRejectedException(UploadError.Busy, "Upload staging is at capacity.");
            }

            _activeDirectories.Add(path);
            _reserved += limits.MaxRequestBytes;
        }

        try
        {
            Directory.CreateDirectory(_directory);
            Directory.CreateDirectory(path);
            return new UploadWorkspace(
                _directory,
                path,
                limits,
                _computeSha256,
                () => Release(path, limits.MaxRequestBytes));
        }
        catch
        {
            Release(path, limits.MaxRequestBytes);
            throw;
        }
    }

    /// <summary>Removes old workspaces from this instance's private staging directory.
    /// Do not share the directory with another running process or staging instance.</summary>
    public int RemoveAbandonedWorkspaces(TimeSpan minimumAge)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(minimumAge, TimeSpan.FromHours(1));
        var now = DateTime.UtcNow;
        var removed = 0;
        if (!Directory.Exists(_directory))
        {
            return removed;
        }

        foreach (var directory in new DirectoryInfo(_directory).EnumerateDirectories("upload-*"))
        {
            if (!directory.Name.StartsWith("upload-", StringComparison.Ordinal)
                || !Guid.TryParseExact(directory.Name.AsSpan(7), "N", out _))
            {
                continue;
            }

            lock (_gate)
            {
                directory.Refresh();
                if (_activeDirectories.Contains(directory.FullName) || !directory.Exists
                                                                    || (directory.Attributes &
                                                                        FileAttributes.ReparsePoint) != 0
                                                                    || now - directory.LastWriteTimeUtc < minimumAge)
                {
                    continue;
                }
            }

            // New workspaces always have unique keys, so this stale directory cannot be reused.
            try
            {
                directory.Delete(recursive: true);
                removed++;
            }
            catch (DirectoryNotFoundException)
            {
                // Directory was removed concurrently; nothing left to clean up.
            }
        }

        return removed;
    }

    private void Release(
        string path,
        long bytes)
    {
        lock (_gate)
        {
            _reserved -= bytes;
            _activeDirectories.Remove(path);
        }
    }
}

public sealed class UploadWorkspace
{
    private readonly string _rootDirectory;
    private readonly string _directory;
    private readonly bool _computeSha256;
    private readonly Action _release;
    private readonly List<StagedFile> _files = [];
    private long _written;
    private bool _closed;

    internal UploadWorkspace(
        string rootDirectory,
        string directory,
        UploadLimits limits,
        bool computeSha256,
        Action release)
    {
        _rootDirectory = rootDirectory;
        _directory = directory;
        Limits = limits;
        _computeSha256 = computeSha256;
        _release = release;
    }

    public UploadLimits Limits { get; }
    internal IReadOnlyList<StagedFile> Files => _files;

    /// <summary>Creates a staging writer. Dispose it before the receiver returns; write files sequentially.</summary>
    public (string Key, Stream Stream) CreateFile(IncomingUpload original)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        ArgumentNullException.ThrowIfNull(original);
        if (_files.Count == Limits.MaxFiles || (_files.Count > 0 && !_files[^1].Writer.Closed))
        {
            throw new UploadRejectedException(
                UploadError.InvalidUpload,
                "Too many files or an earlier file is still open.");
        }

        var key = Guid.NewGuid().ToString("N");
        var path = Path.Combine(_directory, key);
        var relativePath = Path.GetRelativePath(_rootDirectory, path).Replace('\\', '/');
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true);
        var writer = new StagingWriter(this, stream, _computeSha256);
        _files.Add(new StagedFile(key, original, path, relativePath, writer));
        return (key, writer);
    }

    internal async Task CleanAsync()
    {
        _closed = true;
        List<Exception> failures = [];
        try
        {
            foreach (var file in _files)
            {
                if (file.Source is { } source)
                {
                    try
                    {
                        await source.DisposeAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex) { failures.Add(ex); }
                }

                try
                {
                    await file.Writer.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex) { failures.Add(ex); }
            }

            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (DirectoryNotFoundException)
            {
                // Workspace directory was never created or was already removed.
            }
            catch (Exception ex) { failures.Add(ex); }
        }
        finally
        {
            _release();
        }

        if (failures.Count > 0)
        {
            throw new AggregateException("Could not remove all upload staging data.", failures);
        }
    }

    internal sealed record StagedFile(
        string Key,
        IncomingUpload Original,
        string Path,
        string RelativePath,
        StagingWriter Writer)
    {
        public FileStream? Source { get; private set; }

        public FileStream LockForRead() => Source ??= new FileStream(
            Path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    internal sealed class StagingWriter : Stream
    {
        private readonly UploadWorkspace _workspace;
        private readonly FileStream _inner;
        private IncrementalHash? _sha256;
        private long _length;

        public StagingWriter(
            UploadWorkspace workspace,
            FileStream inner,
            bool computeSha256)
        {
            _workspace = workspace;
            _inner = inner;
            if (computeSha256)
            {
                _sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            }
        }

        public bool Closed { get; private set; }
        public string? Sha256Hex { get; private set; }
        public override long Length => _length;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => !Closed;

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => _inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);

        public override long Seek(
            long offset,
            SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override int Read(
            byte[] buffer,
            int offset,
            int count) => throw new NotSupportedException();

        public override void Write(
            byte[] buffer,
            int offset,
            int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            RequireCapacity(buffer.Length);
            _inner.Write(buffer);
            _sha256?.AppendData(buffer);
            Count(buffer.Length);
        }

        public override Task WriteAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            RequireCapacity(buffer.Length);
            await _inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            _sha256?.AppendData(buffer.Span);
            Count(buffer.Length);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !Closed)
            {
                Closed = true;
                FinalizeHash();
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (!Closed)
            {
                Closed = true;
                FinalizeHash();
                await _inner.DisposeAsync().ConfigureAwait(false);
            }
        }

        private void FinalizeHash()
        {
            if (_sha256 is null)
            {
                return;
            }

            Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
            if (_sha256.TryGetHashAndReset(hash, out var bytesWritten))
            {
                Sha256Hex = Convert.ToHexStringLower(hash[..bytesWritten]);
            }

            _sha256.Dispose();
            _sha256 = null;
        }

        private void RequireCapacity(int count)
        {
            ObjectDisposedException.ThrowIf(Closed, this);
            if (count > _workspace.Limits.MaxFileBytes - _length ||
                count > _workspace.Limits.MaxBatchBytes - _workspace._written)
            {
                throw new UploadRejectedException(
                    UploadError.TooLarge,
                    "The file or batch exceeds the configured byte limit.");
            }
        }

        private void Count(int count)
        {
            _length += count;
            _workspace._written += count;
        }
    }
}
