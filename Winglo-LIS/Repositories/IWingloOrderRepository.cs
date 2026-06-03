using WingloLIS.Models;

namespace WingloLIS.Repositories;

public interface IWingloOrderRepository
{
    Task<IReadOnlyList<PatientOrder>> GetOrdersBySampleAsync(string macId, string sampleNumber, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PatientOrder>> GetPendingOrdersAsync(string macId, CancellationToken cancellationToken = default);
    Task MarkOrderPickedAsync(string macId, string sampleNumber, string assayCode, string pickedValue, CancellationToken cancellationToken = default);
}
