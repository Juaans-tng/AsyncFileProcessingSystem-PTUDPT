namespace FileProcessing.Contracts.Dtos;

/// <summary>
/// Thông tin metadata của tệp tin trên hệ thống.
/// </summary>
public sealed record FileMetadataDto
{
    public Guid Id { get; init; }
    public string FileName { get; init; } = string.Empty;
    public string ContentType { get; init; } = "application/octet-stream";
    public long SizeBytes { get; init; }
    public string OriginalPath { get; init; } = string.Empty;
    public string? ResultPath { get; init; }
    public bool HasResult => !string.IsNullOrWhiteSpace(ResultPath);
    public DateTime CreatedAt { get; init; }
}
