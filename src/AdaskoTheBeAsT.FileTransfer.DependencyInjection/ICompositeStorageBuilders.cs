using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.DependencyInjection;

/// <summary>Selects whether a composite storage target registers upload-only storage or upload plus failover download storage.</summary>
public enum CompositeStorageMode
{
    /// <summary>Registers only <see cref="IUploadStorage"/> under the composite target name.</summary>
    UploadOnly,

    /// <summary>Registers both <see cref="IUploadStorage"/> and failover <see cref="IDownloadStorage"/> under the composite target name.</summary>
    UploadAndFailoverDownload,
}

/// <summary>Fluent builder for configuring a named upload-only composite target (<see cref="CompositeUploadStorage"/>).</summary>
public interface ICompositeUploadTargetBuilder
{
    /// <summary>The unique name of the composite upload target being configured.</summary>
    string Name { get; }

    /// <summary>The underlying service collection.</summary>
    IServiceCollection Services { get; }

    /// <summary>Adds an existing named upload target registered on <see cref="IFileTransferBuilder"/>.</summary>
    ICompositeUploadTargetBuilder AddTarget(
        string targetName,
        bool isPrimary = false);

    /// <summary>Adds an inline upload target created by a factory.</summary>
    ICompositeUploadTargetBuilder AddTarget(
        string targetName,
        Func<IServiceProvider, IUploadStorage> factory,
        bool isPrimary = false,
        ServiceLifetime lifetime = ServiceLifetime.Singleton);

    /// <summary>Adds an inline upload target resolved by type.</summary>
    ICompositeUploadTargetBuilder AddTarget<TStorage>(
        string targetName,
        bool isPrimary = false,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TStorage : class, IUploadStorage;

    /// <summary>Sets whether writes execute sequentially or in parallel.</summary>
    ICompositeUploadTargetBuilder UseExecutionMode(UploadExecutionMode executionMode);

    /// <summary>Configures writes to execute in parallel across all member targets.</summary>
    ICompositeUploadTargetBuilder UseParallelExecution();

    /// <summary>Sets how partial failures across targets are evaluated.</summary>
    ICompositeUploadTargetBuilder UseWritePolicy(UploadStorageWritePolicy writePolicy);

    /// <summary>Requires every target to confirm the write; rolls back confirmed writes on any failure.</summary>
    ICompositeUploadTargetBuilder UseAllMustSucceed();

    /// <summary>Requires the primary target to confirm; secondary failures are recorded on the receipt.</summary>
    ICompositeUploadTargetBuilder UsePrimaryRequired();

    /// <summary>Requires at least <paramref name="minimumSucceededTargets"/> (or strict majority when null) targets to confirm.</summary>
    ICompositeUploadTargetBuilder UseQuorum(int? minimumSucceededTargets = null);

    /// <summary>Sets the timeout applied to each compensating rollback <see cref="IUploadStorage.DeleteAsync"/> call.</summary>
    ICompositeUploadTargetBuilder WithRollbackTimeout(TimeSpan timeout);

    /// <summary>Sets a callback invoked for non-fatal target failures under <see cref="UploadStorageWritePolicy.PrimaryRequired"/> or <see cref="UploadStorageWritePolicy.Quorum"/>.</summary>
    ICompositeUploadTargetBuilder OnTargetFailure(Action<StorageTargetFailure> callback);

    /// <summary>Configures composite upload options directly.</summary>
    ICompositeUploadTargetBuilder ConfigureOptions(CompositeUploadStorageOptions options);
}

/// <summary>Fluent builder for configuring failover download options on a composite target.</summary>
public interface ICompositeDownloadFailoverOptionsBuilder
{
    /// <summary>Sets the categorized <see cref="DownloadError"/> values that trigger failover to the next target.</summary>
    ICompositeDownloadFailoverOptionsBuilder FailoverOn(params DownloadError[] errors);

    /// <summary>Controls whether unexpected non-cancellation exceptions trigger failover to the next target.</summary>
    ICompositeDownloadFailoverOptionsBuilder FailoverOnUnexpectedException(bool enabled = true);

    /// <summary>Sets a callback invoked whenever failover advances past a failing target.</summary>
    ICompositeDownloadFailoverOptionsBuilder OnFailover(Action<DownloadTargetFailover> callback);

    /// <summary>Configures failover download options directly.</summary>
    ICompositeDownloadFailoverOptionsBuilder ConfigureOptions(CompositeDownloadStorageOptions options);
}

/// <summary>Fluent builder for configuring a named failover composite download target (<see cref="CompositeDownloadStorage"/>).</summary>
public interface ICompositeDownloadTargetBuilder : ICompositeDownloadFailoverOptionsBuilder
{
    /// <summary>The unique name of the composite download target being configured.</summary>
    string Name { get; }

    /// <summary>The underlying service collection.</summary>
    IServiceCollection Services { get; }

    /// <summary>Adds an existing named download target registered on <see cref="IFileTransferBuilder"/>.</summary>
    ICompositeDownloadTargetBuilder AddTarget(string targetName);

