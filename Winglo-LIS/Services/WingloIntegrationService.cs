using Microsoft.Extensions.Options;
using UniversaLIS.Models;
using WingloLIS.Configuration;
using WingloLIS.Models;
using WingloLIS.Repositories;

namespace WingloLIS.Services;

public sealed class WingloIntegrationService : IWingloIntegrationService
{
    private static readonly string[] PatientFields =
    [
        "FrameNumber", "Sequence#", "PracticePatientID", "LabPatientID", "PatientID3", "PatientName", "MMName",
        "DOB", "Sex", "Race", "Address", "Reserved", "TelNo", "AttendingPhysicianID", "Special1", "Special2",
        "Height", "Weight", "Diagnosis", "ActiveMeds", "Diet", "PF1", "PF2", "AdmDates", "AdmStatus", "Location",
        "AltCodeNature", "AltCode", "Religion", "MaritalStatus", "IsolationStatus", "Language", "HospService",
        "HospInstitution", "DosageCategory"
    ];

    private readonly WingloOptions options;
    private readonly IWingloOrderRepository orderRepository;
    private readonly IWingloResultRepository resultRepository;
    private readonly IAssayMappingService mappingService;
    private readonly IAgeDobService ageDobService;
    private readonly TimeProvider timeProvider;
    private readonly ILogger<WingloIntegrationService> logger;

    public WingloIntegrationService(
        IOptions<WingloOptions> options,
        IWingloOrderRepository orderRepository,
        IWingloResultRepository resultRepository,
        IAssayMappingService mappingService,
        IAgeDobService ageDobService,
        TimeProvider timeProvider,
        ILogger<WingloIntegrationService> logger)
    {
        this.options = options.Value;
        this.orderRepository = orderRepository;
        this.resultRepository = resultRepository;
        this.mappingService = mappingService;
        this.ageDobService = ageDobService;
        this.timeProvider = timeProvider;
        this.logger = logger;
    }

    public async Task<IReadOnlyList<PatientRequest>> GetOrdersBySampleAsync(string sampleNumber, CancellationToken cancellationToken = default)
    {
        logger.LogInformation("Winglo process start: GetOrdersBySample. MacID={MacID}, SampleNumber={SampleNumber}.", options.DeviceId, sampleNumber);
        var rows = await orderRepository.GetOrdersBySampleAsync(options.DeviceId, sampleNumber, cancellationToken);
        if (rows.Count == 0)
        {
            logger.LogWarning("Winglo query found no orders for MacID={MacID}, SampleNumber={SampleNumber}.", options.DeviceId, sampleNumber);
            return [];
        }

        var response = await BuildPatientRequestsAsync(rows, cancellationToken);
        if (options.MarkOrderPickedOnQueryResponse)
        {
            await MarkServedRowsAsync(rows, pickedValue: "1", cancellationToken);
        }

        logger.LogInformation("Winglo process complete: GetOrdersBySample. SampleNumber={SampleNumber}, RowCount={RowCount}, PatientCount={PatientCount}.", sampleNumber, rows.Count, response.Count);
        return response;
    }

    public async Task<IReadOnlyList<PatientRequest>> GetPendingOrdersAsync(CancellationToken cancellationToken = default)
    {
        logger.LogInformation("Winglo process start: GetPendingOrders. MacID={MacID}.", options.DeviceId);
        var rows = await orderRepository.GetPendingOrdersAsync(options.DeviceId, cancellationToken);
        var response = await BuildPatientRequestsAsync(rows, cancellationToken);
        await MarkServedRowsAsync(rows, pickedValue: "1", cancellationToken);
        logger.LogInformation("Winglo process complete: GetPendingOrders. RowCount={RowCount}, PatientCount={PatientCount}.", rows.Count, response.Count);
        return response;
    }

