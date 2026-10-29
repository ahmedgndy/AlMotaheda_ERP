using AlMotaheda.Modules.Projects.Data;
using AlMotaheda.Modules.Projects.Features.Budgets;
using AlMotaheda.Modules.Projects.Features.Custody;
using AlMotaheda.Modules.Projects.Features.Expenses;

namespace AlMotaheda.Modules.Projects.Tests.Unit.Workspace;

/// <summary>Project petty expenses (21-petty-expenses.md): which records are petty, what is deducted, the figures.</summary>
public sealed class PettyExpenseRulesTests
{
    [Fact]
    public void A_petty_expense_is_a_site_expense_paid_from_custody_in_a_petty_category()
    {
        Assert.True(PettyExpenseRules.IsPetty(ExpenseKind.Expense, PaymentChannel.Custody, ExpenseCategory.Meals));
        Assert.True(PettyExpenseRules.IsPetty(ExpenseKind.Expense, PaymentChannel.Custody, ExpenseCategory.Consumables));
        Assert.True(PettyExpenseRules.IsPetty(ExpenseKind.Expense, PaymentChannel.Custody, ExpenseCategory.PettyCash));
        Assert.False(PettyExpenseRules.IsPetty(ExpenseKind.Expense, PaymentChannel.Credit, ExpenseCategory.Consumables));
        Assert.False(PettyExpenseRules.IsPetty(ExpenseKind.Expense, PaymentChannel.Custody, ExpenseCategory.Lab));
        Assert.False(PettyExpenseRules.IsPetty(ExpenseKind.Supply, PaymentChannel.Custody, null));
        Assert.Equal(
            [ExpenseCategory.Meals, ExpenseCategory.DrinkingWater, ExpenseCategory.Hospitality, ExpenseCategory.Consumables, ExpenseCategory.PettyCash],
            PettyExpenseRules.Categories);

        // Consumables stays an ordinary site expense category too: only the petty-only ones carry the petty form rules.
        Assert.False(PettyExpenseRules.IsPettyOnly(ExpenseCategory.Consumables));
        Assert.True(PettyExpenseRules.IsCustodyOnly(ExpenseCategory.DrinkingWater));
        Assert.False(PettyExpenseRules.IsCustodyOnly(ExpenseCategory.PettyCash));
    }

    [Fact]
    public void Only_an_approved_record_is_deducted()
    {
        Assert.Equal(0m, PettyExpenseRules.Deducted(ExpenseStatus.Recorded, 1m));
        Assert.Equal(0m, PettyExpenseRules.Deducted(ExpenseStatus.Returned, 1m));
        Assert.Equal(0m, PettyExpenseRules.Deducted(ExpenseStatus.Rejected, 1m));
        Assert.Equal(1m, PettyExpenseRules.Deducted(ExpenseStatus.Approved, 1m));
    }

    [Fact]
    public void The_figures_keep_pending_apart_from_deducted_and_count_rejected_nowhere()
    {
        var summary = PettyExpenseRules.Summarize(
        [
            (ExpenseStatus.Recorded, 1m), (ExpenseStatus.Returned, 49.5m), (ExpenseStatus.Approved, 120.25m), (ExpenseStatus.Approved, 0.75m),
            (ExpenseStatus.Rejected, 5_000m),
        ]);

        Assert.Equal(new PettySummary(1, 1, 2, 1, 50.5m, 121m), summary);
    }

    [Fact]
    public void The_confirmed_balance_leaves_pending_movements_out()
    {
        var figures = CustodyBalance.Compute(
        [
            Movement(CustodyEntryKind.Funding, 1_000m, pending: false),
            Movement(null, 5_001m, pending: true),
            Movement(null, 1m, pending: false),
        ]);

        Assert.Equal(-4_002m, figures.Balance);
        Assert.Equal(999m, figures.ConfirmedBalance);
    }

    [Fact]
    public void The_new_petty_categories_join_petty_cash_in_the_other_cost_group()
    {
        Assert.Equal(BudgetComparison.GroupOf(ExpenseKind.Expense, ExpenseCategory.PettyCash), BudgetComparison.GroupOf(ExpenseKind.Expense, ExpenseCategory.Meals));
        Assert.Equal(BudgetComparison.GroupOf(ExpenseKind.Expense, ExpenseCategory.PettyCash), BudgetComparison.GroupOf(ExpenseKind.Expense, ExpenseCategory.DrinkingWater));
        Assert.Equal(BudgetComparison.GroupOf(ExpenseKind.Expense, ExpenseCategory.PettyCash), BudgetComparison.GroupOf(ExpenseKind.Expense, ExpenseCategory.Hospitality));
    }

    private static CustodyMovement Movement(CustodyEntryKind? kind, decimal amount, bool pending) =>
        new(new DateOnly(2026, 1, 10), kind, kind?.ToString() ?? CustodyMovementTypes.Expense, amount, pending, "Test", 1, null, null, "Posted", 1, DateTime.UtcNow);
}
