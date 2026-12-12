using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Data.Configurations;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Features.OwnerAccounts;

/// <summary>
/// A supplier named as a lessor (by an older app, or an equipment request made before owners existed) becomes an
/// equipment owner once: found by <see cref="EquipmentOwner.LegacySupplierId"/>, else an owner of the same name with no
/// supplier yet is linked, else a new owner is made from the supplier's name. The supplier itself is never changed.
/// </summary>
internal static class OwnerMapping
{
    public static async Task<int> ForSupplierAsync(FleetDbContext db, SupplierRef supplier, DateTime now, int userId, CancellationToken cancellationToken)
    {
        var linked = await db.EquipmentOwners.Where(owner => owner.LegacySupplierId == supplier.Id).Select(owner => (int?)owner.Id).FirstOrDefaultAsync(cancellationToken);
        if (linked is { } id)
        {
            return id;
        }

        var name = Shorten(string.IsNullOrWhiteSpace(supplier.NameAr) ? supplier.NameEn : supplier.NameAr);
        var same = await db.EquipmentOwners.SingleOrDefaultAsync(owner => owner.Name == name, cancellationToken);
        if (same is { LegacySupplierId: null })
        {
            same.LegacySupplierId = supplier.Id;
            await db.SaveChangesAsync(cancellationToken);
            return same.Id;
        }

        var owner = new EquipmentOwner
        {
            Name = same is null ? name : Shorten($"{name} ({supplier.Id})"),
            Notes = "Made from the supplier named as lessor.",
            IsActive = true,
            LegacySupplierId = supplier.Id,
            CreatedAt = now,
            CreatedBy = userId,
        };
        db.EquipmentOwners.Add(owner);
        await db.SaveChangesAsync(cancellationToken);
        return owner.Id;
    }

    private static string Shorten(string name) =>
        name.Trim().Length <= EquipmentOwnerConfiguration.NameMaxLength ? name.Trim() : name.Trim()[..EquipmentOwnerConfiguration.NameMaxLength];
}
