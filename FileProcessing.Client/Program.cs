using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FileProcessing.Contracts.Dtos;
using FileProcessing.Contracts.Enums;

Console.OutputEncoding = Encoding.UTF8;
Console.InputEncoding = Encoding.UTF8;

var apiBaseUrl = args.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a))
    ?? Environment.GetEnvironmentVariable("FILE_API_URL")
    ?? "http://localhost:5001";

apiBaseUrl = NormalizeBaseUrl(apiBaseUrl);

var jsonOptions = new JsonSerializerOptions
{
    PropertyNameCaseInsensitive = true,
    WriteIndented = true,
    Converters = { new JsonStringEnumConverter() }
};

using var httpClientHandler = new HttpClientHandler
{
    // Hỗ trợ dev certificate tự ký khi chạy HTTPS local
    ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
};
using var httpClient = new HttpClient(httpClientHandler)
{
    Timeout = TimeSpan.FromMinutes(5)
};

Guid? lastUploadedFileId = null;
Guid? lastCreatedJobId = null;

while (true)
{
    Console.WriteLine();
    Console.WriteLine("======================================================================");
    Console.WriteLine("   HỆ THỐNG XỬ LÝ TỆP BẤT ĐỒNG BỘ - FILE PROCESSING CONSOLE CLIENT");
    Console.WriteLine("======================================================================");
    Console.WriteLine($"  API Endpoint : {apiBaseUrl}");
    if (lastUploadedFileId.HasValue)
    {
        Console.WriteLine($"  FileId gần nhất: {lastUploadedFileId}");
    }
    if (lastCreatedJobId.HasValue)
    {
        Console.WriteLine($"  JobId gần nhất : {lastCreatedJobId}");
    }
    Console.WriteLine("----------------------------------------------------------------------");
    Console.WriteLine("  1. Upload tệp lên hệ thống             (POST /files)");
    Console.WriteLine("  2. Tạo Job xử lý tệp (Zip / Thumbnail) (POST /jobs)");
    Console.WriteLine("  3. Tra cứu chi tiết trạng thái 1 Job   (GET  /jobs/{id})");
    Console.WriteLine("  4. Xem danh sách toàn bộ Job           (GET  /jobs)");
    Console.WriteLine("  5. Tải tệp kết quả đã xử lý về máy     (GET  /files/{id}/result)");
    Console.WriteLine("  6. Đổi địa chỉ File API URL");
    Console.WriteLine("  0. Thoát chương trình");
    Console.WriteLine("----------------------------------------------------------------------");
    Console.Write("Chọn chức năng (0-6): ");

    var choice = Console.ReadLine()?.Trim();
    Console.WriteLine();

    try
    {
        switch (choice)
        {
            case "1":
                var uploaded = await UploadFileInteractiveAsync(httpClient, apiBaseUrl, jsonOptions);
                if (uploaded is not null)
                {
                    lastUploadedFileId = uploaded.Id;
                }
                break;

            case "2":
                var createdJob = await CreateJobInteractiveAsync(httpClient, apiBaseUrl, lastUploadedFileId, jsonOptions);
                if (createdJob is not null)
                {
                    lastCreatedJobId = createdJob.Id;
                    lastUploadedFileId = createdJob.FileId;
                }
                break;

            case "3":
                await GetJobDetailInteractiveAsync(httpClient, apiBaseUrl, lastCreatedJobId, jsonOptions);
                break;

            case "4":
                await ListAllJobsAsync(httpClient, apiBaseUrl, jsonOptions);
                break;

            case "5":
                await DownloadResultInteractiveAsync(httpClient, apiBaseUrl, lastUploadedFileId);
                break;

            case "6":
                Console.Write($"Nhập địa chỉ API mới (hiện tại: {apiBaseUrl}): ");
                var newUrl = Console.ReadLine()?.Trim();
                if (!string.IsNullOrWhiteSpace(newUrl))
                {
                    apiBaseUrl = NormalizeBaseUrl(newUrl);
                    Console.WriteLine($"[OK] Đã cập nhật địa chỉ API thành: {apiBaseUrl}");
                }
                break;

            case "0":
                Console.WriteLine("Tạm biệt!");
                return;

            default:
                Console.WriteLine("[!] Lựa chọn không hợp lệ. Vui lòng chọn từ 0 đến 6.");
                break;
        }
    }
    catch (HttpRequestException httpEx)
    {
        Console.WriteLine($"[LỖI KẾT NỐI] Không thể gọi tới API ({apiBaseUrl}): {httpEx.Message}");
    }
    catch (TaskCanceledException)
    {
        Console.WriteLine("[LỖI TIMEOUT] Yêu cầu tới máy chủ quá thời gian chờ.");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[LỖI] {ex.Message}");
    }
}

