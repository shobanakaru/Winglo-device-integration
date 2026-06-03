using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using MySqlConnector;
using UniversaLIS.Models;
using WingloLIS.Configuration;
using WingloLIS.Logging;
using WingloLIS.Repositories;
using WingloLIS.Services;

var builder = WebApplication.CreateBuilder(args);

var fileLogDirectory = builder.Configuration["Logging:File:DirectoryPath"];
if (string.IsNullOrWhiteSpace(fileLogDirectory))
{
    fileLogDirectory = Path.Combine(AppContext.BaseDirectory, "Winglo-LIS", "Logs");
}

var fileLogLevelName = builder.Configuration["Logging:File:MinimumLevel"];
if (!Enum.TryParse<LogLevel>(fileLogLevelName, ignoreCase: true, out var fileLogLevel))
{
    fileLogLevel = LogLevel.Information;
}

builder.Logging.AddProvider(new SimpleFileLoggerProvider(fileLogDirectory, fileLogLevel));

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.Configure<WingloOptions>(builder.Configuration.GetSection("Winglo"));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IAgeDobService, AgeDobService>();
builder.Services.AddSingleton<IAssayMappingService, AssayMappingService>();
builder.Services.AddSingleton<IWingloOrderRepository, WingloOrderRepository>();
builder.Services.AddSingleton<IWingloResultRepository, WingloResultRepository>();
builder.Services.AddSingleton<IWingloIntegrationService, WingloIntegrationService>();

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI();

app.MapGet("/", (IOptions<WingloOptions> options) => Results.Ok(new
{
    service = "Winglo-LIS",
    deviceId = options.Value.DeviceId,
    machineName = options.Value.MachineName,
    orderMode = options.Value.OrderMode
}));

app.MapGet("/health", (IOptions<WingloOptions> options) => Results.Ok(new
{
    status = "ok",
    deviceId = options.Value.DeviceId,
    utc = DateTimeOffset.UtcNow
}));

app.MapGet("/health/db", async (IOptions<WingloOptions> options, CancellationToken cancellationToken) =>
{
    var cs = options.Value.MySqlConnectionString;
    if (string.IsNullOrWhiteSpace(cs))
    {
        return Results.Problem("Winglo:MySqlConnectionString is empty.", statusCode: StatusCodes.Status500InternalServerError);
    }

    var builder = new MySqlConnectionStringBuilder(cs);
    try
    {
        await using var connection = new MySqlConnection(cs);
        await connection.OpenAsync(cancellationToken);
        return Results.Ok(new
        {
            status = "ok",
            server = builder.Server,
            port = builder.Port,
            database = builder.Database,
            user = builder.UserID
        });
    }
    catch (MySqlException ex)
    {
        return Results.Problem(
            $"Database unreachable: {ex.Message}",
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "MySQL Connection Failed",
            extensions: new Dictionary<string, object?>
            {
                ["server"] = builder.Server,
                ["port"] = builder.Port,
                ["database"] = builder.Database,
                ["user"] = builder.UserID,
                ["mysqlErrorCode"] = ex.ErrorCode.ToString()
            });
    }
});

app.MapGet("/diag/config", (IOptions<WingloOptions> options) =>
{
    var cs = options.Value.MySqlConnectionString;
    if (string.IsNullOrWhiteSpace(cs))
    {
        return Results.Ok(new
        {
            deviceId = options.Value.DeviceId,
            machineName = options.Value.MachineName,
            orderMode = options.Value.OrderMode,
            mysqlConfigured = false
        });
    }

    var builder = new MySqlConnectionStringBuilder(cs);
    return Results.Ok(new
    {
        deviceId = options.Value.DeviceId,
        machineName = options.Value.MachineName,
        orderMode = options.Value.OrderMode,
        mysqlConfigured = true,
        mysqlServer = builder.Server,
        mysqlPort = builder.Port,
        mysqlDatabase = builder.Database,
        mysqlUser = builder.UserID
    });
});

app.MapGet("/requests/samples", async (IWingloIntegrationService service, ILoggerFactory loggerFactory) =>
{
    var logger = loggerFactory.CreateLogger("WingloLIS.Requests");
    try
    {
        var response = await service.GetPendingOrdersAsync();
        return Results.Json(response);
    }
    catch (MySqlException ex)
    {
        logger.LogError(ex, "Failed to fetch pending Winglo orders due to MySQL connectivity.");
        return Results.Problem("Database is unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Failed to fetch pending Winglo orders.");
        return Results.Problem("Failed to fetch pending orders.", statusCode: StatusCodes.Status500InternalServerError);
    }
}).WithName("QueryPendingRequests");

app.MapGet("/requests/samples/{sampleNumber}", async (string sampleNumber, IWingloIntegrationService service, ILoggerFactory loggerFactory) =>
{
    var logger = loggerFactory.CreateLogger("WingloLIS.Requests");
    try
    {
        var response = await service.GetOrdersBySampleAsync(sampleNumber);
        return Results.Json(response);
    }
    catch (MySqlException ex)
    {
        logger.LogError(ex, "Failed to fetch Winglo orders for sample {SampleNumber} due to MySQL connectivity.", sampleNumber);
        return Results.Problem("Database is unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Failed to fetch Winglo orders for sample {SampleNumber}.", sampleNumber);
        return Results.Problem("Failed to fetch sample orders.", statusCode: StatusCodes.Status500InternalServerError);
    }
}).WithName("QueryPendingRequestsBySampleID");

app.MapPost("/requests/pending", async ([FromBody] List<PatientRequest> patientRequests, IWingloIntegrationService service, ILoggerFactory loggerFactory) =>
{
    var logger = loggerFactory.CreateLogger("WingloLIS.Requests");
    try
    {
        await service.ResetOrdersPendingAsync(patientRequests);
        return Results.Ok();
    }
    catch (MySqlException ex)
    {
        logger.LogError(ex, "Failed to reset Winglo orders to pending due to MySQL connectivity.");
        return Results.Problem("Database is unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Failed to reset Winglo orders to pending.");
        return Results.Problem("Failed to reset pending orders.", statusCode: StatusCodes.Status500InternalServerError);
    }
}).WithName("ResetPendingOrders");

app.MapPost("/reports", async ([FromBody] List<Patient> patientResults, IWingloIntegrationService service, ILoggerFactory loggerFactory) =>
{
    var logger = loggerFactory.CreateLogger("WingloLIS.Reports");
    try
    {
        var payloadJson = System.Text.Json.JsonSerializer.Serialize(patientResults);
        logger.LogInformation(
            "Received /reports payload. PatientCount={PatientCount}. Payload={Payload}",
            patientResults.Count,
            payloadJson);

        await service.SaveResultsAsync(patientResults);
        return Results.Accepted();
    }
    catch (MySqlException ex)
    {
        logger.LogError(ex, "Failed to persist Winglo result report due to MySQL connectivity.");
        return Results.Problem("Database is unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Failed to persist Winglo result report.");
        return Results.Problem("Failed to persist results.", statusCode: StatusCodes.Status500InternalServerError);
    }
}).WithName("PostResultReports");

app.Run();

public partial class Program { }
