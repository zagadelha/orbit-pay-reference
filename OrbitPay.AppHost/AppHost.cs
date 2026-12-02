var builder = DistributedApplication.CreateBuilder(args);

var sql = builder.AddSqlServer("sql", port: 14330)
                 .WithEnvironment("MSSQL_MEMORY_LIMIT_MB", "4096")   // no máximo 4 GB
                 .WithDataVolume()
                 .AddDatabase("orbitdb");

var redis = builder.AddRedis("redis");

var kafka = builder.AddKafka("kafka")
                   .WithKafkaUI()
                   .WithDataVolume();

var cosmos = builder.AddAzureCosmosDB("cosmos")
                    .RunAsEmulator();

var serviceBus = builder.AddAzureServiceBus("servicebus")
                        .RunAsEmulator();

var migrations = builder.AddDotnetProject("migrations", "../src/migrations/OrbitPay.Migrations.csproj")
                        .WithReference(sql)
                        .WaitFor(sql);

var networkSim = builder.AddDotnetProject("network-sim", "../src/simulators/network-sim/OrbitPay.NetworkSim.csproj");

builder.AddDotnetProject("authorization", "../src/services/authorization/OrbitPay.Authorization.csproj")
       .WithReference(sql)
       .WithReference(redis)
       .WithReference(kafka)
       .WithReference(networkSim)
       .WaitForCompletion(migrations)
       .WaitFor(kafka)
       .WaitFor(networkSim);

builder.AddDotnetProject("outbox-relay", "../src/services/outbox-relay/OrbitPay.OutboxRelay.csproj")
       .WithReference(sql)
       .WithReference(kafka)
       .WaitForCompletion(migrations)
       .WaitFor(kafka);

builder.AddDotnetProject("statements", "../src/services/statements/OrbitPay.Statements.csproj")
       .WithReference(cosmos)
       .WithReference(kafka)
       .WaitFor(cosmos)
       .WaitFor(kafka);

serviceBus.AddServiceBusQueue("loyalty-redemptions")
          .WithProperties(queue =>
          {
              queue.MaxDeliveryCount = 5;                                                // 5 tentativas, depois DLQ nativa
              queue.RequiresDuplicateDetection = true;                                   // descarta MessageId repetido...
              queue.DuplicateDetectionHistoryTimeWindow = TimeSpan.FromMinutes(5);       // máximo do emulador
              queue.DeadLetteringOnMessageExpiration = true;                             // expirou? DLQ, nunca descarte silencioso     
          });

builder.AddDotnetProject("loyalty", "../src/services/loyalty/OrbitPay.Loyalty.csproj")
       .WithReference(sql)
       .WithReference(kafka)
       .WithReference(serviceBus)
       .WaitForCompletion(migrations)
       .WaitFor(kafka)
       .WaitFor(serviceBus);

builder.AddDotnetProject("data-generator", "../src/data-generator/OrbitPay.DataGenerator.csproj")
       .WithReference(sql)
       .WaitForCompletion(migrations)
       .WithArgs("--customers", "1000000", "--history", "1000000")
       .WithExplicitStart();   // só roda quando você clicar em ▶ no dashboard

builder.Build().Run();