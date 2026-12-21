namespace AdaskoTheBeAsT.FileTransfer;

internal readonly record struct ScanExecutionContext(
    StagedScanFile? StagedFile,
    Stream Source,
    long Length,
    int FileNumber,
    IUploadProgress? ScannerProgress,
    bool UseStaged)
{
    public string ScanMode => UseStaged ? "staged" : "stream";
}
