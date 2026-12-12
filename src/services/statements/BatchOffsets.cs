using Confluent.Kafka;

namespace OrbitPay.Statements;

/// <summary>Offsets a armazenar depois de um lote: a última mensagem de cada partição, mais um.</summary>
public static class BatchOffsets
{
    public static IReadOnlyList<TopicPartitionOffset> ToStore(IEnumerable<TopicPartitionOffset> consumed) =>
        consumed
            .GroupBy(m => m.TopicPartition)
            .Select(g => new TopicPartitionOffset(g.Key, new Offset(g.Max(m => m.Offset.Value) + 1)))
            .ToList();
}
