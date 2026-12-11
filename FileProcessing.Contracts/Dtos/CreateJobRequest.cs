using FileProcessing.Contracts.Enums;

namespace FileProcessing.Contracts.Dtos;

/// <summary>
/// Yêu cầu khởi tạo một Job xử lý tệp mới.
/// </summary>
public sealed record CreateJobRequest
{
    public Guid FileId { get; init; }
    public FileOperationType OperationType { get; init; }
}
