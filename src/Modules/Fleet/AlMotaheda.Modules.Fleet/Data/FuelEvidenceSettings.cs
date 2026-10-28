namespace AlMotaheda.Modules.Fleet.Data;

/// <summary>
/// Which photos a driver must take before a fuel claim can be sent (issue 7): one row, changed only by the Executive
/// (audited). All three are required until the Executive says otherwise, which is the rule fuel claims had before.
/// Each claim keeps the requirements it was sent under (<see cref="VehicleExpense.ReceiptRequired"/> and its two
/// siblings), so a later change never makes an earlier claim incomplete.
/// </summary>
internal sealed class FuelEvidenceSettings
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;

    /// <summary>The receipt from the station (purpose Receipt or Invoice).</summary>
    public bool ReceiptRequired { get; set; } = true;

    /// <summary>The pump display close up, showing the figures (purpose PumpDisplay).</summary>
    public bool PumpDisplayRequired { get; set; } = true;

    /// <summary>The vehicle beside the pump (purpose VehicleAtPump).</summary>
    public bool VehicleAtPumpRequired { get; set; } = true;

    public DateTime? UpdatedAt { get; set; }
    public int? UpdatedBy { get; set; }

    public byte[] RowVersion { get; set; } = [];
}