    public async Task ResetOrdersPendingAsync(IReadOnlyList<PatientRequest> patientRequests, CancellationToken cancellationToken = default)
    {
        logger.LogInformation("Winglo process start: ResetOrdersPending. PatientCount={PatientCount}.", patientRequests.Count);
        var resetCount = 0;
        foreach (var patient in patientRequests)
        {
            foreach (var order in patient.Orders)
            {
                var assayCode = FieldLength.NormalizeAssay(order.UniversalTestID);
                if (string.IsNullOrWhiteSpace(order.SpecimenID) || string.IsNullOrWhiteSpace(assayCode))
                {
                    logger.LogWarning("Skipping Winglo pending reset for incomplete order. SpecimenID={SpecimenID}, AssayCode={AssayCode}.", order.SpecimenID, assayCode);
                    continue;
                }

                await orderRepository.MarkOrderPickedAsync(options.DeviceId, order.SpecimenID, assayCode, "0", cancellationToken);
                resetCount++;
            }
        }

        logger.LogInformation("Winglo process complete: ResetOrdersPending. UpdatedOrderCount={UpdatedOrderCount}.", resetCount);
    }

    public async Task SaveResultsAsync(IReadOnlyList<Patient> patients, CancellationToken cancellationToken = default)
    {
        logger.LogInformation("Winglo process start: SaveResults. PatientCount={PatientCount}.", patients.Count);
        var attempted = 0;
        foreach (var patient in patients)
        {
            var payloadVisitId = patient.PracticePatientID;
            foreach (var order in patient.Orders)
            {
                var sampleNumber = order.SpecimenID;
                var orderInstrumentHint = FirstNonEmpty(order.InstrSectionID, order.InstrSpecID);
                foreach (var result in order.Results)
                {
                    if (string.IsNullOrWhiteSpace(sampleNumber))
                    {
                        logger.LogWarning("Skipping result without sample number. Raw assay={UniversalTestID}.", result.UniversalTestID);
                        continue;
                    }

                    var instrument = ResolveInstrumentContext(result.InstrumentID, orderInstrumentHint);
                    attempted++;
                    await SaveResultAsync(sampleNumber, payloadVisitId, instrument, result, cancellationToken);
                }
            }
        }

        logger.LogInformation("Winglo process complete: SaveResults. ResultAttemptCount={ResultAttemptCount}.", attempted);
    }

