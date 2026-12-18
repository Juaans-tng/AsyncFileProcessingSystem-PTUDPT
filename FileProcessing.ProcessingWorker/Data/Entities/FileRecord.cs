namespace FileProcessing.ProcessingWorker.Data.Entities;

public sealed class FileRecord
{
    public Guid Id { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = "application/octet-stream";
    public long SizeBytes { get; set; }
    public string OriginalPath { get; set; } = string.Empty;
    public string? ResultPath { get; set; }
    public DateTime CreatedAt { get; set; }

    public ICollection<JobRecord> Jobs { get; set; } = new List<JobRecord>();
}
