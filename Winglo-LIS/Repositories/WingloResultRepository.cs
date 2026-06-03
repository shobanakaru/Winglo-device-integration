using Microsoft.Extensions.Options;
using MySqlConnector;
using WingloLIS.Configuration;
using WingloLIS.Models;
using WingloLIS.Services;

namespace WingloLIS.Repositories;

public sealed class WingloResultRepository : WingloRepositoryBase, IWingloResultRepository
{
    private readonly ILogger<WingloResultRepository> logger;

    public WingloResultRepository(IOptions<WingloOptions> options, ILogger<WingloResultRepository> logger) : base(options)
    {
        this.logger = logger;
    }

    public async Task<PatientOrder?> FindOrderContextAsync(string macId, string sampleNumber, string assayCode, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT UID, MacID, VisitID, Samplenumber, PatientName, Age, Sex, AssayCode, SpecimenName, Flag,
                   InsertAt, Picked, PhysicianName, ClientName, Remarks
            FROM mac_patient_information
            WHERE MacID = @macId
              AND Samplenumber = @sampleNumber
              AND AssayCode = @assayCode
            LIMIT 1;
            """;

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand(sql, connection);
        command.Parameters.AddWithValue("@macId", macId);
        command.Parameters.AddWithValue("@sampleNumber", sampleNumber);
        command.Parameters.AddWithValue("@assayCode", assayCode);
        var order = await ReadFirstOrderAsync(command, cancellationToken);
        if (order is null)
        {
            logger.LogWarning("No Winglo order context found for MacID={MacID}, SampleNumber={SampleNumber}, AssayCode={AssayCode}.", macId, sampleNumber, assayCode);
        }
        return order;
    }

    public async Task<PatientOrder?> FindOrderContextBySampleAsync(string macId, string sampleNumber, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT UID, MacID, VisitID, Samplenumber, PatientName, Age, Sex, AssayCode, SpecimenName, Flag,
                   InsertAt, Picked, PhysicianName, ClientName, Remarks
            FROM mac_patient_information
            WHERE MacID = @macId
              AND Samplenumber = @sampleNumber
            ORDER BY UID DESC
            LIMIT 1;
            """;

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand(sql, connection);
        command.Parameters.AddWithValue("@macId", macId);
        command.Parameters.AddWithValue("@sampleNumber", sampleNumber);
        var order = await ReadFirstOrderAsync(command, cancellationToken);
        if (order is null)
        {
            logger.LogWarning("No Winglo order context found by sample fallback for MacID={MacID}, SampleNumber={SampleNumber}.", macId, sampleNumber);
        }
        return order;
    }

