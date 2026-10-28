using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AlMotaheda.Modules.Fleet.Data.Configurations;

internal sealed class FuelEvidenceSettingsConfiguration : IEntityTypeConfiguration<FuelEvidenceSettings>
{
    public void Configure(EntityTypeBuilder<FuelEvidenceSettings> builder)
    {
        builder.ToTable(nameof(FuelEvidenceSettings), table => table.HasCheckConstraint("CK_FuelEvidenceSettings_Single", $"[Id] = {FuelEvidenceSettings.SingletonId}"));
        builder.Property(settings => settings.Id).ValueGeneratedNever();
        builder.Property(settings => settings.RowVersion).IsRowVersion();

        // The three photos fuel claims always required (15-fuel-claims.md): nothing changes until the Executive says so.
        builder.HasData(new FuelEvidenceSettings { Id = FuelEvidenceSettings.SingletonId, ReceiptRequired = true, PumpDisplayRequired = true, VehicleAtPumpRequired = true });
    }
}
