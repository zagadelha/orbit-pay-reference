using DbUp;
using DbUp.Engine;
using Microsoft.Data.SqlClient;

namespace OrbitPay.Migrations;

public static class DatabaseMigrator
{
    public static DatabaseUpgradeResult Run(string connectionString, bool logToConsole = true)
    {
        EnsureDatabase.For.SqlDatabase(connectionString);
        AllowDelayedDurability(connectionString);

        var builder = DeployChanges.To
            .SqlDatabase(connectionString)
            .WithScriptsEmbeddedInAssembly(typeof(DatabaseMigrator).Assembly)
            .WithTransactionPerScript();

        builder = logToConsole ? builder.LogToConsole() : builder.LogToNowhere();

        return builder.Build().PerformUpgrade();
    }

    /// <summary>
    /// Permite que transações escolham durabilidade adiada (ADR-0013). Fica fora do DbUp porque
    /// ALTER DATABASE não roda dentro da transação que o DbUp abre para cada script.
    /// </summary>
    private static void AllowDelayedDurability(string connectionString)
    {
        using var connection = new SqlConnection(connectionString);
        connection.Open();
        using var command = new SqlCommand(
            """
            IF (SELECT delayed_durability FROM sys.databases WHERE name = DB_NAME()) = 0
                ALTER DATABASE CURRENT SET DELAYED_DURABILITY = ALLOWED;
            """, connection);
        command.ExecuteNonQuery();
    }
}