static async Task<FileMetadataDto?> UploadFileInteractiveAsync(
    HttpClient httpClient,
    string apiBaseUrl,
    JsonSerializerOptions jsonOptions)
{
    Console.Write("Nhập đường dẫn tệp trên máy cần upload: ");
    var rawPath = Console.ReadLine()?.Trim().Trim('"');

    if (string.IsNullOrWhiteSpace(rawPath))
    {
        Console.WriteLine("[!] Bạn chưa nhập đường dẫn tệp.");
        return null;
    }

    var fullPath = Path.GetFullPath(rawPath);
    if (!File.Exists(fullPath))
    {
        Console.WriteLine($"[!] Không tìm thấy tệp tại đường dẫn: {fullPath}");
        return null;
    }

    var fileInfo = new FileInfo(fullPath);
    Console.WriteLine($"Đang tải tệp '{fileInfo.Name}' ({fileInfo.Length:N0} bytes) lên {apiBaseUrl}/files ...");

    using var formData = new MultipartFormDataContent();
    await using var fileStream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
    using var streamContent = new StreamContent(fileStream);
    streamContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

    formData.Add(streamContent, "file", fileInfo.Name);

    using var response = await httpClient.PostAsync($"{apiBaseUrl}/files", formData);
    var responseBody = await response.Content.ReadAsStringAsync();

    if (!response.IsSuccessStatusCode)
    {
        Console.WriteLine($"[THẤT BẠI] HTTP {(int)response.StatusCode} ({response.StatusCode}): {responseBody}");
        return null;
    }

    var metadata = JsonSerializer.Deserialize<FileMetadataDto>(responseBody, jsonOptions);
    if (metadata is not null)
    {
        Console.WriteLine("[THÀNH CÔNG] Đã upload tệp lên hệ thống:");
        Console.WriteLine($"  - FileId      : {metadata.Id}");
        Console.WriteLine($"  - Tên tệp     : {metadata.FileName}");
        Console.WriteLine($"  - ContentType : {metadata.ContentType}");
        Console.WriteLine($"  - Dung lượng  : {metadata.SizeBytes:N0} bytes");
        Console.WriteLine($"  - Đường dẫn   : {metadata.OriginalPath}");
        Console.WriteLine($"  - Thời gian   : {metadata.CreatedAt:yyyy-MM-dd HH:mm:ss} UTC");
    }

    return metadata;
}

static async Task<JobDto?> CreateJobInteractiveAsync(
    HttpClient httpClient,
    string apiBaseUrl,
    Guid? defaultFileId,
    JsonSerializerOptions jsonOptions)
{
    var fileId = PromptGuid("Nhập FileId cần xử lý", defaultFileId);
    if (!fileId.HasValue)
    {
        return null;
    }

    Console.WriteLine("Chọn loại xử lý tệp (OperationType):");
    Console.WriteLine("  1. CompressZip     - Nén tệp thành định dạng .zip");
    Console.WriteLine("  2. CreateThumbnail - Tạo ảnh thu nhỏ 200x200 (hoặc tóm tắt/chữ hoa cho .txt/.md)");
    Console.Write("Lựa chọn (1 hoặc 2, mặc định 1): ");
    var opInput = Console.ReadLine()?.Trim();

    FileOperationType operationType;
    if (string.IsNullOrEmpty(opInput) || opInput == "1" || opInput.Equals("CompressZip", StringComparison.OrdinalIgnoreCase))
    {
        operationType = FileOperationType.CompressZip;
    }
    else if (opInput == "2" || opInput.Equals("CreateThumbnail", StringComparison.OrdinalIgnoreCase))
    {
        operationType = FileOperationType.CreateThumbnail;
    }
    else
    {
        Console.WriteLine("[!] Loại xử lý không hợp lệ.");
        return null;
    }

    var request = new CreateJobRequest
    {
        FileId = fileId.Value,
        OperationType = operationType
    };

    Console.WriteLine($"Đang gửi yêu cầu tạo Job ({operationType}) cho FileId={fileId.Value}...");
    using var response = await httpClient.PostAsJsonAsync($"{apiBaseUrl}/jobs", request, jsonOptions);
    var responseBody = await response.Content.ReadAsStringAsync();

    if (!response.IsSuccessStatusCode)
    {
        Console.WriteLine($"[THẤT BẠI] HTTP {(int)response.StatusCode} ({response.StatusCode}): {responseBody}");
        return null;
    }

    var job = JsonSerializer.Deserialize<JobDto>(responseBody, jsonOptions);
    if (job is not null)
    {
        Console.WriteLine("[THÀNH CÔNG] Đã tạo Job mới:");
        PrintJobDetails(job);
    }

    return job;
}

