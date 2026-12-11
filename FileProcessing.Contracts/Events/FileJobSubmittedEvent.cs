using FileProcessing.Contracts.Enums;

namespace FileProcessing.Contracts.Events;

/// <summary>
/// Sự kiện được gửi qua RabbitMQ khi một Job xử lý tệp mới được tạo.
/// </summary>
public sealed record FileJobSubmittedEvent
{
    public Guid JobId { get; init; }
    public Guid FileId { get; init; }
    public string OriginalFileName { get; init; } = string.Empty;
    public string StoredFilePath { get; init; } = string.Empty;
    public FileOperationType OperationType { get; init; }
}
