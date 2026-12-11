namespace FileProcessing.Contracts;

/// <summary>
/// Các hằng số cấu hình hàng đợi dùng chung giữa FileApi và ProcessingWorker.
/// </summary>
public static class MessagingConstants
{
    public const string DefaultQueueName = "file-processing-jobs";
}
