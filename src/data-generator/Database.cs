using Microsoft.Data.SqlClient;

namespace OrbitPay.DataGenerator;

public sealed class Database(SqlConnection connection)
{
    // Índices secundários: desligados na carga, reconstruídos no final
    private static readonly (string Index, string Table)[] SecondaryIndexes =
    [
        ("ix_accounts_customer", "accounts"),
        ("ix_cards_account", "cards"),
        ("ix_authorizations_card", "authorizations")
    ];

    public async Task<bool> HasGeneratedDataAsync() =>
        (long)(await ScalarAsync("SELECT COUNT_BIG(*) FROM customers"))! > 0;

    public async Task<long> ResetAsync()
    {
        const string sql = """
            DECLARE @first BIGINT = 1001;
            WHILE 1 = 1 BEGIN DELETE TOP (100000) FROM authorizations WHERE account_id >= @first; IF @@ROWCOUNT = 0 BREAK; END;
            WHILE 1 = 1 BEGIN DELETE TOP (100000) FROM cards WHERE account_id >= @first; IF @@ROWCOUNT = 0 BREAK; END;
            WHILE 1 = 1 BEGIN DELETE TOP (100000) FROM accounts WHERE account_id >= @first; IF @@ROWCOUNT = 0 BREAK; END;
            TRUNCATE TABLE customers;
            TRUNCATE TABLE merchants;
            """;
        await ExecAsync(sql);
        return 0;
    }

    public async Task DisableIndexesAsync()
    {
        foreach (var (index, table) in SecondaryIndexes)
            await ExecAsync($"ALTER INDEX {index} ON {table} DISABLE");
    }

    public async Task<long> RebuildIndexesAsync()
    {
        foreach (var (index, table) in SecondaryIndexes)
            await ExecAsync($"ALTER INDEX {index} ON {table} REBUILD");

        // card_token é aleatório: a carga em massa deixa páginas meio vazias.
        // Compacta ao final. Cartões novos são raros, então não há folga (fillfactor).
        await ExecAsync("ALTER INDEX ALL ON cards REBUILD");
        return 0;
    }

    /// <summary>O bulk copy deixa FKs e CHECKs como "não confiáveis"; isto os revalida.</summary>
    public async Task<long> RetrustConstraintsAsync()
    {
        await ExecAsync("ALTER TABLE accounts WITH CHECK CHECK CONSTRAINT ALL");
        await ExecAsync("ALTER TABLE cards WITH CHECK CHECK CONSTRAINT ALL");
        return 0;
    }

    public async Task PrintSizesAsync()
    {
        const string sql = """
            SELECT t.name,
                   SUM(CASE WHEN ps.index_id IN (0, 1) THEN ps.row_count ELSE 0 END) AS row_count,
                   SUM(ps.reserved_page_count) * 8 / 1024.0 AS reserved_mb
              FROM sys.dm_db_partition_stats ps
              JOIN sys.tables t ON t.object_id = ps.object_id
             WHERE t.name IN ('customers', 'accounts', 'cards', 'merchants', 'authorizations')
             GROUP BY t.name
             ORDER BY reserved_mb DESC;
            """;
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 0 };
        await using var reader = await command.ExecuteReaderAsync();

        Console.WriteLine();
        Console.WriteLine("| Tabela | Linhas | Espaço (MB) |");
        Console.WriteLine("| --- | ---: | ---: |");
        while (await reader.ReadAsync())
            Console.WriteLine($"| {reader.GetString(0)} | {reader.GetInt64(1):N0} | {reader.GetDecimal(2):N1} |");
    }

    private async Task ExecAsync(string sql)
    {
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 0 };
        await command.ExecuteNonQueryAsync();
    }

    private async Task<object?> ScalarAsync(string sql)
    {
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 0 };
        return await command.ExecuteScalarAsync();
    }
}