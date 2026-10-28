using System.Text.Json.Nodes;

namespace AlMotaheda.DemoSeed;

internal sealed partial class Demo
{
    private int _mismatches;

    /// <summary>
    /// Reads every total back from the API and checks it against its source records (transfers, expenses, settlements,
    /// cash payments, sheet lines, claims, invoices). A difference stops the run: totals that don't reconcile are a
    /// defect, never something the seed papers over.
    /// </summary>
    private async Task ReconcileAsync()
    {
        Log.Section("Reconciliation (totals against their source records)");
        var ceo = As(Cast.Ceo);
        var accountant = As(Cast.Accountant);

        var transfers = (await ceo.GetAsync("/api/custody-transfers?pageSize=100")).Items().Where(row => row.Str("status") == "Received").ToList();
        decimal Into(int accountId) => transfers.Where(row => (int?)row["destinationAccountId"] == accountId).Sum(row => (decimal)row["amount"]!);
        decimal OutOf(int accountId) => transfers.Where(row => (int?)row["sourceAccountId"] == accountId).Sum(row => (decimal)row["amount"]!);

        // Treasury: the opening balance less what left the bank by received transfers.
        var bank = (await ceo.GetAsync("/api/treasury")).Items("accounts").Single(account => account.Str("account") == "Bank");
        var bankOut = transfers.Where(row => row.Str("sourceTreasuryAccount") == "Bank").Sum(row => (decimal)row["amount"]!);
        Check("treasury Bank balance = opening − transfers out", (decimal)bank["balance"]!, (decimal)bank["openingBalance"]! + (decimal)bank["moneyIn"]! - (decimal)bank["moneyOut"]! - bankOut);

        var accounts = (await ceo.GetAsync("/api/custody-accounts?pageSize=100")).Items().ToList();
        var accountantAccount = accounts.Single(row => row.Str("kind") == "Accountant" && (int?)row["holderUserId"] == UserId(Cast.Accountant));
        Check("Accountant custody = transfers in − transfers out", (decimal)accountantAccount["posted"]!, Into(accountantAccount.Id()) - OutOf(accountantAccount.Id()));

        // Engineers' project custody: received from transfers; spent = confirmed settlements + confirmed subcontract cash + approved custody expenses.
        foreach (var (engineer, project) in new[] { (Cast.Engineer, Sites.NileTower), (Cast.Engineer2, Sites.ShoroukSchools) })
        {
            var account = accounts.Single(row => row.Str("kind") == "EngineerProject" && (int?)row["holderUserId"] == UserId(engineer) && (int?)row["referenceId"] == ProjectId(project));
            // Read through the Executive: since decision P5 an engineer's own overview has no custody figures.
            var custody = (await ceo.GetAsync($"/api/projects/{ProjectId(project)}/custody")).Items().Single(row => (int?)row["holderUserId"] == UserId(engineer));
            var projectPath = $"/api/projects/{ProjectId(project)}";
            var settlements = (await accountant.GetAsync($"{projectPath}/labor/settlements")).Items().Where(row => row.Str("status") == "Confirmed").Sum(row => (decimal)row["amount"]!);
            var subCash = (await accountant.GetAsync($"{projectPath}/subcontract-cash-payments")).Items().Where(row => row.Str("status") == "Confirmed").Sum(row => (decimal)row["amount"]!);
            var expenses = (await accountant.GetAsync($"{projectPath}/expenses?pageSize=100")).Items().Where(row => row.Str("channel") == "Custody").ToList();
            Check($"{project.Code} custody received = transfers in", (decimal)custody["received"]!, Into(account.Id()));
            Check($"{project.Code} custody spent = settlements + subcontract cash + custody expenses", (decimal)custody["spentApproved"]!,
                settlements + subCash + expenses.Where(row => row.Str("status") == "Approved").Sum(row => (decimal)row["adjustedAmount"]!));
            // Waiting = neither approved nor rejected: a returned expense's cash is spent too, only its receipt is being fixed.
            Check($"{project.Code} custody pending = custody expenses waiting or returned", (decimal)custody["spentPending"]!,
                expenses.Where(row => row.Str("status") is not ("Approved" or "Rejected")).Sum(row => (decimal)row["adjustedAmount"]!));
            // The workspace balance is what the engineer may still spend: pending custody expenses are held back from it
            // (adjustments are inside the balance; the next check ties it to Finance's ledger).
            Check($"{project.Code} Finance's custody account (posted, pending apart) = workspace balance + pending", (decimal)account["posted"]!, (decimal)custody["balance"]! + (decimal)custody["spentPending"]!);
            Check($"{project.Code} Finance's pending = workspace pending", (decimal)account["pending"]!, (decimal)custody["spentPending"]!);

            // Labor: what the payable view calls approved is the sum of the approved sheets' lines; paid = the settlements.
            var sheets = (await accountant.GetAsync($"{projectPath}/labor/sheets?from={Iso(today.AddDays(-7))}&to={Iso(today)}&pageSize=50")).Items()
                .Where(row => row.Str("status") == "Approved").ToList();
            decimal approvedLines = 0;
            foreach (var sheet in sheets)
            {
                approvedLines += (decimal)(await accountant.GetAsync($"{projectPath}/labor/sheets/{sheet.Id()}"))["totals"]!["netAmount"]!;
            }

            var payable = (await accountant.GetAsync($"{projectPath}/labor/payable?from={Iso(today.AddDays(-7))}&to={Iso(today)}")).Items().ToList();
            Check($"{project.Code} labor approved = approved sheet lines ({sheets.Count} sheets)", payable.Sum(row => (decimal)row["approved"]!), approvedLines);
            Check($"{project.Code} labor paid + held + outstanding = approved", payable.Sum(row => (decimal)row["paid"]! + (decimal)row["held"]! + (decimal)row["outstanding"]!), approvedLines);
            if (project == Sites.NileTower)
            {
                Check($"{project.Code} labor paid = confirmed weekly settlements", payable.Sum(row => (decimal)row["paid"]!), settlements);
            }
        }

        // Each vehicle's operating custody: funded by transfers, spent by approved claims.
        foreach (var spec in five ? new[] { PersonaPickup, FiveTruck } : [PersonaPickup])
        {
            var vehicle = (await ceo.GetAsync($"/api/vehicles/{VehicleId(spec)}/custody"))["figures"]!;
            var vehicleAccount = accounts.Single(row => row.Str("kind") == "Vehicle" && (int?)row["referenceId"] == VehicleId(spec));
            var claims = (await accountant.GetAsync($"/api/vehicle-expenses?vehicleId={VehicleId(spec)}&pageSize=100")).Items()
                .Where(row => row.Str("status") == "Approved").Sum(row => (decimal)row["amount"]!);
            Check($"{spec.AssetNo} custody funded = transfers in", (decimal)vehicle["funded"]!, Into(vehicleAccount.Id()));
            Check($"{spec.AssetNo} custody spent = approved claims", (decimal)vehicle["spentPosted"]!, claims);
            Check($"{spec.AssetNo} custody balance = funded − spent", (decimal)vehicle["posted"]!, (decimal)vehicle["funded"]! - claims);
        }

        // Office petty cash: funded by transfers, spent by approved office expenses (none in the five-account set).
        if (_officeCustodyId != 0)
        {
            var office = (await accountant.GetAsync("/api/office/custodies")).Items().Single(row => row.Id() == _officeCustodyId);
            var officeAccount = accounts.Single(row => row.Str("kind") == "Office" && (int?)row["referenceId"] == _officeCustodyId);
            var officeExpenses = (await accountant.GetAsync($"/api/office/expenses?custodyId={_officeCustodyId}&pageSize=100")).Items().ToList();
            Check("office cash = transfers in − approved expenses", (decimal)office["balance"]!["recorded"]!,
                Into(officeAccount.Id()) - officeExpenses.Where(row => row.Str("status") == "Approved").Sum(row => (decimal)row["amount"]!));
            Check("office pending = expenses waiting", (decimal)office["balance"]!["pendingExpenses"]!,
                officeExpenses.Where(row => row.Str("status") == "Submitted").Sum(row => (decimal)row["amount"]!));
        }

        // The excavator's rental: commitment = original + approved changes; recognized = approved invoices.
        var rental = await ceo.GetAsync($"/api/projects/{ProjectId(Sites.NileTower)}/equipment-rentals/{_equipmentRentalId}");
        var figures = rental["summary"]!["figures"]!;
        Check("rental commitment = original + approved extensions + approved charges", (decimal)figures["commitment"]!,
            (decimal)figures["originalAmount"]! + (decimal)figures["approvedExtensions"]! + (decimal)figures["approvedCharges"]!);
        Check("rental recognized = approved invoices", (decimal)figures["recognized"]!,
            (rental["invoices"] as JsonArray ?? []).Where(row => row is not null && row!.Str("status") == "Approved").Sum(row => (decimal)row!["amount"]!));

        if (_mismatches > 0)
        {
            throw new ApiError(System.Net.HttpStatusCode.Conflict, "not_reconciled", $"{_mismatches} total(s) do not reconcile with their source records (see MISMATCH above).", "reconciliation");
        }

        Log.Info("  every total reconciles with its source records.");
    }

    private void Check(string what, decimal actual, decimal expected)
    {
        if (actual == expected)
        {
            Log.Info($"  ok        {what}: {actual:N2}");
        }
        else
        {
            _mismatches++;
            Log.Info($"  MISMATCH  {what}: API {actual:N2}, source records {expected:N2}");
        }
    }
}
