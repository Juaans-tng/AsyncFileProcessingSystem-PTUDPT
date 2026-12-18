using FileProcessing.Contracts.Enums;

namespace FileProcessing.ProcessingWorker.Data.Entities;

public sealed class JobRecord
{
    public Guid Id { get; set; }
    public Guid FileId { get; set; }
    public FileOperationType OperationType { get; set; }
    public JobStatus Status { get; set; }
    public string? ResultMessage { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public FileRecord? File { get; set; }
}
