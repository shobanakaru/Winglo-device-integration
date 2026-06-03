using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using WingloLIS.Configuration;

namespace WingloLIS.Services;

public sealed class AssayMappingService : IAssayMappingService
{
    private readonly WingloOptions options;
    private readonly ILogger<AssayMappingService> logger;

    public AssayMappingService(IOptions<WingloOptions> options, ILogger<AssayMappingService> logger)
    {
        this.options = options.Value;
        this.logger = logger;
    }

    public Task<MappedCode> MapOrderCodeAsync(string macId, string? lisAssayCode, string? lisSpecimenName, CancellationToken cancellationToken = default)
    {
        var mapping = FindConfiguredMapping(macId, lisAssayCode, lisSpecimenName, orderDirection: true)
            ?? FindSqliteMapping(macId, lisAssayCode, lisSpecimenName, orderDirection: true);

        if (mapping is null)
        {
            LogUnmapped("order", macId, lisAssayCode, lisSpecimenName);
            return Task.FromResult(new MappedCode(lisAssayCode, lisSpecimenName, false));
        }

        logger.LogInformation("Applied Winglo order mapping for MacID={MacID}. LISAssayCode={LISAssayCode}, DeviceAssayCode={DeviceAssayCode}, LISSpecimenName={LISSpecimenName}, DeviceSpecimenName={DeviceSpecimenName}.",
            macId, mapping.LISAssayCode, mapping.DeviceAssayCode, mapping.LISSpecimenName, mapping.DeviceSpecimenName);

        return Task.FromResult(new MappedCode(mapping.DeviceAssayCode, mapping.DeviceSpecimenName ?? lisSpecimenName, true));
    }

    public Task<MappedCode> MapResultCodeAsync(string macId, string? deviceAssayCode, string? deviceSpecimenName, CancellationToken cancellationToken = default)
    {
        var mapping = FindConfiguredMapping(macId, deviceAssayCode, deviceSpecimenName, orderDirection: false)
            ?? FindSqliteMapping(macId, deviceAssayCode, deviceSpecimenName, orderDirection: false);

        if (mapping is null)
        {
            LogUnmapped("result", macId, deviceAssayCode, deviceSpecimenName);
            return Task.FromResult(new MappedCode(deviceAssayCode, deviceSpecimenName, false));
        }

        logger.LogInformation("Applied Winglo result mapping for MacID={MacID}. DeviceAssayCode={DeviceAssayCode}, LISAssayCode={LISAssayCode}, DeviceSpecimenName={DeviceSpecimenName}, LISSpecimenName={LISSpecimenName}.",
            macId, mapping.DeviceAssayCode, mapping.LISAssayCode, mapping.DeviceSpecimenName, mapping.LISSpecimenName);

        return Task.FromResult(new MappedCode(mapping.LISAssayCode, mapping.LISSpecimenName ?? deviceSpecimenName, true));
    }

    private AssayMappingOptions? FindConfiguredMapping(string macId, string? assayCode, string? specimenName, bool orderDirection)
    {
        return options.Mappings.FirstOrDefault(m =>
            m.IsActive
            && string.Equals(m.MacID, macId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(orderDirection ? m.LISAssayCode : m.DeviceAssayCode, assayCode, StringComparison.OrdinalIgnoreCase)
            && (string.IsNullOrWhiteSpace(specimenName)
                || string.IsNullOrWhiteSpace(orderDirection ? m.LISSpecimenName : m.DeviceSpecimenName)
                || string.Equals(orderDirection ? m.LISSpecimenName : m.DeviceSpecimenName, specimenName, StringComparison.OrdinalIgnoreCase)));
    }

    private AssayMappingOptions? FindSqliteMapping(string macId, string? assayCode, string? specimenName, bool orderDirection)
    {
        if (string.IsNullOrWhiteSpace(options.MappingDatabasePath) || !File.Exists(options.MappingDatabasePath))
        {
            return null;
        }

        try
        {
            using var connection = new SqliteConnection($"Data Source={options.MappingDatabasePath}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = orderDirection
                ? "SELECT MacID, LISAssayCode, DeviceAssayCode, LISSpecimenName, DeviceSpecimenName, IsActive FROM AssayMapping WHERE MacID = $macId AND LISAssayCode = $assayCode AND (LISSpecimenName = $specimenName OR $specimenName IS NULL OR LISSpecimenName IS NULL OR LISSpecimenName = '') AND IsActive <> 0 LIMIT 1"
                : "SELECT MacID, LISAssayCode, DeviceAssayCode, LISSpecimenName, DeviceSpecimenName, IsActive FROM AssayMapping WHERE MacID = $macId AND DeviceAssayCode = $assayCode AND (DeviceSpecimenName = $specimenName OR $specimenName IS NULL OR DeviceSpecimenName IS NULL OR DeviceSpecimenName = '') AND IsActive <> 0 LIMIT 1";
            command.Parameters.AddWithValue("$macId", macId);
            command.Parameters.AddWithValue("$assayCode", assayCode ?? "");
            command.Parameters.AddWithValue("$specimenName", string.IsNullOrWhiteSpace(specimenName) ? DBNull.Value : specimenName);

            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            return new AssayMappingOptions
            {
                MacID = reader.GetString(0),
                LISAssayCode = reader.GetString(1),
                DeviceAssayCode = reader.GetString(2),
                LISSpecimenName = reader.IsDBNull(3) ? null : reader.GetString(3),
                DeviceSpecimenName = reader.IsDBNull(4) ? null : reader.GetString(4),
                IsActive = !reader.IsDBNull(5) && reader.GetBoolean(5)
            };
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to read assay mapping SQLite database {MappingDatabasePath}.", options.MappingDatabasePath);
            return null;
        }
    }

    private void LogUnmapped(string direction, string macId, string? assayCode, string? specimenName)
    {
        if (options.LogUnmappedAssays)
        {
            logger.LogWarning("No Winglo {Direction} mapping found for MacID={MacID}, AssayCode={AssayCode}, SpecimenName={SpecimenName}. Passing through original values.", direction, macId, assayCode, specimenName);
        }
    }
}