static async Task GetJobDetailInteractiveAsync(
    HttpClient httpClient,
    string apiBaseUrl,
    Guid? defaultJobId,
    JsonSerializerOptions jsonOptions)
{
    var jobId = PromptGuid("Nhập JobId cần tra cứu", defaultJobId);
    if (!jobId.HasValue)
    {
        return;
    }

    using var response = await httpClient.GetAsync($"{apiBaseUrl}/jobs/{jobId.Value}");
    var responseBody = await response.Content.ReadAsStringAsync();

    if (!response.IsSuccessStatusCode)
    {
        Console.WriteLine($"[KHÔNG TÌM THẤY / LỖI] HTTP {(int)response.StatusCode}: {responseBody}");
        return;
    }

    var job = JsonSerializer.Deserialize<JobDto>(responseBody, jsonOptions);
    if (job is not null)
    {
        Console.WriteLine("=== CHI TIẾT TRẠNG THÁI JOB ===");
        PrintJobDetails(job);
    }
}

static async Task ListAllJobsAsync(
    HttpClient httpClient,
    string apiBaseUrl,
    JsonSerializerOptions jsonOptions)
{
    using var response = await httpClient.GetAsync($"{apiBaseUrl}/jobs");
    var responseBody = await response.Content.ReadAsStringAsync();

    if (!response.IsSuccessStatusCode)
    {
        Console.WriteLine($"[LỖI] HTTP {(int)response.StatusCode}: {responseBody}");
        return;
    }

    var jobs = JsonSerializer.Deserialize<List<JobDto>>(responseBody, jsonOptions) ?? [];
    if (jobs.Count == 0)
    {
        Console.WriteLine("Hiện chưa có Job nào trong hệ thống.");
        return;
    }

    Console.WriteLine($"=== DANH SÁCH TOÀN BỘ JOB ({jobs.Count} job - mới nhất lên đầu) ===");
    for (var i = 0; i < jobs.Count; i++)
    {
        var job = jobs[i];
        var fileName = job.File?.FileName ?? "(Không rõ)";
        var hasResult = job.File?.HasResult == true ? "Có kết quả" : "Chưa có";
        Console.WriteLine(
            $"[{i + 1}] JobId={job.Id} | Status={job.Status,-10} | Op={job.OperationType,-15} | File={fileName} (FileId={job.FileId}, {hasResult})");
        Console.WriteLine(
            $"    Tạo lúc: {job.CreatedAt:yyyy-MM-dd HH:mm:ss} UTC | Cập nhật: {job.UpdatedAt:yyyy-MM-dd HH:mm:ss} UTC");
        if (!string.IsNullOrWhiteSpace(job.ResultMessage))
        {
            Console.WriteLine($"    Thông báo: {job.ResultMessage}");
        }
    }
}

