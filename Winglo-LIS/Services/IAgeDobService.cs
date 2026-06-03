namespace WingloLIS.Services;

public interface IAgeDobService
{
    string? DeriveDobForAstm(string? age, DateTime currentDate);
}
