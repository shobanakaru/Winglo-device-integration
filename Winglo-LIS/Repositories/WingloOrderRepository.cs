using Microsoft.Extensions.Options;
using MySqlConnector;
using WingloLIS.Configuration;
using WingloLIS.Models;

namespace WingloLIS.Repositories;

public sealed class WingloOrderRepository : WingloRepositoryBase, IWingloOrderRepository
{
    private readonly ILogger<WingloOrderRepository> logger;

    public WingloOrderRepository(IOptions<WingloOptions> options, ILogger<WingloOrderRepository> logger) : base(options)
    {
        this.logger = logger;
    }

    public async Task<IReadOnlyList<PatientOrder>> GetOrdersBySampleAsync(string macId, string sampleNumber, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT UID, MacID, VisitID, Samplenumber, PatientName, Age, Sex, AssayCode, SpecimenName, Flag,
                   InsertAt, Picked, PhysicianName, ClientName, Remarks
            FROM mac_patient_information
            WHERE MacID = @macId
              AND Samplenumber = @sampleNumber;
            """;

        logger.LogInformation("Fetching Winglo query-mode orders for MacID={MacID}, SampleNumber={SampleNumber}.", macId, sampleNumber);
        return await QueryOrdersAsync(sql, command =>
        {
            command.Parameters.AddWithValue("@macId", macId);
            command.Parameters.AddWithValue("@sampleNumber", sampleNumber);
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<PatientOrder>> GetPendingOrdersAsync(string macId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT UID, MacID, VisitID, Samplenumber, PatientName, Age, Sex, AssayCode, SpecimenName, Flag,
                   InsertAt, Picked, PhysicianName, ClientName, Remarks
            FROM mac_patient_information
            WHERE MacID = @macId
              AND Picked = '0';
            """;

        logger.LogInformation("Fetching Winglo push-mode pending orders for MacID={MacID}.", macId);
        return await QueryOrdersAsync(sql, command => command.Parameters.AddWithValue("@macId", macId), cancellationToken);
    }

    public async Task MarkOrderPickedAsync(string macId, string sampleNumber, string assayCode, string pickedValue, CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE mac_patient_information
            SET Picked = @picked
            WHERE MacID = @macId
              AND Samplenumber = @sampleNumber
              AND AssayCode = @assayCode;
            """;

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand(sql, connection);
        command.Parameters.AddWithValue("@picked", pickedValue);
        command.Parameters.AddWithValue("@macId", macId);
        command.Parameters.AddWithValue("@sampleNumber", sampleNumber);
        command.Parameters.AddWithValue("@assayCode", assayCode);
        var affected = await command.ExecuteNonQueryAsync(cancellationToken);
        logger.LogInformation("Marked Winglo order picked={Picked} for MacID={MacID}, SampleNumber={SampleNumber}, AssayCode={AssayCode}. Rows affected={RowsAffected}.", pickedValue, macId, sampleNumber, assayCode, affected);
    }

    private async Task<IReadOnlyList<PatientOrder>> QueryOrdersAsync(string sql, Action<MySqlCommand> configure, CancellationToken cancellationToken)
    {
        var orders = new List<PatientOrder>();
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand(sql, connection);
        configure(command);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            orders.Add(new PatientOrder
            {
                UID = reader.GetInt32("UID"),
                MacID = GetNullableString(reader, "MacID"),
                VisitID = GetNullableString(reader, "VisitID"),
                Samplenumber = GetNullableString(reader, "Samplenumber"),
                PatientName = GetNullableString(reader, "PatientName"),
                Age = GetNullableString(reader, "Age"),
                Sex = GetNullableString(reader, "Sex"),
                AssayCode = GetNullableString(reader, "AssayCode"),
                SpecimenName = GetNullableString(reader, "SpecimenName"),
                Flag = GetNullableString(reader, "Flag"),
                InsertAt = GetNullableString(reader, "InsertAt"),
                Picked = GetNullableString(reader, "Picked"),
                PhysicianName = GetNullableString(reader, "PhysicianName"),
                ClientName = GetNullableString(reader, "ClientName"),
                Remarks = GetNullableString(reader, "Remarks")
            });
        }

        logger.LogInformation("Fetched {OrderCount} Winglo order row(s).", orders.Count);
        return orders;
    }

    private static string? GetNullableString(MySqlDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }
}