    private async Task SaveResultAsync(string sampleNumber, string? payloadVisitId, InstrumentContext instrument, Result result, CancellationToken cancellationToken)
    {
        var deviceAssayCode = FieldLength.NormalizeAssay(result.UniversalTestID);
        var mapped = await mappingService.MapResultCodeAsync(instrument.MacId, deviceAssayCode, null, cancellationToken);
        var lisAssayCode = FieldLength.NormalizeAssay(mapped.AssayCode);
        logger.LogInformation(
            "Winglo result mapping. SampleNumber={SampleNumber}, MacID={MacID}, MachineName={MachineName}, DeviceAssayCode={DeviceAssayCode}, LisAssayCode={LisAssayCode}, Mapped={Mapped}.",
            sampleNumber,
            instrument.MacId,
            instrument.MachineName,
            deviceAssayCode,
            lisAssayCode,
            mapped.WasMapped);
        if (string.IsNullOrWhiteSpace(lisAssayCode))
        {
            logger.LogWarning("Skipping result without assay code for MacID={MacID}, SampleNumber={SampleNumber}.", instrument.MacId, sampleNumber);
            return;
        }

        var orderContext = await resultRepository.FindOrderContextAsync(instrument.MacId, sampleNumber, lisAssayCode, cancellationToken);
        if (orderContext is null && !string.Equals(instrument.MacId, options.DeviceId, StringComparison.OrdinalIgnoreCase))
        {
            orderContext = await resultRepository.FindOrderContextAsync(options.DeviceId, sampleNumber, lisAssayCode, cancellationToken);
            if (orderContext is not null)
            {
                logger.LogInformation(
                    "Winglo order context fallback matched using configured MacID. IncomingMacID={IncomingMacID}, ConfigMacID={ConfigMacID}, SampleNumber={SampleNumber}, AssayCode={AssayCode}.",
                    instrument.MacId,
                    options.DeviceId,
                    sampleNumber,
                    lisAssayCode);
            }
        }

        if (orderContext is null)
        {
            orderContext = await resultRepository.FindOrderContextBySampleAsync(instrument.MacId, sampleNumber, cancellationToken);
        }

        if (orderContext is null && !string.Equals(instrument.MacId, options.DeviceId, StringComparison.OrdinalIgnoreCase))
        {
            orderContext = await resultRepository.FindOrderContextBySampleAsync(options.DeviceId, sampleNumber, cancellationToken);
        }

        if (orderContext is null)
        {
            orderContext = await resultRepository.FindOrderContextBySampleAnyMacAsync(sampleNumber, cancellationToken);
        }
        var now = FormatTimestamp(timeProvider.GetLocalNow().DateTime);
        var completed = ConvertAstmTimestamp(result.TestEnd) ?? ConvertAstmTimestamp(result.TestStart) ?? now;
        string? errorCode = null;
        string? comment = null;

        if (orderContext is null)
        {
            var fullComment = $"No matching order found for MacID={instrument.MacId}, Samplenumber={sampleNumber}, AssayCode={lisAssayCode}";
            errorCode = options.OrderNotFoundErrorCode;
            comment = fullComment;
            logger.LogWarning("{Comment}", fullComment);
        }

        var record = new ResultRecord
        {
            MachineName = instrument.MachineName,
            MacID = instrument.MacId,
            VisitID = FirstNonEmpty(orderContext?.VisitID, payloadVisitId),
            Samplenumber = sampleNumber,
            AssayCode = lisAssayCode,
            Result = result.ResultValue,
            Unit = result.Unit,
            RRange = result.RefRange,
            ResultType = result.ResStatus,
            ResultFlag = result.Abnormal,
            ResultCompletedTime = completed,
            InsertTime = now,
            Picked = options.MarkResultPickedOnInsert,
            IsProcessed = options.ResultProcessedValueOnInsertOrUpdate,
            ErrorCode = errorCode,
            Comment = comment
        };

        await resultRepository.UpsertResultAsync(record, cancellationToken);
        logger.LogInformation("Winglo result persisted. SampleNumber={SampleNumber}, AssayCode={AssayCode}, VisitID={VisitID}, ErrorCode={ErrorCode}.", sampleNumber, lisAssayCode, record.VisitID, record.ErrorCode);
    }

    private async Task<IReadOnlyList<PatientRequest>> BuildPatientRequestsAsync(IReadOnlyList<PatientOrder> rows, CancellationToken cancellationToken)
    {
        var result = new List<PatientRequest>();
        foreach (var sampleGroup in rows.GroupBy(r => new { r.MacID, r.Samplenumber }))
        {
            var first = sampleGroup.First();
            var patient = CreatePatientRequest(first, result.Count + 1);
            var orderSequence = 1;
            foreach (var row in sampleGroup)
            {
                var mapped = await mappingService.MapOrderCodeAsync(options.DeviceId, row.AssayCode, row.SpecimenName, cancellationToken);
                logger.LogInformation("Winglo order mapping. SampleNumber={SampleNumber}, SourceAssayCode={SourceAssayCode}, MappedAssayCode={MappedAssayCode}, Mapped={Mapped}.", row.Samplenumber, row.AssayCode, mapped.AssayCode, mapped.WasMapped);
                patient.Orders.Add(CreateOrderRequest(patient, row, mapped, orderSequence++));
            }

            result.Add(patient);
        }

        return result;
    }