    public async Task<PatientOrder?> FindOrderContextBySampleAnyMacAsync(string sampleNumber, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT UID, MacID, VisitID, Samplenumber, PatientName, Age, Sex, AssayCode, SpecimenName, Flag,
                   InsertAt, Picked, PhysicianName, ClientName, Remarks
            FROM mac_patient_information
            WHERE Samplenumber = @sampleNumber
            ORDER BY UID DESC
            LIMIT 1;
            """;

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand(sql, connection);
        command.Parameters.AddWithValue("@sampleNumber", sampleNumber);
        var order = await ReadFirstOrderAsync(command, cancellationToken);
        if (order is null)
        {
            logger.LogWarning("No Winglo order context found by sample-only fallback for SampleNumber={SampleNumber}.", sampleNumber);
        }
        return order;
    }

    private static async Task<PatientOrder?> ReadFirstOrderAsync(MySqlCommand command, CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new PatientOrder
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
        };
    }

    public async Task UpsertResultAsync(ResultRecord result, CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        var exists = await ResultExistsAsync(connection, result, cancellationToken);
        if (exists)
        {
            await UpdateResultAsync(connection, result, cancellationToken);
            logger.LogInformation("Updated Winglo result for MacID={MacID}, SampleNumber={SampleNumber}, AssayCode={AssayCode}.", result.MacID, result.Samplenumber, result.AssayCode);
            return;
        }

        await InsertResultAsync(connection, result, cancellationToken);
        logger.LogInformation("Inserted Winglo result for MacID={MacID}, SampleNumber={SampleNumber}, AssayCode={AssayCode}.", result.MacID, result.Samplenumber, result.AssayCode);
    }

    private static async Task<bool> ResultExistsAsync(MySqlConnection connection, ResultRecord result, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT UID
            FROM mac_patient_resultdata
            WHERE MacID = @macId
              AND Samplenumber = @sampleNumber
              AND AssayCode = @assayCode
            LIMIT 1;
            """;

        await using var command = new MySqlCommand(sql, connection);
        command.Parameters.AddWithValue("@macId", result.MacID);
        command.Parameters.AddWithValue("@sampleNumber", result.Samplenumber);
        command.Parameters.AddWithValue("@assayCode", result.AssayCode);
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    private static async Task InsertResultAsync(MySqlConnection connection, ResultRecord result, CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO mac_patient_resultdata
            (
              MachineName, MacID, VisitID, Samplenumber, AssayCode, Result, Unit, RRange, ResultType,
              ResultFlag, ResultCompletedTime, InsertTime, Picked, ErrorCode, Comment, IsProcessed
            )
            VALUES
            (
              @machineName, @macId, @visitId, @sampleNumber, @assayCode, @result, @unit, @rRange, @resultType,
              @resultFlag, @resultCompletedTime, @insertTime, @picked, @errorCode, @comment, @isProcessed
            );
            """;

        await using var command = new MySqlCommand(sql, connection);
        AddResultParameters(command, result);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task UpdateResultAsync(MySqlConnection connection, ResultRecord result, CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE mac_patient_resultdata
            SET
              MachineName = @machineName,
              VisitID = @visitId,
              Result = @result,
              Unit = @unit,
              RRange = @rRange,
              ResultType = @resultType,
              ResultFlag = @resultFlag,
              ResultCompletedTime = @resultCompletedTime,
              InsertTime = @insertTime,
              Picked = @picked,
              IsProcessed = @isProcessed,
              ErrorCode = @errorCode,
              Comment = @comment
            WHERE MacID = @macId
              AND Samplenumber = @sampleNumber
              AND AssayCode = @assayCode;
            """;

        await using var command = new MySqlCommand(sql, connection);
        AddResultParameters(command, result);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static void AddResultParameters(MySqlCommand command, ResultRecord result)
    {
        command.Parameters.AddWithValue("@machineName", DbValue(FieldLength.Clip(result.MachineName, 20)));
        command.Parameters.AddWithValue("@macId", DbValue(FieldLength.Clip(result.MacID, 255)));
        command.Parameters.AddWithValue("@visitId", DbValue(FieldLength.Clip(result.VisitID, 20)));
        command.Parameters.AddWithValue("@sampleNumber", DbValue(FieldLength.Clip(result.Samplenumber, 20)));
        command.Parameters.AddWithValue("@assayCode", DbValue(FieldLength.Clip(result.AssayCode, 255)));
        command.Parameters.AddWithValue("@result", DbValue(FieldLength.Clip(result.Result, 255)));
        command.Parameters.AddWithValue("@unit", DbValue(FieldLength.Clip(result.Unit, 225)));
        command.Parameters.AddWithValue("@rRange", DbValue(FieldLength.Clip(result.RRange, 255)));
        command.Parameters.AddWithValue("@resultType", DbValue(FieldLength.Clip(result.ResultType, 255)));
        command.Parameters.AddWithValue("@resultFlag", DbValue(FieldLength.Clip(result.ResultFlag, 25)));
        command.Parameters.AddWithValue("@resultCompletedTime", DbValue(FieldLength.Clip(result.ResultCompletedTime, 50)));
        command.Parameters.AddWithValue("@insertTime", DbValue(FieldLength.Clip(result.InsertTime, 50)));
        command.Parameters.AddWithValue("@picked", DbValue(result.Picked));
        command.Parameters.AddWithValue("@isProcessed", DbValue(result.IsProcessed));
        command.Parameters.AddWithValue("@errorCode", DbValue(FieldLength.Clip(result.ErrorCode, 50)));
        command.Parameters.AddWithValue("@comment", DbValue(FieldLength.Clip(result.Comment, 50)));
    }

    private static object DbValue(string? value) => string.IsNullOrEmpty(value) ? DBNull.Value : value;

    private static string? GetNullableString(MySqlDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }
}
