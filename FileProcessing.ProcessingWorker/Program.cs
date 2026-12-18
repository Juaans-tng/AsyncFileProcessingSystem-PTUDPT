using FileProcessing.ProcessingWorker;
using FileProcessing.ProcessingWorker.Configuration;
using FileProcessing.ProcessingWorker.Data;
using FileProcessing.ProcessingWorker.Services;
using Microsoft.EntityFrameworkCore;

var builder = Host.CreateApplicationBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "Thiếu cấu hình 'ConnectionStrings:DefaultConnection'. Vui lòng cấu hình trong appsettings.json hoặc biến môi trường ConnectionStrings__DefaultConnection.");
}

builder.Services.AddDbContext<WorkerDbContext>(options =>
    options.UseNpgsql(connectionString));

builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));

builder.Services.AddSingleton<WorkerStorageService>();
builder.Services.AddScoped<FileJobProcessor>();
builder.Services.AddHostedService<Worker>();

var host = builder.Build();

// Khởi tạo sẵn cấu trúc thư mục storage (uploads, results)
_ = host.Services.GetRequiredService<WorkerStorageService>();

await host.RunAsync();