    private PatientRequest CreatePatientRequest(PatientOrder row, int sequence)
    {
        var patient = new PatientRequest();
        foreach (var field in PatientFields)
        {
            patient.Elements[field] = "";
        }

        var localDate = timeProvider.GetLocalNow().DateTime.Date;
        patient.Elements["Sequence#"] = sequence.ToString(System.Globalization.CultureInfo.InvariantCulture);
        patient.PracticePatientID = row.VisitID;
        patient.PatientName = row.PatientName;
        patient.DOB = options.DeriveDobFromAge ? ageDobService.DeriveDobForAstm(row.Age, localDate) : null;
        patient.Sex = row.Sex;
        patient.AttendingPhysicianID = row.PhysicianName;
        patient.Location = row.ClientName;
        patient.Diagnosis = row.Remarks;

        if (options.DeriveDobFromAge && !string.IsNullOrWhiteSpace(row.Age) && string.IsNullOrWhiteSpace(patient.DOB))
        {
            logger.LogWarning("Could not derive ASTM DOB from Winglo age value {Age} for VisitID={VisitID}, SampleNumber={SampleNumber}.", row.Age, row.VisitID, row.Samplenumber);
        }

        return patient;
    }

    private static OrderRequest CreateOrderRequest(PatientRequest patient, PatientOrder row, MappedCode mapped, int sequence)
    {
        var order = new OrderRequest(patient);
        order.Elements["Sequence#"] = sequence.ToString(System.Globalization.CultureInfo.InvariantCulture);
        order.SpecimenID = row.Samplenumber;
        order.UniversalTestID = $"^^^{mapped.AssayCode}";
        order.Priority = string.IsNullOrWhiteSpace(row.Flag) ? "R" : row.Flag;
        order.ActionCode = "N";
        order.ReportType = "O";
        order.SpecimenDescriptor = mapped.SpecimenName;
        order.OrderingPhysician = row.PhysicianName;
        order.RelevantClinicInfo = row.Remarks;
        return order;
    }

    private async Task MarkServedRowsAsync(IReadOnlyList<PatientOrder> rows, string pickedValue, CancellationToken cancellationToken)
    {
        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.Samplenumber) || string.IsNullOrWhiteSpace(row.AssayCode))
            {
                logger.LogWarning("Skipping picked update for incomplete Winglo order row UID={UID}. SampleNumber={SampleNumber}, AssayCode={AssayCode}.", row.UID, row.Samplenumber, row.AssayCode);
                continue;
            }

            await orderRepository.MarkOrderPickedAsync(options.DeviceId, row.Samplenumber, row.AssayCode, pickedValue, cancellationToken);
        }
    }

    private string FormatTimestamp(DateTime value)
    {
        return value.ToString(options.TimestampFormat, System.Globalization.CultureInfo.InvariantCulture);
    }

    private string? ConvertAstmTimestamp(string? astmTimestamp)
    {
        if (string.IsNullOrWhiteSpace(astmTimestamp))
        {
            return null;
        }

        var value = astmTimestamp.Trim();
        var formats = new[] { "yyyyMMddHHmmss", "yyyyMMddHHmm", "yyyyMMdd" };
        if (!DateTime.TryParseExact(value, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed))
        {
            logger.LogWarning("Could not parse ASTM timestamp {AstmTimestamp}.", astmTimestamp);
            return null;
        }

        return FormatTimestamp(parsed);
    }

    private InstrumentContext ResolveInstrumentContext(string? resultInstrumentId, string? orderInstrumentHint)
    {
        var raw = FirstNonEmpty(resultInstrumentId, orderInstrumentHint);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new InstrumentContext(
                FirstNonEmpty(options.MachineName, options.DeviceId) ?? "UnknownMachine",
                FirstNonEmpty(options.DeviceId, "UNKNOWN_MAC") ?? "UNKNOWN_MAC");
        }

        var parts = raw.Split('^', StringSplitOptions.TrimEntries);
        if (parts.Length >= 2 && !string.IsNullOrWhiteSpace(parts[0]) && !string.IsNullOrWhiteSpace(parts[1]))
        {
            return new InstrumentContext(parts[0], parts[1]);
        }

        return new InstrumentContext(
            FirstNonEmpty(options.MachineName, options.DeviceId) ?? "UnknownMachine",
            FirstNonEmpty(parts[0], options.DeviceId, "UNKNOWN_MAC") ?? "UNKNOWN_MAC");
    }

    private static string? FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }

    private readonly record struct InstrumentContext(string MachineName, string MacId);
}
