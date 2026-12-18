using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FileProcessing.Contracts.Events;
using FileProcessing.ProcessingWorker.Configuration;
using FileProcessing.ProcessingWorker.Data;
using FileProcessing.ProcessingWorker.Services;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace FileProcessing.ProcessingWorker;

public sealed class Worker(
    IServiceScopeFactory scopeFactory,
    IOptions<RabbitMqOptions> rabbitOptions,
    ILogger<Worker> logger) : BackgroundService
{
    private readonly RabbitMqOptions _rabbitOptions = rabbitOptions.Value;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("FileProcessing.ProcessingWorker đang khởi động...");

        // 1. Chờ và đảm bảo PostgreSQL sẵn sàng trước khi nhận message từ RabbitMQ
        await WaitForDatabaseReadyAsync(stoppingToken);

        // 2. Vòng lặp duy trì kết nối và lắng nghe queue từ RabbitMQ (tự động retry nếu mất kết nối)
        var retryAttempt = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            IConnection? connection = null;
            IChannel? channel = null;

            try
            {
                retryAttempt++;
                var factory = new ConnectionFactory
                {
                    HostName = _rabbitOptions.HostName,
                    Port = _rabbitOptions.Port,
                    UserName = _rabbitOptions.UserName,
                    Password = _rabbitOptions.Password,
                    VirtualHost = _rabbitOptions.VirtualHost,
                    AutomaticRecoveryEnabled = true,
                    NetworkRecoveryInterval = TimeSpan.FromSeconds(5)
                };

                logger.LogInformation(
                    "Đang kết nối tới RabbitMQ tại {HostName}:{Port} (Queue={QueueName}, lần thử={Attempt})...",
                    _rabbitOptions.HostName, _rabbitOptions.Port, _rabbitOptions.QueueName, retryAttempt);

                connection = await factory.CreateConnectionAsync("FileProcessing.ProcessingWorker", stoppingToken);
                channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

                await channel.QueueDeclareAsync(
                    queue: _rabbitOptions.QueueName,
                    durable: true,
                    exclusive: false,
                    autoDelete: false,
                    arguments: null,
                    cancellationToken: stoppingToken);

                // Xử lý tuần tự từng message trên mỗi channel để kiểm soát tải ổn định
                await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false, cancellationToken: stoppingToken);

                retryAttempt = 0; // Reset bộ đếm khi kết nối thành công

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, ea) =>
                {
                    await HandleMessageAsync(channel, ea, stoppingToken);
                };

                var consumerTag = await channel.BasicConsumeAsync(
                    queue: _rabbitOptions.QueueName,
                    autoAck: false,
                    consumer: consumer,
                    cancellationToken: stoppingToken);

                logger.LogInformation(
                    "Worker đã kết nối RabbitMQ thành công và đang lắng nghe queue '{QueueName}' (ConsumerTag={ConsumerTag}).",
                    _rabbitOptions.QueueName, consumerTag);

                // Giữ kết nối mở cho tới khi dịch vụ dừng hoặc kênh bị đóng bất ngờ
                while (!stoppingToken.IsCancellationRequested && connection.IsOpen && channel.IsOpen)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                }

                if (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning("Kết nối hoặc channel RabbitMQ đã bị đóng. Worker sẽ tự động kết nối lại...");
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                var delaySeconds = Math.Min(30, Math.Max(3, retryAttempt * 3));
                logger.LogWarning(
                    ex,
                    "Không thể kết nối hoặc duy trì kênh RabbitMQ ({HostName}:{Port}). Thử lại sau {DelaySeconds} giây...",
                    _rabbitOptions.HostName, _rabbitOptions.Port, delaySeconds);

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(delaySeconds), stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
            finally
            {
                if (channel is not null)
                {
                    try { await channel.DisposeAsync(); } catch { /* ignore */ }
                }

                if (connection is not null)
                {
                    try { await connection.DisposeAsync(); } catch { /* ignore */ }
                }
            }
        }

        logger.LogInformation("FileProcessing.ProcessingWorker đã dừng an toàn.");
    }

    private async Task HandleMessageAsync(IChannel channel, BasicDeliverEventArgs ea, CancellationToken stoppingToken)
    {
        var rawJson = Encoding.UTF8.GetString(ea.Body.ToArray());
        logger.LogInformation(
            "Nhận message từ queue '{QueueName}' (DeliveryTag={DeliveryTag}): {Payload}",
            _rabbitOptions.QueueName, ea.DeliveryTag, rawJson);

        FileJobSubmittedEvent? jobEvent;
        try
        {
            jobEvent = JsonSerializer.Deserialize<FileJobSubmittedEvent>(rawJson, JsonOptions);
            if (jobEvent is null || jobEvent.JobId == Guid.Empty)
            {
                logger.LogError("Payload message không hợp lệ hoặc thiếu JobId. Bỏ qua message (Ack).");
                await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, stoppingToken);
                return;
            }
        }
        catch (JsonException jsonEx)
        {
            logger.LogError(jsonEx, "Lỗi giải mã JSON của FileJobSubmittedEvent. Loại bỏ message lỗi định dạng (Ack).");
            await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, stoppingToken);
            return;
        }

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var processor = scope.ServiceProvider.GetRequiredService<FileJobProcessor>();

            await processor.ProcessJobAsync(jobEvent, stoppingToken);

            await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, stoppingToken);
            logger.LogInformation("Đã xác nhận hoàn tất message (Ack) cho JobId={JobId}.", jobEvent.JobId);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogWarning("Worker đang dừng trong khi xử lý JobId={JobId}. Message sẽ được trả lại hàng đợi.", jobEvent.JobId);
            if (channel.IsOpen)
            {
                await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: true, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            // Lỗi hạ tầng ngoài dự kiến (ví dụ mất kết nối PostgreSQL đột ngột khi đang cập nhật trạng thái)
            logger.LogError(
                ex,
                "Lỗi hạ tầng khi xử lý message cho JobId={JobId}. Sẽ trả lại message vào queue (Nack + Requeue) sau 3 giây.",
                jobEvent.JobId);

            await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            if (channel.IsOpen)
            {
                await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: true, stoppingToken);
            }
        }
    }

    private async Task WaitForDatabaseReadyAsync(CancellationToken stoppingToken)
    {
        var attempt = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            attempt++;
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<WorkerDbContext>();

                logger.LogInformation("Đang kiểm tra kết nối PostgreSQL từ ProcessingWorker (lần thử {Attempt})...", attempt);
                await db.Database.EnsureCreatedAsync(stoppingToken);
                logger.LogInformation("Kết nối PostgreSQL từ ProcessingWorker đã sẵn sàng.");
                return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var delaySeconds = Math.Min(15, Math.Max(3, attempt * 2));
                logger.LogWarning(
                    ex,
                    "PostgreSQL chưa sẵn sàng ở lần thử {Attempt}. Sẽ thử lại sau {DelaySeconds} giây...",
                    attempt, delaySeconds);

                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), stoppingToken);
            }
        }
    }
}
