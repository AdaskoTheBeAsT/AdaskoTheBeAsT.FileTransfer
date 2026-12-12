namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Controls whether multiple upload detectors or scanners run sequentially or in parallel.</summary>
public enum UploadExecutionMode
{
    /// <summary>Runs components one after another in registration order.</summary>
    Sequential = 0,

    /// <summary>Runs components concurrently on independent read-only views of the staged file.</summary>
    Parallel = 1,
}
