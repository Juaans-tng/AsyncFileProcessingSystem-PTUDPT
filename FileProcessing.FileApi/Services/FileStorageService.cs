namespace FileProcessing.FileApi.Services;

public sealed class FileStorageService
{
    public string BasePath { get; }
    public string UploadsPath { get; }
    public string ResultsPath { get; }

    public FileStorageService(IConfiguration configuration, IHostEnvironment environment, ILogger<FileStorageService> logger)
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
            "Đã khởi tạo thư mục lưu trữ: BasePath={BasePath}, Uploads={UploadsPath}, Results={ResultsPath}",
            BasePath, UploadsPath, ResultsPath);
    }

    public string ResolveResultPhysicalPath(string resultPath)
    {
        // Ưu tiên tìm trong thư mục StorageBasePath/results theo tên file để tương thích đa môi trường (Windows/Docker)
        var fileName = Path.GetFileName(resultPath);
        var candidateInResults = Path.Combine(ResultsPath, fileName);
        if (File.Exists(candidateInResults))
        {
            return candidateInResults;
        }

        var normalizedRelative = resultPath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        var candidateFromBase = Path.GetFullPath(Path.Combine(BasePath, normalizedRelative));
        if (File.Exists(candidateFromBase))
        {
            return candidateFromBase;
        }

        return Path.IsPathRooted(resultPath) ? resultPath : candidateInResults;
    }

    private static string ResolveStorageBasePath(string configuredPath, string contentRootPath)
    {
        if (Path.IsPathRooted(configuredPath))
        {
            return Path.GetFullPath(configuredPath);
        }

        // Nếu dùng mặc định "./storage" khi chạy local trong solution, ưu tiên đặt tại thư mục gốc của Solution
        // để cả FileApi và ProcessingWorker tự động dùng chung một thư mục storage.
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
