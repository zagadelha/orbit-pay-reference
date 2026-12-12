using Dapper;
using Microsoft.Data.SqlClient;
using OrbitPay.Loyalty;

namespace OrbitPay.Authorization.IntegrationTests;

[Collection("sql")]
public sealed class LoyaltyBatchTests(SqlServerFixture db)
{
    [Fact]
    public async Task Lote_aplica_cada_evento_uma_vez_e_soma_os_pontos_por_conta()
    {
        var (accountA, _) = await TestData.NewCardAsync(db.ConnectionString, limit: 1000m);
        var (accountB, _) = await TestData.NewCardAsync(db.ConnectionString, limit: 1000m);
        var alreadyApplied = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var declined = Guid.NewGuid();
        var other = Guid.NewGuid();

        await using var connection = new SqlConnection(db.ConnectionString);
        await connection.OpenAsync();

        // Um lote anterior já aplicou um evento (10 pontos na conta A)
        await LoyaltyBatch.ApplyAsync(connection, [new PointsEntry(alreadyApplied, accountA, 10)], CancellationToken.None);

        var applied = await LoyaltyBatch.ApplyAsync(connection,
        [
            new PointsEntry(alreadyApplied, accountA, 10),   // reentrega de um lote anterior
            new PointsEntry(first, accountA, 25),
            new PointsEntry(first, accountA, 25),            // reentrega dentro do mesmo lote
            new PointsEntry(second, accountA, 5),
            new PointsEntry(declined, accountA, 0),          // recusa: registrada, sem pontos
            new PointsEntry(other, accountB, 7)
        ], CancellationToken.None);

        Assert.True(applied.SetEquals([first, second, declined, other]),
            "Devem ser aplicados só os quatro eventos novos, cada um uma vez.");
        Assert.Equal(40, await connection.ExecuteScalarAsync<long>(
            "SELECT points FROM loyalty_points WHERE account_id = @accountA", new { accountA }));
        Assert.Equal(7, await connection.ExecuteScalarAsync<long>(
            "SELECT points FROM loyalty_points WHERE account_id = @accountB", new { accountB }));
        Assert.Equal(5, await connection.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM processed_events WHERE consumer = 'loyalty' AND event_id IN @ids",
            new { ids = new[] { alreadyApplied, first, second, declined, other } }));
    }
}
