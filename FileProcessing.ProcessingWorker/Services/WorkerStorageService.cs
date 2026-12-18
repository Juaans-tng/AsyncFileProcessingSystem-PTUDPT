namespace FileProcessing.ProcessingWorker.Services;

public sealed class WorkerStorageService
{
    public string BasePath { get; }
    public string UploadsPath { get; }
    public string ResultsPath { get; }

    public WorkerStorageService(IConfiguration configuration, IHostEnvironment environment, ILogger<WorkerStorageService> logger)
    {
        var configuredPath = configuration["StorageBasePath"];
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            configuredPath = "./storage";
        }

        BasePath = ResolveStorageBasePath(configuredPath, environment.ContentRootPath);
        UploadsPath = Path.Combine(BasePath, "uploads");
        ResultsPath = Path.Combine(BasePath, "results");

        Directory.CreateDirectory(UploadsPath);
        Directory.CreateDirectory(ResultsPath);

        logger.LogInformation(
            "Worker đã khởi tạo thư mục lưu trữ: BasePath={BasePath}, Uploads={UploadsPath}, Results={ResultsPath}",
            BasePath, UploadsPath, ResultsPath);
    }

    public string ResolveUploadPhysicalPath(string storedFilePath)
    {
        // Đọc tệp gốc từ StorageBasePath/uploads theo tên tệp để tương thích cả local Windows lẫn Docker volume
        var fileName = Path.GetFileName(storedFilePath);
        var candidateInUploads = Path.Combine(UploadsPath, fileName);
        if (File.Exists(candidateInUploads))
        {
            return candidateInUploads;
        }

        var normalizedRelative = storedFilePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        var candidateFromBase = Path.GetFullPath(Path.Combine(BasePath, normalizedRelative));
        if (File.Exists(candidateFromBase))
        {
            return candidateFromBase;
        }

        return Path.IsPathRooted(storedFilePath) ? storedFilePath : candidateInUploads;
    }

    private static string ResolveStorageBasePath(string configuredPath, string contentRootPath)
    {
        if (Path.IsPathRooted(configuredPath))
        {
            return Path.GetFullPath(configuredPath);
        }

        var normalized = configuredPath.Trim().Replace('\\', '/');
        if (normalized is "./storage" or "storage")
        {
            var parentDir = Directory.GetParent(contentRootPath)?.FullName;
            if (!string.IsNullOrEmpty(parentDir) &&
                (File.Exists(Path.Combine(parentDir, "AsyncFileProcessingSystem.slnx")) ||
                 Directory.GetFiles(parentDir, "*.sln*").Length > 0))
            {
                return Path.GetFullPath(Path.Combine(parentDir, "storage"));
            }
        }

        return Path.GetFullPath(configuredPath, contentRootPath);
    }
}
