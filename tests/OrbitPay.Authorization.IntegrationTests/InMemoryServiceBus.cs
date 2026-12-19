using System.Collections.Concurrent;
using Azure.Messaging.ServiceBus;

namespace OrbitPay.Authorization.IntegrationTests;

/// <summary>
/// Fila em memória com os pontos de extensão do próprio SDK: o que o sender envia chega ao handler
/// registrado no processor, e as confirmações (complete e dead-letter) ficam anotadas.
/// </summary>
public sealed class InMemoryServiceBus : ServiceBusClient
{
    private readonly Processor _processor = new();
    private int _completed;

    public int Completed => Volatile.Read(ref _completed);
    public ConcurrentQueue<string> DeadLettered { get; } = new();

    public override ServiceBusSender CreateSender(string queueOrTopicName) => new Sender(this);
    public override ServiceBusProcessor CreateProcessor(string queueName, ServiceBusProcessorOptions options) => _processor;

    /// <summary>Entrega a mensagem e espera o handler terminar.</summary>
    public async Task DeliverAsync(ServiceBusMessage message)
    {
        await _processor.Started.WaitAsync(TimeSpan.FromSeconds(30));
        var received = ServiceBusModelFactory.ServiceBusReceivedMessage(message.Body, messageId: message.MessageId);
        await _processor.DeliverAsync(new ProcessMessageEventArgs(received, new Receiver(this), CancellationToken.None));
    }

    private sealed class Sender(InMemoryServiceBus bus) : ServiceBusSender
    {
        public override Task SendMessageAsync(ServiceBusMessage message, CancellationToken cancellationToken = default) =>
            bus.DeliverAsync(message);

        public override Task CloseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class Processor : ServiceBusProcessor
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;
        public Task DeliverAsync(ProcessMessageEventArgs args) => OnProcessMessageAsync(args);

        public override Task StartProcessingAsync(CancellationToken cancellationToken = default)
        {
            _started.TrySetResult();
            return Task.CompletedTask;
        }

        public override Task StopProcessingAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public override Task CloseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class Receiver(InMemoryServiceBus bus) : ServiceBusReceiver
    {
        public override Task CompleteMessageAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref bus._completed);
            return Task.CompletedTask;
        }

        public override Task DeadLetterMessageAsync(ServiceBusReceivedMessage message, string deadLetterReason,
            string? deadLetterErrorDescription = null, CancellationToken cancellationToken = default)
        {
            bus.DeadLettered.Enqueue(deadLetterReason);
            return Task.CompletedTask;
        }
    }
}
