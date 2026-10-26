using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Projects.Contracts;

namespace AlMotaheda.Modules.Fleet.Features.Costs;

/// <summary>
/// How an equipment price is compared with Price Control (doc 10, doc 16 section 3): per unit, never on totals. Fuel
/// is per litre; a rate is per its basis (a price item per day for a day rate). A lump sum has no unit, so it is never
/// compared. The rate units are the basis names; the price catalog decides whether an item has that unit.
/// </summary>
internal static class EquipmentPricing
{
    /// <summary>The unit a cost's unit price is in, or <c>null</c> when it has none (a lump sum).</summary>
    public static string? UnitOf(EquipmentCostType type, CostBasis? basis) =>
        type == EquipmentCostType.Fuel ? MeasurementUnits.Liter
        : basis is null or CostBasis.Lump ? null
        : basis.Value.ToString();

    /// <summary>The unit of a rental rate.</summary>
    public static string UnitOf(RateBasis basis) => basis.ToString();

    /// <summary>The unit price and quantity of a validated cost, or <c>null</c> for a lump sum.</summary>
    public static (string Unit, decimal UnitPrice, decimal Quantity)? Priced(EquipmentCostFields fields) =>
        UnitOf(fields.Type, fields.Basis) is not { } unit
            ? null
            : fields.Type == EquipmentCostType.Fuel
                ? (unit, fields.PricePerLiter!.Value, fields.Liters!.Value)
                : (unit, fields.Rate!.Value, fields.Quantity!.Value);
}
