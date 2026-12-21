namespace UploadApi.Options;

public sealed record UploadsStoragePaths(
    string StagingDirectory,
    string QuarantineDirectory,
    string FinalDirectory);
