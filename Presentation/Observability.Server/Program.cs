using DistributedLock.InMemory;
using DistributedLock.Redis;
using IdentifierGenerator;
using Observability.Database;
using Observability.Server.Endpoints;
using Observability.Server.Libraries.HealthCheck;
using Observability.Server.Models;
using Observability.Server.Services;

var builder = WebApplication.CreateBuilder(args);
if (string.IsNullOrWhiteSpace(builder.Configuration[WebHostDefaults.HttpPortsKey]) && string.IsNullOrWhiteSpace(builder.Configuration[WebHostDefaults.HttpsPortsKey]))
    builder.Configuration[WebHostDefaults.ServerUrlsKey] ??= "http://127.0.0.1:4318";

var section = builder.Configuration.GetRequiredSection("ObservabilityServer");
var options = section.Get<ReceiverOptions>() ?? new ReceiverOptions();
options.Validate();
builder.Services.AddSingleton(options);
builder.WebHost.ConfigureKestrel(server => server.Limits.MaxRequestBodySize = options.MaxRequestBodySize);

var connection = builder.Configuration.GetConnectionString("observabilityConnection");
ArgumentException.ThrowIfNullOrWhiteSpace(connection, "ConnectionStrings:observabilityConnection");
var redis = builder.Configuration.GetConnectionString("redisConnection");
if (string.IsNullOrWhiteSpace(redis))
{
    builder.Services.AddInMemoryLock();
    builder.Services.AddIdentifierGenerator(settings =>
    {
        settings.DataCenterId = 0;
        settings.MachineId = 0;
    });
}
else
{
    builder.Services.AddRedisLock(settings =>
    {
        settings.Configuration = redis;
        settings.InstanceName = "NetEngine.Observability.Lock:";
    });
    builder.Services.AddIdentifierGenerator(settings =>
    {
        settings.RedisConfiguration = redis;
        settings.InstanceName = "NetEngine.Observability.Id:";
    });
}

builder.Services.AddObservabilityStorage(connection, retention => section.GetSection("Retention").Bind(retention));
builder.Services.AddHealthChecks().AddCheck<StorageHealthCheck>("Observability.Write");
builder.Services.AddSingleton<OtlpReceiver>();
builder.Services.AddOpenApi();

var app = builder.Build();
if (app.Environment.IsDevelopment())
    app.MapOpenApi();
app.MapHealthChecks("/healthz");
app.MapOtlpEndpoints();
app.Run();