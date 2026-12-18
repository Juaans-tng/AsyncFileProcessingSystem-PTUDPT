using System.Text;
using System.Text.Json;
using FileProcessing.Contracts.Events;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace FileProcessing.FileApi.Messaging;

public sealed class RabbitMqPublisher(
    IOptions<RabbitMqOptions> options,
    ILogger<RabbitMqPublisher> logger) : IRabbitMqPublisher, IAsyncDisposable
{
    private readonly RabbitMqOptions _options = options.Value;
    private readonly SemaphoreSlim _connectionLock = new(1, 1);
    private IConnection? _connection;

    public async Task PublishFileJobSubmittedAsync(FileJobSubmittedEvent jobEvent, CancellationToken cancellationToken = default)
    {
        const int maxAttempts = 3;
        Exception? lastException = null;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                var connection = await GetOrCreateConnectionAsync(cancellationToken);
                await using var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);

                await channel.QueueDeclareAsync(
                    queue: _options.QueueName,
                    durable: true,
                    exclusive: false,
                    autoDelete: false,
                    arguments: null,
                    cancellationToken: cancellationToken);

                var jsonPayload = JsonSerializer.Serialize(jobEvent);
                var body = Encoding.UTF8.GetBytes(jsonPayload);

                var properties = new BasicProperties
                {
                    Persistent = true,
                    ContentType = "application/json",
                    MessageId = jobEvent.JobId.ToString(),
                    Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                };

                await channel.BasicPublishAsync(
                    exchange: string.Empty,
                    routingKey: _options.QueueName,
                    mandatory: false,
                    basicProperties: properties,
                    body: body,
                    cancellationToken: cancellationToken);

                logger.LogInformation(
                    "Đã publish sự kiện FileJobSubmittedEvent lên RabbitMQ (Queue={QueueName}, JobId={JobId}, FileId={FileId}, Operation={OperationType})",
                    _options.QueueName, jobEvent.JobId, jobEvent.FileId, jobEvent.OperationType);

                return;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                lastException = ex;
                logger.LogWarning(
                    ex,
                    "Lỗi khi publish message lên RabbitMQ (lần thử {Attempt}/{MaxAttempts}) cho JobId={JobId}.",
                    attempt, maxAttempts, jobEvent.JobId);

                await ResetConnectionAsync();

                if (attempt < maxAttempts)
                {
                    await Task.Delay(TimeSpan.FromSeconds(attempt * 2), cancellationToken);
                }
            }
        }

        throw new InvalidOperationException(
            $"Không thể publish sự kiện cho JobId={jobEvent.JobId} lên RabbitMQ ({_options.HostName}:{_options.Port}) sau {maxAttempts} lần thử.",
            lastException);
    }

    private async Task<IConnection> GetOrCreateConnectionAsync(CancellationToken cancellationToken)
    {
        if (_connection is { IsOpen: true })
        {
            return _connection;
        }

        await _connectionLock.WaitAsync(cancellationToken);
        try
        {
            if (_connection is { IsOpen: true })
            {
                return _connection;
            }

            if (_connection is not null)
            {
                await _connection.DisposeAsync();
                _connection = null;
            }

            var factory = new ConnectionFactory
            {
                HostName = _options.HostName,
                Port = _options.Port,
                UserName = _options.UserName,
                Password = _options.Password,
                VirtualHost = _options.VirtualHost,
                AutomaticRecoveryEnabled = true,
                NetworkRecoveryInterval = TimeSpan.FromSeconds(5)
            };

            logger.LogInformation(
                "Đang kết nối tới RabbitMQ tại {HostName}:{Port} (VirtualHost={VirtualHost})...",
                _options.HostName, _options.Port, _options.VirtualHost);

            _connection = await factory.CreateConnectionAsync("FileProcessing.FileApi", cancellationToken);

            logger.LogInformation("Kết nối RabbitMQ thành công từ FileApi.");
            return _connection;
        }
        finally
        {
            _connectionLock.Release();
        }
    }

    private async Task ResetConnectionAsync()
    {
        await _connectionLock.WaitAsync();
        try
        {
            if (_connection is not null)
            {
                try
                {
                    await _connection.DisposeAsync();
                }
                catch
                {
                    // Bỏ qua lỗi khi đóng kết nối hỏng
                }
                _connection = null;
            }
        }
        finally
        {
            _connectionLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await ResetConnectionAsync();
        _connectionLock.Dispose();
    }
}
