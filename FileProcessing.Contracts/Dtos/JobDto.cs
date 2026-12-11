using FileProcessing.Contracts.Enums;

namespace FileProcessing.Contracts.Dtos;

/// <summary>
/// Thông tin chi tiết của một Job xử lý tệp kèm metadata của tệp liên quan.
/// </summary>
public sealed record JobDto
{
    public Guid Id { get; init; }
    public Guid FileId { get; init; }
    public FileOperationType OperationType { get; init; }
    public JobStatus Status { get; init; }
    public string? ResultMessage { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
    public FileMetadataDto? File { get; init; }
}
