using UniversaLIS.Models;

namespace WingloLIS.Services;

public interface IWingloIntegrationService
{
    Task<IReadOnlyList<PatientRequest>> GetOrdersBySampleAsync(string sampleNumber, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PatientRequest>> GetPendingOrdersAsync(CancellationToken cancellationToken = default);
    Task ResetOrdersPendingAsync(IReadOnlyList<PatientRequest> patientRequests, CancellationToken cancellationToken = default);
    Task SaveResultsAsync(IReadOnlyList<Patient> patients, CancellationToken cancellationToken = default);
}
