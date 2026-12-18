using System.Text.Json.Serialization;
using FileProcessing.Contracts.Dtos;
using FileProcessing.Contracts.Enums;
using FileProcessing.Contracts.Events;
using FileProcessing.FileApi.Data;
using FileProcessing.FileApi.Data.Entities;
using FileProcessing.FileApi.Messaging;
using FileProcessing.FileApi.Services;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Cấu hình JSON hỗ trợ tuần tự hóa Enum dạng chuỗi (và vẫn cho phép nhận giá trị số)
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

// Cho phép upload file dung lượng lớn (tối đa 100 MB)
builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 100L * 1024 * 1024;
});

// Cấu hình OpenAPI
builder.Services.AddOpenApi();

// Bật CORS cho phép Web Frontend gọi trực tiếp
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
        policy.AllowAnyOrigin()
              .AllowAnyHeader()
              .AllowAnyMethod()
              .WithExposedHeaders("Content-Disposition"));
});

// Cấu hình PostgreSQL (EF Core + Npgsql) đọc từ cấu hình / biến môi trường
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "Thiếu cấu hình 'ConnectionStrings:DefaultConnection'. Vui lòng cấu hình trong appsettings.json hoặc biến môi trường ConnectionStrings__DefaultConnection.");
}

builder.Services.AddDbContext<FileProcessingDbContext>(options =>
    options.UseNpgsql(connectionString));

// Cấu hình RabbitMQ & Dịch vụ lưu trữ tệp
builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));
builder.Services.AddSingleton<IRabbitMqPublisher, RabbitMqPublisher>();
builder.Services.AddSingleton<FileStorageService>();

var app = builder.Build();

// Tự động khởi tạo bảng cơ sở dữ liệu khi khởi động (có cơ chế retry chờ PostgreSQL sẵn sàng)
await InitializeDatabaseWithRetryAsync(app.Services, app.Logger, app.Lifetime.ApplicationStopping);

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseCors();

// Khởi tạo sẵn thư mục lưu trữ ngay khi ứng dụng chạy
_ = app.Services.GetRequiredService<FileStorageService>();

var contentTypeProvider = new FileExtensionContentTypeProvider();
contentTypeProvider.Mappings[".md"] = "text/markdown; charset=utf-8";
contentTypeProvider.Mappings[".txt"] = "text/plain; charset=utf-8";
contentTypeProvider.Mappings[".webp"] = "image/webp";

app.MapGet("/health", () => Results.Ok(new
{
    Service = "FileProcessing.FileApi",
    Status = "Healthy",
    Timestamp = DateTime.UtcNow
}))
.WithName("HealthCheck");

// 1. POST /files - Upload tệp lên hệ thống
app.MapPost("/files", async (
    IFormFile? file,
    FileStorageService storage,
    FileProcessingDbContext db,
    ILogger<Program> logger,
    CancellationToken ct) =>
{
    if (file is null || file.Length == 0)
    {
        logger.LogWarning("Yêu cầu upload tệp bị từ chối do tệp rỗng hoặc không tồn tại.");
        return Results.BadRequest(new { message = "Vui lòng chọn một tệp hợp lệ và không rỗng để tải lên." });
    }

    var fileId = Guid.NewGuid();
    var originalFileName = SanitizeFileName(file.FileName);
    var storedFileName = $"{fileId:N}_{originalFileName}";
    var physicalUploadPath = Path.Combine(storage.UploadsPath, storedFileName);
    var relativeOriginalPath = $"uploads/{storedFileName}";

    logger.LogInformation(
        "Bắt đầu nhận tệp upload: FileName={FileName}, SizeBytes={SizeBytes}, TargetPath={TargetPath}",
        originalFileName, file.Length, physicalUploadPath);

    await using (var targetStream = new FileStream(
        physicalUploadPath,
        FileMode.Create,
        FileAccess.Write,
        FileShare.None,
        bufferSize: 81920,
        useAsync: true))
    {
        await file.CopyToAsync(targetStream, ct);
    }

    var resolvedContentType = !string.IsNullOrWhiteSpace(file.ContentType)
        ? file.ContentType
        : ResolveContentType(contentTypeProvider, originalFileName);

    var fileRecord = new FileRecord
    {
        Id = fileId,
        FileName = originalFileName,
        ContentType = resolvedContentType,
        SizeBytes = file.Length,
        OriginalPath = relativeOriginalPath,
        ResultPath = null,
        CreatedAt = DateTime.UtcNow
    };

    db.Files.Add(fileRecord);
    await db.SaveChangesAsync(ct);

    logger.LogInformation(
        "Upload tệp thành công và đã lưu metadata vào DB: FileId={FileId}, FileName={FileName}, SizeBytes={SizeBytes}",
        fileRecord.Id, fileRecord.FileName, fileRecord.SizeBytes);

    return Results.Created($"/files/{fileRecord.Id}", MapToFileDto(fileRecord));
})
.DisableAntiforgery()
.WithName("UploadFile");

