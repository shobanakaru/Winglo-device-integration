namespace WingloLIS.Models;

public sealed class PatientOrder
{
    public int UID { get; init; }
    public string? MacID { get; init; }
    public string? VisitID { get; init; }
    public string? Samplenumber { get; init; }
    public string? PatientName { get; init; }
    public string? Age { get; init; }
    public string? Sex { get; init; }
    public string? AssayCode { get; init; }
    public string? SpecimenName { get; init; }
    public string? Flag { get; init; }
    public string? InsertAt { get; init; }
    public string? Picked { get; init; }
    public string? PhysicianName { get; init; }
    public string? ClientName { get; init; }
    public string? Remarks { get; init; }
}