static async Task DownloadResultInteractiveAsync(
    HttpClient httpClient,
    string apiBaseUrl,
    Guid? defaultFileId)
{
    var fileId = PromptGuid("Nhập FileId cần tải kết quả", defaultFileId);
    if (!fileId.HasValue)
    {
        return;
    }

    Console.Write("Nhập thư mục lưu tệp tải về (Enter để dùng './downloads'): ");
    var targetDirInput = Console.ReadLine()?.Trim().Trim('"');
    var targetDirectory = string.IsNullOrWhiteSpace(targetDirInput)
        ? Path.GetFullPath("./downloads")
        : Path.GetFullPath(targetDirInput);

    Directory.CreateDirectory(targetDirectory);

    using var response = await httpClient.GetAsync(
        $"{apiBaseUrl}/files/{fileId.Value}/result",
        HttpCompletionOption.ResponseHeadersRead);

    if (!response.IsSuccessStatusCode)
    {
        var errorBody = await response.Content.ReadAsStringAsync();
        Console.WriteLine($"[CHƯA CÓ KẾT QUẢ / LỖI] HTTP {(int)response.StatusCode}: {errorBody}");
        return;
    }

    var contentDisposition = response.Content.Headers.ContentDisposition;
    var serverFileName = contentDisposition?.FileNameStar
        ?? contentDisposition?.FileName?.Trim('"')
        ?? $"result_{fileId.Value:N}.bin";

    foreach (var invalidChar in Path.GetInvalidFileNameChars())
    {
        serverFileName = serverFileName.Replace(invalidChar, '_');
    }

    var outputFilePath = Path.Combine(targetDirectory, serverFileName);
    if (File.Exists(outputFilePath))
    {
        var nameNoExt = Path.GetFileNameWithoutExtension(serverFileName);
        var ext = Path.GetExtension(serverFileName);
        outputFilePath = Path.Combine(targetDirectory, $"{nameNoExt}_{DateTime.Now:HHmmss}{ext}");
    }

    await using (var responseStream = await response.Content.ReadAsStreamAsync())
    await using (var outputFileStream = new FileStream(outputFilePath, FileMode.Create, FileAccess.Write, FileShare.None))
    {
        await responseStream.CopyToAsync(outputFileStream);
    }

    var savedFileInfo = new FileInfo(outputFilePath);
    var contentType = response.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";

    Console.WriteLine("[THÀNH CÔNG] Đã tải tệp kết quả về máy:");
    Console.WriteLine($"  - Đường dẫn lưu : {savedFileInfo.FullName}");
    Console.WriteLine($"  - Content-Type  : {contentType}");
    Console.WriteLine($"  - Dung lượng    : {savedFileInfo.Length:N0} bytes");
}

static Guid? PromptGuid(string label, Guid? defaultValue)
{
    if (defaultValue.HasValue)
    {
        Console.Write($"{label} (Enter để dùng {defaultValue}): ");
    }
    else
    {
        Console.Write($"{label}: ");
    }

    var input = Console.ReadLine()?.Trim();
    if (string.IsNullOrWhiteSpace(input))
    {
        if (defaultValue.HasValue)
        {
            return defaultValue.Value;
        }

        Console.WriteLine("[!] Giá trị ID không được để trống.");
        return null;
    }

    if (!Guid.TryParse(input, out var parsed))
    {
        Console.WriteLine($"[!] '{input}' không phải định dạng GUID hợp lệ.");
        return null;
    }

    return parsed;
}

static void PrintJobDetails(JobDto job)
{
    Console.WriteLine($"  - JobId         : {job.Id}");
    Console.WriteLine($"  - FileId        : {job.FileId}");
    Console.WriteLine($"  - OperationType : {job.OperationType}");
    Console.WriteLine($"  - Trạng thái    : {job.Status}");
    Console.WriteLine($"  - Thông báo     : {job.ResultMessage ?? "(Không có)"}");
    Console.WriteLine($"  - Tạo lúc       : {job.CreatedAt:yyyy-MM-dd HH:mm:ss} UTC");
    Console.WriteLine($"  - Cập nhật lúc  : {job.UpdatedAt:yyyy-MM-dd HH:mm:ss} UTC");
    if (job.File is not null)
    {
        Console.WriteLine($"  - Tên tệp gốc   : {job.File.FileName} ({job.File.SizeBytes:N0} bytes, {job.File.ContentType})");
        Console.WriteLine($"  - Tệp kết quả   : {(job.File.HasResult ? job.File.ResultPath : "(Chưa có)")}");
    }
}

static string NormalizeBaseUrl(string url) => url.Trim().TrimEnd('/');
