using WingloLIS.Models;

namespace WingloLIS.Repositories;

public interface IWingloResultRepository
{
    Task<PatientOrder?> FindOrderContextAsync(string macId, string sampleNumber, string assayCode, CancellationToken cancellationToken = default);
    Task<PatientOrder?> FindOrderContextBySampleAsync(string macId, string sampleNumber, CancellationToken cancellationToken = default);
    Task<PatientOrder?> FindOrderContextBySampleAnyMacAsync(string sampleNumber, CancellationToken cancellationToken = default);
    Task UpsertResultAsync(ResultRecord result, CancellationToken cancellationToken = default);
}
