using System.Text.Json.Serialization;

namespace FileProcessing.Contracts.Enums;

/// <summary>
/// Trạng thái xử lý của một tác vụ (Job).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum JobStatus
{
    Pending = 0,
    Processing = 1,
    Completed = 2,
    Failed = 3
}
