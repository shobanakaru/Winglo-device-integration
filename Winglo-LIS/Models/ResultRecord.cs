namespace WingloLIS.Models;

public sealed class ResultRecord
{
    public string? MachineName { get; init; }
    public string? MacID { get; init; }
    public string? VisitID { get; init; }
    public string? Samplenumber { get; init; }
    public string? AssayCode { get; init; }
    public string? Result { get; init; }
    public string? Unit { get; init; }
    public string? RRange { get; init; }
    public string? ResultType { get; init; }
    public string? ResultFlag { get; init; }
    public string? ResultCompletedTime { get; init; }
    public string? InsertTime { get; init; }
    public string? Picked { get; init; }
    public string? ErrorCode { get; init; }
    public string? Comment { get; init; }
    public string? IsProcessed { get; init; }
}
