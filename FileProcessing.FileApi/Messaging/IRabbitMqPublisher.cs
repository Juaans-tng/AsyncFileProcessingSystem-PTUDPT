using FileProcessing.Contracts.Events;

namespace FileProcessing.FileApi.Messaging;

public interface IRabbitMqPublisher
{
    Task PublishFileJobSubmittedAsync(FileJobSubmittedEvent jobEvent, CancellationToken cancellationToken = default);
}
