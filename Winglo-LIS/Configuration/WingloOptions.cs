namespace WingloLIS.Configuration;

public sealed class WingloOptions
{
    public string DeviceId { get; init; } = "";
    public string MachineName { get; init; } = "";
    public string OrderMode { get; init; } = "query";
    public string TimestampFormat { get; init; } = "yyyy-MM-dd HH:mm:ss";
    public bool DeriveDobFromAge { get; init; } = true;
    public bool MarkOrderPickedOnQueryResponse { get; init; } = true;
    public string MarkResultPickedOnInsert { get; init; } = "0";
    public string ResultProcessedValueOnInsertOrUpdate { get; init; } = "N";
    public bool LogUnmappedAssays { get; init; } = true;
    public string OrderNotFoundErrorCode { get; init; } = "ORDER_NOT_FOUND";
    public string MySqlConnectionString { get; init; } = "";
    public string MappingDatabasePath { get; init; } = "";
    public IReadOnlyList<AssayMappingOptions> Mappings { get; init; } = [];
}

public sealed class AssayMappingOptions
{
    public string MacID { get; init; } = "";
    public string LISAssayCode { get; init; } = "";
    public string DeviceAssayCode { get; init; } = "";
    public string? LISSpecimenName { get; init; }
    public string? DeviceSpecimenName { get; init; }
    public bool IsActive { get; init; } = true;
}