// Endpoint bổ trợ: GET /files - Lấy danh sách tệp đã tải lên
app.MapGet("/files", async (FileProcessingDbContext db, CancellationToken ct) =>
{
    var files = await db.Files
        .AsNoTracking()
        .OrderByDescending(f => f.CreatedAt)
        .ToListAsync(ct);

    return Results.Ok(files.Select(MapToFileDto).ToList());
})
.WithName("GetAllFiles");

// Endpoint bổ trợ: GET /files/{id} - Tra cứu metadata của 1 tệp
app.MapGet("/files/{id:guid}", async (Guid id, FileProcessingDbContext db, CancellationToken ct) =>
{
    var file = await db.Files
        .AsNoTracking()
        .FirstOrDefaultAsync(f => f.Id == id, ct);

    return file is null
        ? Results.NotFound(new { message = $"Không tìm thấy tệp với Id = {id}." })
        : Results.Ok(MapToFileDto(file));
})
.WithName("GetFileById");

// 2. POST /jobs - Tạo Job xử lý tệp bất đồng bộ và gửi sự kiện qua RabbitMQ
app.MapPost("/jobs", async (
    CreateJobRequest request,
    FileProcessingDbContext db,
    IRabbitMqPublisher publisher,
    ILogger<Program> logger,
    CancellationToken ct) =>
{
    if (request.FileId == Guid.Empty)
    {
        return Results.BadRequest(new { message = "FileId không hợp lệ." });
    }

    if (!Enum.IsDefined(request.OperationType))
    {
        return Results.BadRequest(new
        {
            message = $"OperationType '{request.OperationType}' không hợp lệ. Chỉ chấp nhận CompressZip hoặc CreateThumbnail."
        });
    }

    var fileRecord = await db.Files.FirstOrDefaultAsync(f => f.Id == request.FileId, ct);
    if (fileRecord is null)
    {
        logger.LogWarning("Không thể tạo Job vì không tìm thấy FileId={FileId}.", request.FileId);
        return Results.NotFound(new { message = $"Không tìm thấy tệp với FileId = {request.FileId}." });
    }

    var now = DateTime.UtcNow;
    var jobRecord = new JobRecord
    {
        Id = Guid.NewGuid(),
        FileId = fileRecord.Id,
        OperationType = request.OperationType,
        Status = JobStatus.Pending,
        ResultMessage = "Job đã được khởi tạo và đang chờ xử lý.",
        CreatedAt = now,
        UpdatedAt = now
    };

    db.Jobs.Add(jobRecord);
    await db.SaveChangesAsync(ct);

    logger.LogInformation(
        "Đã tạo Job mới trong DB: JobId={JobId}, FileId={FileId}, OperationType={OperationType}, Status={Status}",
        jobRecord.Id, jobRecord.FileId, jobRecord.OperationType, jobRecord.Status);

    var jobEvent = new FileJobSubmittedEvent
    {
        JobId = jobRecord.Id,
        FileId = fileRecord.Id,
        OriginalFileName = fileRecord.FileName,
        StoredFilePath = fileRecord.OriginalPath,
        OperationType = jobRecord.OperationType
    };

    try
    {
        await publisher.PublishFileJobSubmittedAsync(jobEvent, ct);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Gửi sự kiện RabbitMQ thất bại cho JobId={JobId}. Cập nhật trạng thái Job sang Failed.", jobRecord.Id);

        jobRecord.Status = JobStatus.Failed;
        jobRecord.ResultMessage = $"Lỗi khi đẩy tác vụ vào hàng đợi RabbitMQ: {ex.Message}";
        jobRecord.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        return Results.Problem(
            title: "Không thể gửi tác vụ tới RabbitMQ",
            detail: jobRecord.ResultMessage,
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    return Results.Created($"/jobs/{jobRecord.Id}", MapToJobDto(jobRecord, fileRecord));
})
.WithName("CreateJob");

// 3. GET /jobs/{id} - Tra cứu chi tiết trạng thái và kết quả của 1 Job
app.MapGet("/jobs/{id:guid}", async (
    Guid id,
    FileProcessingDbContext db,
    ILogger<Program> logger,
    CancellationToken ct) =>
{
    logger.LogInformation("Tra cứu chi tiết JobId={JobId}", id);

    var job = await db.Jobs
        .AsNoTracking()
        .Include(j => j.File)
        .FirstOrDefaultAsync(j => j.Id == id, ct);

    if (job is null)
    {
        logger.LogWarning("Không tìm thấy JobId={JobId}", id);
        return Results.NotFound(new { message = $"Không tìm thấy Job với Id = {id}." });
    }

    return Results.Ok(MapToJobDto(job, job.File));
})
.WithName("GetJobById");

// 4. GET /jobs - Lấy danh sách toàn bộ Job (sắp xếp mới nhất lên đầu) kèm thông tin tệp
app.MapGet("/jobs", async (
    FileProcessingDbContext db,
    ILogger<Program> logger,
    CancellationToken ct) =>
{
    logger.LogInformation("Lấy danh sách toàn bộ Job xử lý tệp.");

    var jobs = await db.Jobs
        .AsNoTracking()
        .Include(j => j.File)
        .OrderByDescending(j => j.CreatedAt)
        .ToListAsync(ct);

    var result = jobs.Select(j => MapToJobDto(j, j.File)).ToList();
    return Results.Ok(result);
})
.WithName("GetAllJobs");

// 5. GET /files/{id}/result - Kiểm tra và tải tệp kết quả đã xử lý
app.MapGet("/files/{id:guid}/result", async (
    Guid id,
    FileProcessingDbContext db,
    FileStorageService storage,
    ILogger<Program> logger,
    CancellationToken ct) =>
{
    logger.LogInformation("Yêu cầu tải kết quả xử lý cho FileId={FileId}", id);

    var fileRecord = await db.Files
        .AsNoTracking()
        .FirstOrDefaultAsync(f => f.Id == id, ct);

    if (fileRecord is null)
    {
        logger.LogWarning("Không tìm thấy FileId={FileId} khi tải kết quả.", id);
        return Results.NotFound(new { message = $"Không tìm thấy tệp với Id = {id}." });
    }

    if (string.IsNullOrWhiteSpace(fileRecord.ResultPath))
    {
        var latestJob = await db.Jobs
            .AsNoTracking()
            .Where(j => j.FileId == id)
            .OrderByDescending(j => j.CreatedAt)
            .FirstOrDefaultAsync(ct);

        var detail = latestJob is null
            ? "Tệp này chưa được tạo Job xử lý nào."
            : $"Tệp chưa có kết quả xử lý. Trạng thái Job gần nhất ({latestJob.Id}): {latestJob.Status} - {latestJob.ResultMessage}";

        logger.LogInformation("FileId={FileId} chưa có ResultPath. Chi tiết: {Detail}", id, detail);
        return Results.NotFound(new
        {
            message = detail,
            fileId = id,
            latestJobId = latestJob?.Id,
            latestJobStatus = latestJob?.Status.ToString()
        });
    }

    var physicalResultPath = storage.ResolveResultPhysicalPath(fileRecord.ResultPath);
    if (!File.Exists(physicalResultPath))
    {
        logger.LogError(
            "Không tìm thấy tệp kết quả vật lý trên ổ đĩa cho FileId={FileId}: ExpectedPath={PhysicalPath}",
            id, physicalResultPath);

        return Results.NotFound(new
        {
            message = "Metadata kết quả đã tồn tại nhưng không tìm thấy tệp kết quả trên kho lưu trữ.",
            fileId = id
        });
    }

    var contentType = ResolveContentType(contentTypeProvider, physicalResultPath);
    var downloadFileName = BuildDownloadFileName(fileRecord.FileName, physicalResultPath);

    logger.LogInformation(
        "Đang trả luồng tải tệp kết quả cho FileId={FileId}: PhysicalPath={PhysicalPath}, ContentType={ContentType}, DownloadName={DownloadName}",
        id, physicalResultPath, contentType, downloadFileName);

    var stream = new FileStream(
        physicalResultPath,
        FileMode.Open,
        FileAccess.Read,
        FileShare.Read,
        bufferSize: 81920,
        useAsync: true);

    return Results.File(stream, contentType, downloadFileName);
})
.WithName("DownloadFileResult");

app.Run();

static string SanitizeFileName(string? rawFileName)
{
    var cleanName = Path.GetFileName(rawFileName ?? string.Empty).Trim();
    if (string.IsNullOrWhiteSpace(cleanName))
    {
        return "uploaded_file.bin";
    }

    foreach (var invalidChar in Path.GetInvalidFileNameChars())
    {
        cleanName = cleanName.Replace(invalidChar, '_');
    }

    return cleanName;
}

static string ResolveContentType(FileExtensionContentTypeProvider provider, string filePathOrName)
{
    return provider.TryGetContentType(filePathOrName, out var contentType)
        ? contentType
        : "application/octet-stream";
}

static string BuildDownloadFileName(string originalFileName, string physicalResultPath)
{
    var baseName = Path.GetFileNameWithoutExtension(originalFileName);
    if (string.IsNullOrWhiteSpace(baseName))
    {
        baseName = "processed_file";
    }

    var resultExt = Path.GetExtension(physicalResultPath);
    if (string.Equals(resultExt, ".zip", StringComparison.OrdinalIgnoreCase))
    {
        return $"{baseName}.zip";
    }

    if (string.Equals(resultExt, ".txt", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(resultExt, ".md", StringComparison.OrdinalIgnoreCase))
    {
        return $"summary_{baseName}{resultExt}";
    }

    return $"thumb_{baseName}{resultExt}";
}

static FileMetadataDto MapToFileDto(FileRecord entity) => new()
{
    Id = entity.Id,
    FileName = entity.FileName,
    ContentType = entity.ContentType,
    SizeBytes = entity.SizeBytes,
    OriginalPath = entity.OriginalPath,
    ResultPath = entity.ResultPath,
    CreatedAt = entity.CreatedAt
};

static JobDto MapToJobDto(JobRecord job, FileRecord? file) => new()
{
    Id = job.Id,
    FileId = job.FileId,
    OperationType = job.OperationType,
    Status = job.Status,
    ResultMessage = job.ResultMessage,
    CreatedAt = job.CreatedAt,
    UpdatedAt = job.UpdatedAt,
    File = file is null ? null : MapToFileDto(file)
};

static async Task InitializeDatabaseWithRetryAsync(
    IServiceProvider services,
    ILogger logger,
    CancellationToken cancellationToken)
{
    const int maxRetries = 10;
    for (var attempt = 1; attempt <= maxRetries; attempt++)
    {
        try
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FileProcessingDbContext>();
            logger.LogInformation("Đang kiểm tra và khởi tạo schema PostgreSQL (lần {Attempt}/{MaxRetries})...", attempt, maxRetries);
            await db.Database.EnsureCreatedAsync(cancellationToken);
            logger.LogInformation("Kết nối PostgreSQL và khởi tạo bảng (Files, Jobs) thành công.");
            return;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Chưa thể kết nối PostgreSQL ở lần thử {Attempt}/{MaxRetries}. Sẽ thử lại sau 3 giây...",
                attempt, maxRetries);

            if (attempt == maxRetries)
            {
                logger.LogError(
                    ex,
                    "Không thể kết nối tới PostgreSQL sau {MaxRetries} lần thử khi khởi động. Vui lòng kiểm tra cấu hình ConnectionStrings:DefaultConnection.",
                    maxRetries);
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
        }
    }
}
