using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Office.Data;
using Microsoft.EntityFrameworkCore;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;
using static AlMotaheda.Modules.Office.Tests.Database.OfficeApi;

namespace AlMotaheda.Modules.Office.Tests.Database;

/// <summary>
/// The Office Manager's expenses against the central Price Control and the finance review: a price above its range is
/// held (or, under policy Block, rejected) but always kept and never deducted, whatever the company policy; a missing
/// price rule is never a pass; an expense is deducted once, only after the approvals and the posting.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class OfficeExpenseControlTests(SqlServerFixture database)
{
    [DatabaseFact]
    public async Task Internet_above_its_central_limit_is_held_kept_and_never_deducted_and_the_office_manager_cannot_clear_it()
    {
        await using var api = await StartAsync(database);
        var cast = await api.CastAsync();
        await api.FundAsync(cast, 5_000m);
        var internet = await InternetItemAsync(api, cast, maxPrice: 900m);

        // EGP 1,000 against a limit of 900 per month: kept with its receipt, held for the Executive's decision, not deducted.
        var dear = await api.CreatedAsync(cast.Custodian, "/api/office/expenses",
            ExpenseBody(cast, 1m, 1_000m, [await api.PhotoAsync(cast.Custodian)], category: "Internet", unit: "Month", priceItemId: internet));
        var price = dear.GetProperty("price");
        Assert.Equal(("AboveRange", 900m, 100m, "Pending"), (price.GetProperty("result").GetString(), price.Money("maxPrice"), price.Money("variancePerUnit"),
            price.GetProperty("exceptionStatus").GetString()));
        Assert.Equal(("Submitted", "PendingReview", 2, true), (dear.Status(), dear.GetProperty("stage").GetString(), dear.GetProperty("requiredApprovals").GetInt32(),
            dear.GetProperty("waitingForPrice").GetBoolean()));
        Assert.Single(dear.GetProperty("attachments").EnumerateArray());

        // The Office Manager can't decide the price case, change the reference price, or approve their own expense.
        var caseId = price.GetProperty("exceptionId").GetInt32();
        var ownCase = await api.SendAsync(HttpMethod.Post, $"/api/price-exceptions/{caseId}/approve", cast.Custodian, new { note = "Mine", rowVersion = "AAAAAAAAAAA=" });
        Assert.Equal(HttpStatusCode.Forbidden, ownCase.StatusCode);
        var newRange = await api.SendAsync(HttpMethod.Post, $"/api/price-items/{internet}/ranges", cast.Custodian,
            new { minPrice = 800m, maxPrice = 1_100m, effectiveFrom = Today });
        Assert.Equal(HttpStatusCode.Forbidden, newRange.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.DecideExpenseAsync(cast.Custodian, dear.Id(), "approve")).StatusCode);

        // Both reviewers approve: approved, but not posted while the price waits. Passing review is not a deduction.
        await api.DecidedExpenseAsync(cast.Accountant, dear.Id(), "approve");
        var approved = await api.DecidedExpenseAsync(cast.Executive, dear.Id(), "approve");
        Assert.Equal(("Approved", "NotPosted", "ApprovedNotPosted"), (approved.Status(), approved.GetProperty("postingStatus").GetString(), approved.GetProperty("stage").GetString()));
        Assert.Equal(5_000m, (await api.BalanceAsync(cast.Custodian, cast.CustodyId)).Money("recorded"));

        // The Executive refuses the price: rejected, kept with its evidence and history, never deducted, the custodian told.
        await api.DecidePriceAsync(cast.Executive, caseId, "reject", "Internet is capped at 900");
        var rejected = await api.GetAsync(cast.Custodian, $"/api/office/expenses/{dear.Id()}");
        Assert.Equal(("Rejected", "NotPosted", "Rejected"), (rejected.Status(), rejected.GetProperty("postingStatus").GetString(), rejected.GetProperty("stage").GetString()));
        Assert.Equal(2, rejected.GetProperty("approvals").GetArrayLength());
        Assert.Single(rejected.GetProperty("attachments").EnumerateArray());
        Assert.NotEmpty(await api.NotificationsAsync(cast.Custodian, "RecordRejected"));
        Assert.Equal((5_000m, 0m), ((await api.BalanceAsync(cast.Custodian, cast.CustodyId)).Money("recorded"),
            (await api.BalanceAsync(cast.Custodian, cast.CustodyId)).Money("pendingExpenses")));
        Assert.Equal(0, await api.OfficeQueryAsync(db => db.LedgerEntries.CountAsync(entry => entry.SourceType == "OfficeExpense" && entry.SourceId == dear.Id())));

        // Two months at 500 is 1,000 in all and within the range: compared per unit, never the total against the unit price.
        var twoMonths = await api.CreatedAsync(cast.Custodian, "/api/office/expenses",
            ExpenseBody(cast, 2m, 500m, [await api.PhotoAsync(cast.Custodian)], category: "Internet", unit: "Month", priceItemId: internet));
        Assert.Equal(("WithinRange", 1_000m, 1), (twoMonths.GetProperty("price").GetProperty("result").GetString(), twoMonths.Money("amount"),
            twoMonths.GetProperty("requiredApprovals").GetInt32()));
    }

    [DatabaseFact]
    public async Task Under_policy_block_an_expense_above_its_range_is_rejected_automatically_and_kept()
    {
        await using var api = await StartWithPolicyAsync(database, "Block");
        var cast = await api.CastAsync();
        await api.FundAsync(cast, 5_000m);
        var internet = await InternetItemAsync(api, cast, maxPrice: 900m);

        var refused = await api.CreatedAsync(cast.Custodian, "/api/office/expenses",
            ExpenseBody(cast, 1m, 1_000m, [await api.PhotoAsync(cast.Custodian)], category: "Internet", unit: "Month", priceItemId: internet));
        Assert.Equal(("Rejected", "NotPosted", "Rejected"), (refused.Status(), refused.GetProperty("postingStatus").GetString(), refused.GetProperty("stage").GetString()));
        Assert.Contains("900.00", refused.GetProperty("decisionNote").GetString());
        Assert.Single(refused.GetProperty("attachments").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, refused.GetProperty("price").GetProperty("exceptionId").ValueKind);
        var balance = await api.BalanceAsync(cast.Custodian, cast.CustodyId);
        Assert.Equal((5_000m, 0m), (balance.Money("recorded"), balance.Money("pendingExpenses")));
        Assert.Equal("invalid_status", await CodeOf(await api.DecideExpenseAsync(cast.Executive, refused.Id(), "approve")));
    }

    [DatabaseFact]
    public async Task Under_policy_warn_an_office_expense_above_its_range_still_waits_for_the_executive()
    {
        await using var api = await StartWithPolicyAsync(database, "Warn");
        var cast = await api.CastAsync();
        await api.FundAsync(cast, 5_000m);
        var internet = await InternetItemAsync(api, cast, maxPrice: 900m);

        var dear = await api.CreatedAsync(cast.Custodian, "/api/office/expenses",
            ExpenseBody(cast, 1m, 1_000m, [await api.PhotoAsync(cast.Custodian)], category: "Internet", unit: "Month", priceItemId: internet));
        Assert.Equal("Pending", dear.GetProperty("price").GetProperty("exceptionStatus").GetString());
        await api.DecidedExpenseAsync(cast.Accountant, dear.Id(), "approve");
        var approved = await api.DecidedExpenseAsync(cast.Executive, dear.Id(), "approve");
        Assert.Equal(("Approved", "NotPosted"), (approved.Status(), approved.GetProperty("postingStatus").GetString()));
        Assert.Equal(5_000m, (await api.BalanceAsync(cast.Custodian, cast.CustodyId)).Money("recorded"));
    }

    [DatabaseFact]
    public async Task A_missing_price_rule_is_never_a_pass_and_an_expense_is_deducted_exactly_once_after_its_approvals()
    {
        await using var api = await StartAsync(database);
        var cast = await api.CastAsync();
        await api.FundAsync(cast, 2_000m);

        // No central item for the tea: no reference, so the Executive must review it; the Accountant alone posts nothing.
        var tea = await api.CreatedAsync(cast.Custodian, "/api/office/expenses",
            ExpenseBody(cast, 4m, 50m, [await api.PhotoAsync(cast.Custodian)], category: "Refreshments", withoutPriceItem: true));
        Assert.Equal(("NoReference", 2), (tea.GetProperty("price").GetProperty("result").GetString(), tea.GetProperty("requiredApprovals").GetInt32()));
        Assert.Contains("NoReference", tea.Strings("reviewReasons"));
        Assert.Equal("PendingReview", tea.GetProperty("stage").GetString());

        var partly = await api.DecidedExpenseAsync(cast.Accountant, tea.Id(), "approve");
        Assert.Equal(("PartlyApproved", "PendingReview"), (partly.Status(), partly.GetProperty("stage").GetString()));
        Assert.Equal("executive_required", await CodeOf(await api.DecideExpenseAsync(cast.SecondAccountant, tea.Id(), "approve")));
        var balance = await api.BalanceAsync(cast.Custodian, cast.CustodyId);
        Assert.Equal((2_000m, 200m), (balance.Money("recorded"), balance.Money("pendingExpenses")));

        // The Executive's approval, twice at the same moment: posted once, 200 off the balance once.
        var rowVersion = partly.RowVersion();
        var responses = await Task.WhenAll(
            api.SendAsync(HttpMethod.Post, $"/api/office/expenses/{tea.Id()}/approve", cast.Executive, new { rowVersion }),
            api.SendAsync(HttpMethod.Post, $"/api/office/expenses/{tea.Id()}/approve", cast.Executive, new { rowVersion }));
        Assert.Contains(responses, response => response.StatusCode == HttpStatusCode.OK);
        var posted = await api.GetAsync(cast.Custodian, $"/api/office/expenses/{tea.Id()}");
        Assert.Equal(("Approved", "Posted", "Posted"), (posted.Status(), posted.GetProperty("postingStatus").GetString(), posted.GetProperty("stage").GetString()));
        Assert.Equal(1, await api.OfficeQueryAsync(db => db.LedgerEntries.CountAsync(entry => entry.SourceType == "OfficeExpense" && entry.SourceId == tea.Id())));
        Assert.Equal(1_800m, (await api.BalanceAsync(cast.Custodian, cast.CustodyId)).Money("recorded"));
        Assert.Single(await api.NotificationsAsync(cast.Custodian, "OfficeExpensePosted"));

        // A rejected expense never touches the balance; funding is never an expense in the ledger.
        var rejectedOne = await api.ExpenseAsync(cast, 1m, 300m);
        await api.DecidedExpenseAsync(cast.Accountant, rejectedOne.Id(), "reject", "Not an office cost");
        Assert.Equal(1_800m, (await api.BalanceAsync(cast.Custodian, cast.CustodyId)).Money("recorded"));
        var kinds = await api.OfficeQueryAsync(db => db.LedgerEntries.Where(entry => entry.CustodyId == cast.CustodyId)
            .Select(entry => new { entry.Kind, entry.Amount }).ToListAsync());
        Assert.Equal([(OfficeLedgerKind.Expense, -200m), (OfficeLedgerKind.Funding, 2_000m)],
            kinds.Select(entry => (entry.Kind, entry.Amount)).OrderBy(entry => entry.Amount).ToList());

        // The home lists the custodian's own submissions with their stage.
        var home = await api.GetAsync(cast.Custodian, "/api/office/home");
        var stages = home.GetProperty("recent").EnumerateArray().ToDictionary(row => row.Id(), row => row.GetProperty("stage").GetString());
        Assert.Equal(("Posted", "Rejected"), (stages[tea.Id()], stages[rejectedOne.Id()]));
    }

    private static async Task<int> InternetItemAsync(AccessApi api, OfficeCast cast, decimal maxPrice)
    {
        var item = await api.CreatedAsync(cast.Executive, "/api/price-items", new
        {
            nameAr = $"إنترنت المكتب {Guid.NewGuid():N}"[..20], nameEn = $"Office internet {Guid.NewGuid():N}"[..20], classification = "Internet", unit = "Month",
            minPrice = 100m, referencePrice = maxPrice, maxPrice, effectiveFrom = DateTime.UtcNow.AddDays(-1).ToString("yyyy-MM-dd"),
        });
        return item.GetProperty("item").Id();
    }
}
