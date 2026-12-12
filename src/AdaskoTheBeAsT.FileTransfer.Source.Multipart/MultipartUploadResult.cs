namespace AdaskoTheBeAsT.FileTransfer.Source.Multipart;

/// <summary>Untrusted client metadata. Never use it as a storage path.</summary>
public sealed record MultipartFileMetadata(
    string FieldName,
    string FileName,
    string? ContentType);

public sealed record UploadedMultipartFile(
    MultipartFileMetadata Metadata,
    string StorageKey,
    long Length);

public sealed record MultipartFormField(
    string Name,
    string Value);

/// <summary>Files and text fields, in their respective arrival order. Duplicate field names are preserved.</summary>
public sealed record MultipartUploadResult(
    IReadOnlyList<UploadedMultipartFile> Files,
    IReadOnlyList<MultipartFormField> Fields);
