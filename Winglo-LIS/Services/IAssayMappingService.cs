namespace WingloLIS.Services;

public interface IAssayMappingService
{
    Task<MappedCode> MapOrderCodeAsync(string macId, string? lisAssayCode, string? lisSpecimenName, CancellationToken cancellationToken = default);
    Task<MappedCode> MapResultCodeAsync(string macId, string? deviceAssayCode, string? deviceSpecimenName, CancellationToken cancellationToken = default);
}

public sealed record MappedCode(string? AssayCode, string? SpecimenName, bool WasMapped);
