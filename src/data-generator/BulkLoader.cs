using System.Data;
using Microsoft.Data.SqlClient;

namespace OrbitPay.DataGenerator;

public sealed class BulkLoader(SqlConnection connection, int batchSize)
{
    public async Task<long> LoadAsync(TableSpec spec, IEnumerable<object?[]> rows)
    {
        var table = new DataTable(spec.Name);
        foreach (var column in spec.Columns)
            table.Columns.Add(column.Name, column.Type);

        // Sem CheckConstraints: carga mais rápida, constraints revalidadas no final
        using var bulk = new SqlBulkCopy(connection, SqlBulkCopyOptions.TableLock, null)
        {
            DestinationTableName = spec.Name,
            BatchSize = batchSize,
            BulkCopyTimeout = 0,
            EnableStreaming = true
        };
        // Mapeamento por nome: sem isso o SqlBulkCopy mapeia por posição
        foreach (var column in spec.Columns)
            bulk.ColumnMappings.Add(column.Name, column.Name);

        long total = 0;
        foreach (var row in rows)
        {
            table.Rows.Add(row);
            if (table.Rows.Count < batchSize) continue;

            await bulk.WriteToServerAsync(table);
            total += table.Rows.Count;
            table.Clear();
            if (total % (batchSize * 5) == 0)
                Console.WriteLine($"    {spec.Name}: {total:N0} linhas");
        }

        if (table.Rows.Count > 0)
        {
            await bulk.WriteToServerAsync(table);
            total += table.Rows.Count;
        }
        return total;
    }
}