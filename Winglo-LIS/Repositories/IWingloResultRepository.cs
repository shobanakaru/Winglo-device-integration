using WingloLIS.Models;

namespace WingloLIS.Repositories;

public interface IWingloResultRepository
{
    Task<PatientOrder?> FindOrderContextAsync(string macId, string sampleNumber, string assayCode, CancellationToken cancellationToken = default);
    Task UpsertResultAsync(ResultRecord result, CancellationToken cancellationToken = default);
}
