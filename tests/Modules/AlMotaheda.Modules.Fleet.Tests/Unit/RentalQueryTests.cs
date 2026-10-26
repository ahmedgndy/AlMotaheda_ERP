using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Features.Costs;
using AlMotaheda.Modules.Fleet.Features.Rentals;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Tests.Unit;

/// <summary>The rental agreement queries translate to SQL Server SQL and always stay inside one project.</summary>
public sealed class RentalQueryTests
{
    private static FleetDbContext CreateContext() => new FleetDbContextDesignTimeFactory().CreateDbContext([]);

    [Fact]
    public void A_projects_agreements_are_read_with_their_changes_in_sql()
    {
        using var db = CreateContext();

        var sql = RentalAgreementQueries.OfProject(db, 3, includeReturned: false).ToQueryString();

        Assert.Contains("[fleet].[EquipmentRentalAgreement]", sql);
        Assert.Contains("[fleet].[EquipmentRentalChange]", sql);
        Assert.Contains("[ProjectId] = @", sql);
        Assert.Contains("[Status] = 'Active'", sql);
    }

    [Fact]
    public void The_newest_agreement_of_each_stay_is_chosen_in_sql()
    {
        using var db = CreateContext();

        var sql = RentalAgreementQueries.NewestOfStays(db, 3, [4, 5]).ToQueryString();

        Assert.Contains("NOT EXISTS", sql);
        Assert.Contains("[ProjectId] = @", sql);
    }

    [Fact]
    public void Rental_invoices_are_the_costs_that_name_the_agreement_with_their_corrections()
    {
        using var db = CreateContext();

        var sql = RentalAgreementQueries.Invoices(db, 3, [7]).ToQueryString();

        Assert.Contains("[fleet].[EquipmentCost]", sql);
        Assert.Contains("[RentalAgreementId]", sql);
        Assert.Contains("[fleet].[EquipmentCostAdjustment]", sql);
        Assert.Contains("[ProjectId] = @", sql);
    }

    [Fact]
    public void The_agreement_covering_a_date_is_found_in_sql()
    {
        using var db = CreateContext();

        var sql = RentalAgreementQueries.Covering(db, 3, 9, new DateOnly(2026, 1, 2)).ToQueryString();

        Assert.Contains("[StartDate] <= @", sql);
        Assert.Contains("[ActualReturnDate] IS NULL", sql);
    }

    [Fact]
    public void A_cost_row_carries_its_agreement_number_in_one_query()
    {
        using var db = CreateContext();

        var sql = EquipmentCostQueries.One(db, 3, 11).ToQueryString();

        Assert.Contains("[fleet].[EquipmentRentalAgreement]", sql);
        Assert.Contains("[PriceExceptionId]", sql);
    }
}
