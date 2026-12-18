using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using FileProcessing.Contracts.Enums;
using FileProcessing.Contracts.Events;
using FileProcessing.ProcessingWorker.Data;
using Microsoft.EntityFrameworkCore;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Processing;

namespace FileProcessing.ProcessingWorker.Services;

public sealed class FileJobProcessor(
    WorkerDbContext db,
    WorkerStorageService storage,
    IConfiguration configuration,
    ILogger<FileJobProcessor> logger)
{
    private static readonly HashSet<string> SupportedImageSaveExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tiff", ".tif", ".pbm", ".tga", ".qoi"
    };

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md"
    };

    public async Task ProcessJobAsync(FileJobSubmittedEvent jobEvent, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();

        logger.LogInformation(
            "Bắt đầu xử lý JobId={JobId}, FileId={FileId}, OriginalFileName={OriginalFileName}, OperationType={OperationType}",
            jobEvent.JobId, jobEvent.FileId, jobEvent.OriginalFileName, jobEvent.OperationType);

        var jobRecord = await db.Jobs
            .Include(j => j.File)
            .FirstOrDefaultAsync(j => j.Id == jobEvent.JobId, cancellationToken);

        if (jobRecord is null)
        {
            logger.LogWarning("Bỏ qua sự kiện vì không tìm thấy JobId={JobId} trong cơ sở dữ liệu.", jobEvent.JobId);
            return;
        }

        var fileRecord = jobRecord.File ?? await db.Files.FirstOrDefaultAsync(f => f.Id == jobEvent.FileId, cancellationToken);
        if (fileRecord is null)
        {
            jobRecord.Status = JobStatus.Failed;
            jobRecord.ResultMessage = $"Không tìm thấy bản ghi tệp tin (FileId={jobEvent.FileId}) trong cơ sở dữ liệu.";
            jobRecord.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(cancellationToken);

            logger.LogError("JobId={JobId} thất bại: Không tìm thấy FileId={FileId} trong DB.", jobEvent.JobId, jobEvent.FileId);
            return;
        }

        // Bước 1: Cập nhật trạng thái Job sang Processing
        jobRecord.Status = JobStatus.Processing;
        jobRecord.ResultMessage = $"Đang thực hiện {jobEvent.OperationType} trên tệp '{jobEvent.OriginalFileName}'...";
        jobRecord.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Đã chuyển trạng thái JobId={JobId} sang Processing.", jobRecord.Id);

        string? createdPhysicalOutput = null;

        try
        {
            var sourceStoredPath = !string.IsNullOrWhiteSpace(jobEvent.StoredFilePath)
                ? jobEvent.StoredFilePath
                : fileRecord.OriginalPath;

            var sourcePhysicalPath = storage.ResolveUploadPhysicalPath(sourceStoredPath);
            if (!File.Exists(sourcePhysicalPath))
            {
                throw new FileNotFoundException(
                    $"Không tìm thấy tệp gốc cần xử lý tại đường dẫn '{sourcePhysicalPath}'.",
                    sourcePhysicalPath);
            }

            (string relativeResultPath, string physicalResultPath, string resultMessage) = jobEvent.OperationType switch
            {
                FileOperationType.CompressZip => await CompressToZipAsync(
                    jobEvent, sourcePhysicalPath, cancellationToken),

                FileOperationType.CreateThumbnail => await CreateThumbnailOrTextSummaryAsync(
                    jobEvent, sourcePhysicalPath, cancellationToken),

                _ => throw new NotSupportedException($"Loại xử lý '{jobEvent.OperationType}' không được hỗ trợ.")
            };

            createdPhysicalOutput = physicalResultPath;

            // Bước 3: Cập nhật ResultPath vào bảng Files và chuyển trạng thái Job sang Completed
            fileRecord.ResultPath = relativeResultPath;
            jobRecord.Status = JobStatus.Completed;
            jobRecord.ResultMessage = resultMessage;
            jobRecord.UpdatedAt = DateTime.UtcNow;

            await db.SaveChangesAsync(cancellationToken);

            stopwatch.Stop();
            logger.LogInformation(
                "Xử lý thành công JobId={JobId} trong {ElapsedMs}ms. ResultPath={ResultPath}, Message={Message}",
                jobRecord.Id, stopwatch.ElapsedMilliseconds, relativeResultPath, resultMessage);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // Dọn tệp kết quả dở dang (nếu có)
            if (!string.IsNullOrWhiteSpace(createdPhysicalOutput) && File.Exists(createdPhysicalOutput))
            {
                try
                {
                    File.Delete(createdPhysicalOutput);
                }
                catch
                {
                    // Bỏ qua lỗi khi xóa file tạm
                }
            }

            var failureReason = BuildFailureMessage(jobEvent, ex);

            jobRecord.Status = JobStatus.Failed;
            jobRecord.ResultMessage = failureReason;
            jobRecord.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(cancellationToken);

            logger.LogError(
                ex,
                "Xử lý JobId={JobId} thất bại (Operation={OperationType}, File={FileName}). Lý do: {FailureReason}",
                jobRecord.Id, jobEvent.OperationType, jobEvent.OriginalFileName, failureReason);
        }
    }

    private async Task<(string RelativePath, string PhysicalPath, string Message)> CompressToZipAsync(
        FileJobSubmittedEvent jobEvent,
        string sourcePhysicalPath,
        CancellationToken cancellationToken)
    {
        var safeOriginalName = SanitizeFileName(jobEvent.OriginalFileName);
        var baseName = Path.GetFileNameWithoutExtension(safeOriginalName);
        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = "archive";
        }

        var outputFileName = $"{jobEvent.JobId:N}_{baseName}.zip";
        var outputPhysicalPath = Path.Combine(storage.ResultsPath, outputFileName);
        var relativeResultPath = $"results/{outputFileName}";

        if (File.Exists(outputPhysicalPath))
        {
            File.Delete(outputPhysicalPath);
        }

        logger.LogInformation(
            "Đang nén tệp '{SourcePath}' thành gói ZIP '{OutputPath}'...",
            sourcePhysicalPath, outputPhysicalPath);

        await using (var zipStream = new FileStream(
            outputPhysicalPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            useAsync: true))
        using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: false))
        {
            var entry = archive.CreateEntry(safeOriginalName, CompressionLevel.Optimal);
            await using var entryStream = entry.Open();
            await using var inputStream = new FileStream(
                sourcePhysicalPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                useAsync: true);

            await inputStream.CopyToAsync(entryStream, cancellationToken);
        }

        var originalSize = new FileInfo(sourcePhysicalPath).Length;
        var compressedSize = new FileInfo(outputPhysicalPath).Length;

        var message = $"Nén tệp thành công sang '{outputFileName}' ({originalSize:N0} bytes -> {compressedSize:N0} bytes).";
        return (relativeResultPath, outputPhysicalPath, message);
    }

    private async Task<(string RelativePath, string PhysicalPath, string Message)> CreateThumbnailOrTextSummaryAsync(
        FileJobSubmittedEvent jobEvent,
        string sourcePhysicalPath,
        CancellationToken cancellationToken)
    {
        var safeOriginalName = SanitizeFileName(jobEvent.OriginalFileName);
        var ext = Path.GetExtension(safeOriginalName);
        var enableTextFallback = configuration.GetValue("Processing:EnableTextSummaryFallback", defaultValue: true);

        // Nếu là tệp văn bản (.txt/.md) và bật chế độ tạo bản tóm tắt/chuyển chữ hoa theo đặc tả Contracts
        if (enableTextFallback && TextExtensions.Contains(ext))
        {
            return await CreateTextSummaryAndUppercaseAsync(jobEvent, sourcePhysicalPath, safeOriginalName, cancellationToken);
        }

        // Xử lý resize ảnh về 200x200 bằng SixLabors.ImageSharp
        var baseName = Path.GetFileNameWithoutExtension(safeOriginalName);
        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = "thumbnail";
        }

        var outputExt = SupportedImageSaveExtensions.Contains(ext) ? ext : ".png";
        var outputFileName = $"{jobEvent.JobId:N}_thumb_{baseName}{outputExt}";
        var outputPhysicalPath = Path.Combine(storage.ResultsPath, outputFileName);
        var relativeResultPath = $"results/{outputFileName}";

        logger.LogInformation(
            "Đang tạo ảnh thu nhỏ 200x200 bằng ImageSharp cho tệp '{SourcePath}' -> '{OutputPath}'...",
            sourcePhysicalPath, outputPhysicalPath);

        using var image = await Image.LoadAsync(sourcePhysicalPath, cancellationToken);
        var originalWidth = image.Width;
        var originalHeight = image.Height;

        image.Mutate(ctx => ctx.Resize(new ResizeOptions
        {
            Size = new Size(200, 200),
            Mode = ResizeMode.Crop
        }));

        await image.SaveAsync(outputPhysicalPath, cancellationToken);

        var message = $"Tạo ảnh thu nhỏ 200x200 thành công từ ảnh gốc ({originalWidth}x{originalHeight}) -> '{outputFileName}'.";
        return (relativeResultPath, outputPhysicalPath, message);
    }

    private async Task<(string RelativePath, string PhysicalPath, string Message)> CreateTextSummaryAndUppercaseAsync(
        FileJobSubmittedEvent jobEvent,
        string sourcePhysicalPath,
        string safeOriginalName,
        CancellationToken cancellationToken)
    {
        var outputFileName = $"{jobEvent.JobId:N}_summary_{safeOriginalName}";
        var outputPhysicalPath = Path.Combine(storage.ResultsPath, outputFileName);
        var relativeResultPath = $"results/{outputFileName}";

        logger.LogInformation(
            "Đang tạo bản tóm tắt và chuyển đổi chữ hoa cho tệp văn bản '{SourcePath}' -> '{OutputPath}'...",
            sourcePhysicalPath, outputPhysicalPath);

        var content = await File.ReadAllTextAsync(sourcePhysicalPath, Encoding.UTF8, cancellationToken);
        var lines = content.Split(["\r\n", "\n"], StringSplitOptions.None);
        var wordCount = content.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        var previewSnippet = content.Length <= 200 ? content.Trim() : content[..200].Trim() + "...";

        var builder = new StringBuilder();
        builder.AppendLine("================ BẢN TÓM TẮT & CHUYỂN ĐỔI VĂN BẢN ================");
        builder.AppendLine($"Tên tệp gốc   : {safeOriginalName}");
        builder.AppendLine($"Số dòng       : {lines.Length}");
        builder.AppendLine($"Số từ         : {wordCount}");
        builder.AppendLine($"Số ký tự      : {content.Length}");
        builder.AppendLine($"Thời gian xử lý: {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        builder.AppendLine("---------------- Trích đoạn mở đầu ----------------");
        builder.AppendLine(previewSnippet);
        builder.AppendLine("================ NỘI DUNG CHỮ HOA ================");
        builder.AppendLine(content.ToUpperInvariant());

        await File.WriteAllTextAsync(outputPhysicalPath, builder.ToString(), Encoding.UTF8, cancellationToken);

        var message = $"Đã tạo bản tóm tắt & chuyển đổi chữ hoa cho tệp văn bản ({lines.Length} dòng, {wordCount} từ) -> '{outputFileName}'.";
        return (relativeResultPath, outputPhysicalPath, message);
    }

    private static string BuildFailureMessage(FileJobSubmittedEvent jobEvent, Exception ex)
    {
        if (ex is UnknownImageFormatException or InvalidImageContentException or ImageFormatException)
        {
            return $"Tệp '{jobEvent.OriginalFileName}' không phải là định dạng ảnh hợp lệ để tạo thumbnail 200x200. Chi tiết: {ex.Message}";
        }

        if (ex is FileNotFoundException)
        {
            return $"Không tìm thấy tệp gốc để xử lý: {ex.Message}";
        }

        return $"Lỗi trong quá trình xử lý ({jobEvent.OperationType}): {ex.Message}";
    }

    private static string SanitizeFileName(string? rawFileName)
    {
        var cleanName = Path.GetFileName(rawFileName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanName))
        {
            return "file.bin";
        }

        foreach (var invalidChar in Path.GetInvalidFileNameChars())
        {
            cleanName = cleanName.Replace(invalidChar, '_');
        }

        return cleanName;
    }
}
