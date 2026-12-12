var builder = DistributedApplication.CreateBuilder(args);

var sql = builder.AddSqlServer("sql", port: 14330)
                 .WithEnvironment("MSSQL_MEMORY_LIMIT_MB", "4096")   // no máximo 4 GB
                 .WithDataVolume()
                 .AddDatabase("orbitdb");

var redis = builder.AddRedis("redis");

// Prometheus: guarda as métricas de cada teste (o dashboard do Aspire só guarda em memória)
var prometheus = builder.AddContainer("prometheus", "prom/prometheus", "v3.5.0")
                        .WithBindMount("../infra/prometheus", "/etc/prometheus", isReadOnly: true)
                        .WithVolume("orbit-prometheus-data", "/prometheus")
                        .WithArgs("--config.file=/etc/prometheus/prometheus.yml",
                                  "--storage.tsdb.path=/prometheus",
                                  "--storage.tsdb.retention.time=30d",
                                  "--web.enable-otlp-receiver")
                        .WithHttpEndpoint(port: 9090, targetPort: 9090, name: "http");

// Grafana: painéis versionados em infra/grafana (dashboard as code).
// Acesso anônimo como Admin só serve para uso local: nunca expor este container.
builder.AddContainer("grafana", "grafana/grafana", "11.6.0")
       .WithBindMount("../infra/grafana/provisioning", "/etc/grafana/provisioning", isReadOnly: true)
       .WithBindMount("../infra/grafana/dashboards", "/etc/grafana/dashboards", isReadOnly: true)
       .WithEnvironment("PROMETHEUS_URL", prometheus.GetEndpoint("http"))
       .WithEnvironment("GF_AUTH_ANONYMOUS_ENABLED", "true")
       .WithEnvironment("GF_AUTH_ANONYMOUS_ORG_ROLE", "Admin")
       .WithEnvironment("GF_AUTH_DISABLE_LOGIN_FORM", "true")
       .WithEnvironment("GF_DASHBOARDS_DEFAULT_HOME_DASHBOARD_PATH", "/etc/grafana/dashboards/live-ops.json")
       .WithHttpEndpoint(port: 3000, targetPort: 3000, name: "http")
       .WaitFor(prometheus);

var kafka = builder.AddKafka("kafka")
                   .WithKafkaUI()
                   .WithDataVolume();

// Volume de dados: sem ele o emulador apaga o extrato a cada reinício do AppHost e a reconciliação
// de um teste feito antes do reinício encontra o Cosmos vazio.
var cosmos = builder.AddAzureCosmosDB("cosmos")
                    .RunAsEmulator(emulator => emulator.WithDataVolume());

var serviceBus = builder.AddAzureServiceBus("servicebus")
                        .RunAsEmulator();

var migrations = builder.AddDotnetProject("migrations", "../src/migrations/OrbitPay.Migrations.csproj")
                        .WithReference(sql)
                        .WaitFor(sql);

var networkSim = builder.AddDotnetProject("network-sim", "../src/simulators/network-sim/OrbitPay.NetworkSim.csproj");

var authorization = builder.AddDotnetProject("authorization", "../src/services/authorization/OrbitPay.Authorization.csproj")
       .WithReference(sql)
       .WithReference(redis)
       .WithReference(kafka)
       .WithReference(networkSim)
       .WaitForCompletion(migrations)
       .WaitFor(kafka)
       .WaitFor(networkSim);

var outboxRelay = builder.AddDotnetProject("outbox-relay", "../src/services/outbox-relay/OrbitPay.OutboxRelay.csproj")
       .WithReference(sql)
       .WithReference(kafka)
       .WaitForCompletion(migrations)
       .WaitFor(kafka);

var statements = builder.AddDotnetProject("statements", "../src/services/statements/OrbitPay.Statements.csproj")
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

var loyalty = builder.AddDotnetProject("loyalty", "../src/services/loyalty/OrbitPay.Loyalty.csproj")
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

// Serviços enviam as métricas também ao Prometheus (receptor OTLP nativo)
const string metricsEndpoint = "http://localhost:9090/api/v1/otlp/v1/metrics";
foreach (var service in new[] { authorization, outboxRelay, statements, loyalty })
{
    service.WithEnvironment("ORBIT_METRICS_OTLP_ENDPOINT", metricsEndpoint)
           .WaitFor(prometheus);
}

builder.Build().Run();