    /// <summary>Adds an inline download target created by a factory.</summary>
    ICompositeDownloadTargetBuilder AddTarget(
        string targetName,
        Func<IServiceProvider, IDownloadStorage> factory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton);

    /// <summary>Adds an inline download target resolved by type.</summary>
    ICompositeDownloadTargetBuilder AddTarget<TStorage>(
        string targetName,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TStorage : class, IDownloadStorage;
}

/// <summary>
/// Fluent builder for configuring a named composite storage target for either upload-only or upload plus failover download.
/// </summary>
public interface ICompositeTargetBuilder
{
    /// <summary>The unique name of the composite storage target being configured.</summary>
    string Name { get; }

    /// <summary>The underlying service collection.</summary>
    IServiceCollection Services { get; }

    /// <summary>Selects whether this composite target registers upload-only storage or upload plus failover download storage.</summary>
    ICompositeTargetBuilder UseMode(CompositeStorageMode mode);

    /// <summary>Configures this composite target as upload-only (<see cref="CompositeStorageMode.UploadOnly"/>).</summary>
    ICompositeTargetBuilder UseUploadOnly();

    /// <summary>Configures this composite target for upload plus failover download (<see cref="CompositeStorageMode.UploadAndFailoverDownload"/>).</summary>
    ICompositeTargetBuilder EnableFailoverDownload();

    /// <summary>
    /// Adds an existing named storage target participating in upload and (when failover download is enabled) failover download.
    /// </summary>
    ICompositeTargetBuilder AddTarget(
        string targetName,
        bool isPrimary = false);

    /// <summary>
    /// Adds an existing named upload target that participates only in upload writes (excluded from failover download).
    /// </summary>
    ICompositeTargetBuilder AddUploadOnlyTarget(
        string targetName,
        bool isPrimary = false);

    /// <summary>Adds an inline storage target using upload and optional download factories.</summary>
    ICompositeTargetBuilder AddTarget(
        string targetName,
        Func<IServiceProvider, IUploadStorage> uploadFactory,
        Func<IServiceProvider, IDownloadStorage>? downloadFactory = null,
        bool isPrimary = false,
        ServiceLifetime lifetime = ServiceLifetime.Singleton);

    /// <summary>Adds an inline storage target pair resolved by upload and download types.</summary>
    ICompositeTargetBuilder AddTarget<TUploadStorage, TDownloadStorage>(
        string targetName,
        bool isPrimary = false,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TUploadStorage : class, IUploadStorage
        where TDownloadStorage : class, IDownloadStorage;

    /// <summary>Adds an inline upload-only storage target resolved by type.</summary>
    ICompositeTargetBuilder AddUploadOnlyTarget<TUploadStorage>(
        string targetName,
        bool isPrimary = false,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TUploadStorage : class, IUploadStorage;

    /// <summary>Sets whether upload writes execute sequentially or in parallel.</summary>
    ICompositeTargetBuilder UseExecutionMode(UploadExecutionMode executionMode);

    /// <summary>Configures upload writes to execute in parallel across all member targets.</summary>
    ICompositeTargetBuilder UseParallelExecution();

    /// <summary>Sets how partial upload failures across targets are evaluated.</summary>
    ICompositeTargetBuilder UseWritePolicy(UploadStorageWritePolicy writePolicy);

    /// <summary>Requires every upload target to confirm; rolls back confirmed writes on any failure.</summary>
    ICompositeTargetBuilder UseAllMustSucceed();

    /// <summary>Requires the primary upload target to confirm; secondary failures are recorded on the receipt.</summary>
    ICompositeTargetBuilder UsePrimaryRequired();

    /// <summary>Requires at least <paramref name="minimumSucceededTargets"/> (or strict majority when null) targets to confirm.</summary>
    ICompositeTargetBuilder UseQuorum(int? minimumSucceededTargets = null);

    /// <summary>Sets the timeout applied to each compensating rollback <see cref="IUploadStorage.DeleteAsync"/> call.</summary>
    ICompositeTargetBuilder WithRollbackTimeout(TimeSpan timeout);

    /// <summary>Sets a callback invoked for non-fatal upload target failures.</summary>
    ICompositeTargetBuilder OnTargetFailure(Action<StorageTargetFailure> callback);

    /// <summary>Configures composite upload options directly.</summary>
    ICompositeTargetBuilder ConfigureUploadOptions(CompositeUploadStorageOptions options);

    /// <summary>Configures failover download behavior (automatically enables <see cref="CompositeStorageMode.UploadAndFailoverDownload"/>).</summary>
    ICompositeTargetBuilder ConfigureDownloadFailover(Action<ICompositeDownloadFailoverOptionsBuilder> configure);

    /// <summary>Configures failover download options directly (automatically enables <see cref="CompositeStorageMode.UploadAndFailoverDownload"/>).</summary>
    ICompositeTargetBuilder ConfigureDownloadOptions(CompositeDownloadStorageOptions options);
}
