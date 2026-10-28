using System.Text;
using System.Text.Json.Nodes;

namespace AlMotaheda.DemoSeed;

/// <summary>
/// The persona development data set (<c>seed-demo.sh --personas --accounts-file &lt;outside the repo&gt;</c>): an
/// Executive, a Project Manager, Project Engineer 1 on project A (Nile Tower), Project Engineer 2 on project B (Shorouk
/// Schools), an Accountant and an Office Manager (plus Deputy Executive, HR, Purchasing and Driver accounts). Everything goes through the API as the person who would really do it,
/// so every permission, four-eyes and money rule applies; every step finds what an earlier run made (idempotent).
/// The run ends by reading the totals back and checking that they reconcile with their source records.
/// </summary>
internal sealed partial class Demo
{
    private static readonly WorkerSpec[] CrewA =
    [
        new("pa.foreman", "حسين الشافعي", "Hussein El Shafei", "29900000200001", "construction", 900, "nt.slabs"),
        new("pa.mason", "عبد الله رمضان", "Abdallah Ramadan", "29900000200002", "mason", 600, "nt.masonry"),
        new("pa.carpenter", "مصطفى صبري", "Mostafa Sabry", "29900000200003", "carpenter", 600, "nt.columns"),
        new("pa.steel", "منير عادل", "Mounir Adel", "29900000200004", "steel", 650, "nt.columns"),
        new("pa.labor1", "سعد عيد", "Saad Eid", "29900000200005", "general", 400, "nt.slabs"),
        new("pa.labor2", "رجب سامح", "Ragab Sameh", "29900000200006", "general", 400, "nt.foundations"),
    ];

    private static readonly WorkerSpec[] CrewB =
    [
        new("pb.mason", "طه إبراهيم", "Taha Ibrahim", "29900000200011", "mason", 550, "sh.masonry"),
        new("pb.carpenter", "فوزي مجدي", "Fawzy Magdy", "29900000200012", "carpenter", 550, "sh.concrete"),
        new("pb.labor1", "عزت مصطفى", "Ezzat Mostafa", "29900000200013", "general", 350, "sh.masonry"),
        new("pb.labor2", "فاروق هاني", "Farouk Hany", "29900000200014", "general", 350, "sh.concrete"),
    ];

    /// <summary>The pickup: an owned vehicle on project A, driven by Project Engineer 1 (an engineer who drives keeps the engineer role).</summary>
    private static readonly VehicleSpec PersonaPickup = new("pickup", "VH-001", "س ط ر 4821", "بيك أب تويوتا هايلكس", "Toyota Hilux pickup", "Pickup", 2021, "Diesel", 48200, Cast.Engineer, Sites.NileTower);

    private int _equipmentRentalId;

    public async Task RunPersonasAsync()
    {
        await AccountsAsync();
        await AnchorAsync();
        await EmployeesAsync();
        WritePersonaCredentials();
        await PriceListAsync();
        await SuppliersAsync();
        await ProjectsAsync();
        await ItemsAsync();
        await PersonaVehicleAsync();
        await PersonaFinanceAsync();
        await PersonaWorkforceAsync();
        await PersonaPurchasesAsync();
        await PersonaSubcontractsAsync();
        await PersonaEquipmentAsync();
        await PersonaFuelClaimAsync();
        await OfficeAsync();
        await PersonaBudgetAsync();
        await DailyReportsAsync();
        await ReportRequestAsync();
        await DocumentsAsync();
        await PersonaNotificationsAsync();
        await ReconcileAsync();
    }

    /// <summary>
    /// The credentials file outside the repository: the persona table as comments (read back as nothing) and the one
    /// development password, which the next run reads to sign in again.
    /// </summary>
    private void WritePersonaCredentials()
    {
        var text = new StringBuilder();
        text.AppendLine("# AlMotaheda ERP - development test accounts. LOCAL ONLY: never commit, share or use on the production server.");
        text.AppendLine($"# API: {http.BaseAddress} (development database only). Every account below signs in with DEMO_PASSWORD.");
        text.AppendLine("# Persona | role | e-mail | scope");
        foreach (var person in People)
        {
            text.AppendLine($"# {PersonaTitle(person)} | {person.Role} | {person.Email} | {(five ? FiveScope(person) : PersonaScope(person))}");
        }

        if (!five)
        {
            text.AppendLine($"# (set-up only) Bootstrap Executive | executive | {env["Access__Bootstrap__Email"]} | its password is in the API's .local/demo.env");
        }

        text.AppendLine("# Android emulator: flutter run --dart-define-from-file=config/development.json (https://10.0.2.2:<port>).");
        foreach (var (key, value) in accounts)
        {
            text.AppendLine($"{key}='{value}'");
        }

        File.WriteAllText(accountsFile, text.ToString());
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(accountsFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private string PersonaTitle(Person person) => five ? person.Key switch
    {
        "ceo" => "Executive Manager",
        "pm" => "Manager",
        _ => person.JobTitleEn,
    } : person.Key switch
    {
        "ceo" => "Executive",
        "pm" => "Project Manager",
        "engineer" => "Project Engineer 1",
        "engineer2" => "Project Engineer 2",
        "accountant" => "Accountant",
        "office" => "Office Manager",
        "deputy" => "Deputy Executive",
        "hr" => "HR",
        "purchasing" => "Purchasing",
        "driver" => "Driver",
        _ => person.NameEn,
    };

    private static string PersonaScope(Person person) => person.Key switch
    {
        "ceo" => "every project; treasury, price exceptions, contract reviews, budgets",
        "pm" => "manager of projects A and B: approves daily sheets, labor corrections, rentals",
        "engineer" => "project A (NT-2026-01) only; drives the pickup VH-001 (fuel claims)",
        "engineer2" => "project B (SH-2026-02) only",
        "accountant" => "custody transfers, expense and claim reviews, settlements, worker payments",
        "office" => "head office petty cash only",
        "deputy" => "second executive: decides what the Executive requested (four-eyes); no data of its own",
        "hr" => "employees, HR requests, payroll input; no data of its own",
        "purchasing" => "suppliers, quotations, purchase orders; no data of its own",
        "driver" => "staff role: fuel and vehicle claims, HR requests; no vehicle assigned",
        _ => "",
    };

    /// <summary>The pickup on project A with its fuel price item, driven by Project Engineer 1.</summary>
    private async Task PersonaVehicleAsync()
    {
        Log.Section("Vehicle and driver");
        var ceo = As(Cast.Ceo);
        var spec = PersonaPickup;
        var found = (await ceo.GetAsync($"/api/vehicles?search={Uri.EscapeDataString(spec.AssetNo)}&pageSize=10"))
            .Items().FirstOrDefault(row => row.Str("assetNo") == spec.AssetNo);
        if (found is null)
        {
            found = await ceo.PostAsync("/api/vehicles", new
            {
                assetNo = spec.AssetNo,
                nameAr = spec.NameAr,
                nameEn = spec.NameEn,
                plate = spec.Plate,
                type = spec.Type,
                modelYear = spec.ModelYear,
                fuelType = spec.Fuel,
                ownership = "Owned",
                condition = "Good",
                status = "InService",
                odometerKm = spec.OdometerKm,
                fuelPriceItemId = _priceItemIds["diesel"],
                notes = $"{Marker} demo vehicle. Positions come only from the driver's phone; the seed records none.",
            });
            Log.New($"vehicle {spec.AssetNo} {spec.Plate} {spec.NameEn} (diesel price item linked)");
        }
        else
        {
            Log.Kept($"vehicle {spec.AssetNo} {spec.Plate}");
        }

        _vehicleIds[spec.Key] = found.Id();

        var drivers = (await ceo.GetAsync($"/api/vehicles/{found.Id()}/drivers")).Items().ToList();
        if (!drivers.Any(assignment => assignment["endDate"] is null))
        {
            await ceo.PostAsync($"/api/vehicles/{found.Id()}/drivers", new
            {
                driverEmployeeId = EmployeeId(spec.Driver),
                startDate = Iso(today.AddDays(-60)),
                startOdometerKm = spec.OdometerKm,
                notes = $"{Marker} the site engineer drives the project pickup",
            });
            Log.New($"driver {spec.Driver.NameEn} on {spec.AssetNo}");
        }
        else
        {
            Log.Kept($"driver on {spec.AssetNo}");
        }

        var projectPath = $"/api/projects/{ProjectId(Sites.NileTower)}";
        var equipment = (await ceo.GetAsync($"{projectPath}/equipment?pageSize=50")).Items().ToList();
        if (!equipment.Any(row => (int?)row["equipmentId"] == found.Id() && row["endDate"] is null))
        {
            await As(Cast.Manager).PostAsync($"{projectPath}/equipment", new
            {
                equipmentId = found.Id(),
                responsibleUserId = UserId(Cast.Engineer),
                operatorName = Cast.Engineer.NameAr,
                startDate = Iso(today.AddDays(-60)),
                notes = Marker,
            });
            Log.New($"{spec.AssetNo} (owned) on {Sites.NileTower.Code}");
        }
        else
        {
            Log.Kept($"{spec.AssetNo} on {Sites.NileTower.Code}");
        }
    }

    /// <summary>
    /// Treasury → Accountant 200,000 → Engineer 1 (A) 60,000, Engineer 2 (B) 25,000, office petty cash 10,000, pickup
    /// 3,000; plus Engineer 1's top-up request of 5,000 that Finance hasn't decided (requested is not received).
    /// </summary>
    private async Task PersonaFinanceAsync()
    {
        Log.Section("Treasury and custody");
        var ceo = As(Cast.Ceo);
        var treasury = await ceo.GetAsync("/api/treasury");
        var bank = treasury.Items("accounts").Single(account => account.Str("account") == "Bank");
        if (!(bool)bank["openingSet"]!)
        {
            await ceo.PutAsync("/api/treasury/Bank/opening-balance", new
            {
                openingBalance = 1_000_000m,
                openingDate = Iso(today.AddDays(-100)),
                notes = $"{Marker} opening balance of the development company's bank account",
                rowVersion = bank.RowVersion(),
            });
            Log.New("treasury Bank opening balance EGP 1,000,000");
        }
        else
        {
            Log.Kept($"treasury Bank opening balance {(decimal)bank["openingBalance"]!:N0}");
        }

        var accountantAccounts = (await ceo.GetAsync($"/api/custody-accounts?kind=Accountant&holderUserId={UserId(Cast.Accountant)}&status=Active")).Items().ToList();
        if (accountantAccounts.Count == 0)
        {
            var opened = await ceo.PostAsync("/api/custody-accounts", new
            {
                kind = "Accountant",
                holderUserId = UserId(Cast.Accountant),
                nameAr = $"عهدة المحاسبة - {Cast.Accountant.NameAr}",
                nameEn = $"Accounting custody - {Cast.Accountant.NameEn}",
                notes = Marker,
            });
            _accountantAccountId = opened["account"]?["id"] is { } nested ? (int)nested : opened.Id();
            Log.New("custody account of the Accountant");
        }
        else
        {
            _accountantAccountId = accountantAccounts[0].Id();
            Log.Kept($"custody account of the Accountant {accountantAccounts[0].Str("number")}");
        }

        var accountant = As(Cast.Accountant);
        // The office custodian must be an Office Manager (office_admin): the five-account set has none, so no office cash.
        var office = five ? null : (await accountant.GetAsync("/api/office/custodies")).Items()
            .FirstOrDefault(custody => (int?)custody["holder"]?["userId"] == UserId(Cast.OfficeManager) && custody.Str("status") != "Closed");
        if (five)
        {
            Log.Info("  skipped   office custody: its custodian must be an Office Manager (office_admin), not one of the five");
        }
        else if (office is null)
        {
            office = await accountant.PostAsync("/api/office/custodies", new
            {
                nameAr = "عهدة المكتب الرئيسي",
                nameEn = "Head office petty cash",
                holderUserId = UserId(Cast.OfficeManager),
                lowBalanceThreshold = 2000m,
                notes = $"{Marker} office custody",
            });
            Log.New("office custody (Head office petty cash)");
        }
        else
        {
            Log.Kept("office custody (Head office petty cash)");
        }

        _officeCustodyId = office?.Id() ?? 0;

        var bankSource = new { kind = "Treasury", treasuryAccount = "Bank" };
        var accountantSide = new { kind = "Custody", accountId = _accountantAccountId };
        object EngineerSide(Person engineer, ProjectSpec project) =>
            new { kind = "Custody", accountKind = "EngineerProject", holderUserId = UserId(engineer), referenceId = ProjectId(project) };

        await TransferAsync("p-treasury-to-accountant", accountant, bankSource, accountantSide, 200_000m,
            "سلفة عهدة للمحاسبة من البنك", "Cash advance to the accounting custody",
            approver: ceo, disburser: accountant, receiver: accountant, until: "Received");
        await TransferAsync("p-accountant-to-eng1", accountant, accountantSide, EngineerSide(Cast.Engineer, Sites.NileTower), 60_000m,
            "عهدة موقع برج النيل", "Project A site custody",
            approver: ceo, disburser: accountant, receiver: As(Cast.Engineer), until: "Received");
        await TransferAsync("p-accountant-to-eng2", accountant, accountantSide, EngineerSide(Cast.Engineer2, Sites.ShoroukSchools), 25_000m,
            "عهدة موقع الشروق", "Project B site custody",
            approver: ceo, disburser: accountant, receiver: As(Cast.Engineer2), until: "Received");
        if (!five)
        {
            await TransferAsync("p-accountant-to-office", accountant, accountantSide,
                new { kind = "Custody", accountKind = "Office", holderUserId = UserId(Cast.OfficeManager), referenceId = _officeCustodyId }, 10_000m,
                "تغذية عهدة المكتب الرئيسي", "Head office petty cash funding",
                approver: ceo, disburser: accountant, receiver: As(Cast.OfficeManager), until: "Received");
        }
        await TransferAsync("p-accountant-to-pickup", accountant, accountantSide,
            new { kind = "Custody", accountKind = "Vehicle", referenceId = VehicleId(PersonaPickup) }, 3_000m,
            "عهدة تشغيل البيك أب VH-001", "Pickup VH-001 operating custody",
            approver: ceo, disburser: accountant, receiver: ceo, until: "Received");

        await FundingRequestAsync("p-eng1-asks-5000", Cast.Engineer, Sites.NileTower, 5_000m,
            "طلب تعزيز عهدة لشراء مستلزمات موقع", "Top-up for site consumables", decision: null);
    }

    /// <summary>
    /// Crews on A and B, a rate change, daily sheets (recorded by the engineer, approved by the Project Manager), a
    /// correction of approved labor (approved) and one waiting, a full and a partial weekly settlement from Engineer 1's
    /// custody (confirmed by the Accountant), and a partial worker payment through Finance on B.
    /// </summary>
    private async Task PersonaWorkforceAsync()
    {
        Log.Section("Workforce: crews, rates, daily sheets, corrections, settlements, payments");
        var trades = (await As(Cast.Ceo).GetAsync("/api/trades")).Items().ToDictionary(trade => trade.Str("code"), trade => trade.Id());
        await WorkersAsync(Sites.NileTower, Cast.Engineer, CrewA, trades);
        await WorkersAsync(Sites.ShoroukSchools, Cast.Engineer2, CrewB, trades);

        // A rate agreed for one labourer from day -3 on (the history keeps the 400 before it).
        var labourer = _workerIds["pa.labor1"];
        var rates = (await As(Cast.Accountant).GetAsync($"/api/workers/{labourer}/rates")).Items().ToList();
        if (!rates.Any(rate => (decimal?)rate["dailyRate"] == 450m))
        {
            await As(Cast.Accountant).PostAsync($"/api/workers/{labourer}/rates", new
            {
                dailyRate = 450m,
                effectiveFrom = Iso(today.AddDays(-3)),
                projectId = ProjectId(Sites.NileTower),
                reason = $"{Marker} new agreement after the probation week",
            });
            Log.New("rate of Saad Eid on A: 400 -> 450 from day -3");
        }
        else
        {
            Log.Kept("rate of Saad Eid 450");
        }

        foreach (var offset in new[] { -6, -5, -4, -3, -2 })
        {
            await SheetAsync(Sites.NileTower, Cast.Engineer, CrewA, today.AddDays(offset), until: "Approved");
        }

        await SheetAsync(Sites.NileTower, Cast.Engineer, CrewA, today.AddDays(-1), until: "Submitted");
        foreach (var offset in new[] { -6, -5, -4, -3 })
        {
            await SheetAsync(Sites.ShoroukSchools, Cast.Engineer2, CrewB, today.AddDays(offset), until: "Approved");
        }

        await SheetAsync(Sites.ShoroukSchools, Cast.Engineer2, CrewB, today.AddDays(-2), until: "Submitted");

        // Corrections of approved lines: two overtime hours left out on A (approved), half a day on B (waiting).
        await CorrectionAsync(Sites.NileTower, Cast.Engineer, "pa.mason", today.AddDays(-6), new { days = 1m, overtimeHours = 2m, dailyRate = 600m, reason = $"{Marker} two overtime hours on the slab pour were left out" }, approve: true);
        await CorrectionAsync(Sites.ShoroukSchools, Cast.Engineer2, "pb.labor1", today.AddDays(-5), new { days = 0.5m, overtimeHours = 0m, dailyRate = 350m, reason = $"{Marker} left at noon for a family emergency" }, approve: false);

        // Engineer 1 pays week days -6..-4 in full from the custody, then days -3..-2 for three workers only (partial).
        await PersonaSettlementAsync("p-a-week-1", today.AddDays(-6), today.AddDays(-4), workers: null);
        await PersonaSettlementAsync("p-a-week-2-partial", today.AddDays(-3), today.AddDays(-2), workers: ["pa.foreman", "pa.mason", "pa.steel"]);

        // On B a partial payment through Finance (payments Create): 1,000 of what the mason is owed.
        var mason = _workerIds["pb.mason"];
        // Until Finance pays it, a worker payment is a payment request (source WorkerPayment).
        var requests = (await As(Cast.Accountant).GetAsync("/api/payment-requests?pageSize=100")).Items().ToList();
        if (!requests.Any(request => request.Str("sourceType") == "WorkerPayment" && (decimal?)request["amount"] == 1_000m))
        {
            await As(Cast.Accountant).PostAsync($"/api/workers/{mason}/payments", new
            {
                paymentDate = Iso(today.AddDays(-1)),
                amount = 1_000m,
                method = "Cash",
                reference = "DEMO-p-b-mason-partial",
                notes = $"{Marker} part of the mason's days on B",
                idempotencyKey = Key("worker-payment:p-b-mason-partial"),
            });
            Log.New("worker payment 1,000 to Taha Ibrahim (partial; a Finance payment request until it is paid)");
        }
        else
        {
            Log.Kept("worker payment to Taha Ibrahim (partial)");
        }
    }

    /// <summary>A correction of a worker's approved line on a day, asked by the engineer and, optionally, approved by the manager.</summary>
    private async Task CorrectionAsync(ProjectSpec project, Person engineer, string workerKey, DateOnly date, object change, bool approve)
    {
        var projectPath = $"/api/projects/{ProjectId(project)}/labor";
        var all = (await As(engineer).GetAsync($"{projectPath}/corrections?status=all")).Items().ToList();
        var workerId = _workerIds[workerKey];
        var label = $"{project.Code} correction {workerKey} {Iso(date)}";
        var existing = all.FirstOrDefault(row => ((string?)row["reason"] ?? "").Contains(Marker) && ((int?)row["workerId"] ?? (int?)row["worker"]?["id"]) == workerId);
        if (existing is null)
        {
            var sheet = (await As(engineer).GetAsync($"{projectPath}/sheets?from={Iso(date)}&to={Iso(date)}&pageSize=10")).Items().First(row => row.Str("shift") == "Day");
            var details = await As(engineer).GetAsync($"{projectPath}/sheets/{sheet.Id()}");
            var line = (details["lines"] as JsonArray ?? details["sheet"]?["lines"] as JsonArray ?? [])
                .Where(item => item is not null).Select(item => item!)
                .First(item => ((int?)item["workerId"] ?? (int?)item["worker"]?["id"]) == workerId);
            existing = await As(engineer).PostAsync($"{projectPath}/lines/{line.Id()}/corrections", change);
            existing = existing["correction"] ?? existing;
            Log.New($"{label}: {existing.Str("status")}");
        }

        if (approve && existing.Str("status") == "Pending")
        {
            existing = await As(Cast.Manager).PostAsync($"{projectPath}/corrections/{existing.Id()}/approve", new { note = Marker, rowVersion = existing.RowVersion() });
            existing = existing["correction"] ?? existing;
            Log.New($"{label}: approved");
        }
        else
        {
            Log.Kept($"{label}: {existing.Str("status")}");
        }
    }

    /// <summary>A weekly settlement Engineer 1 paid from the custody (all outstanding, or only some workers'), confirmed by the Accountant.</summary>
    private async Task PersonaSettlementAsync(string key, DateOnly from, DateOnly to, string[]? workers)
    {
        var path = $"/api/projects/{ProjectId(Sites.NileTower)}/labor/settlements";
        var existing = (await As(Cast.Engineer).GetAsync(path)).Items().FirstOrDefault(row => row.Str("reference") == $"DEMO-{key}");
        if (existing is null)
        {
            var payable = await As(Cast.Engineer).GetAsync($"/api/projects/{ProjectId(Sites.NileTower)}/labor/payable?from={Iso(from)}&to={Iso(to)}");
            var chosen = workers?.Select(worker => _workerIds[worker]).ToHashSet();
            var lines = payable.Items()
                .Where(row => (decimal)row["outstanding"]! > 0 && (chosen is null || chosen.Contains(row.Id("workerId"))))
                .Select(row => new { workerId = row.Id("workerId"), amount = (decimal)row["outstanding"]! }).ToArray();
            existing = await As(Cast.Engineer).PostAsync(path, new
            {
                periodFrom = Iso(from),
                periodTo = Iso(to),
                paidOn = Iso(to.AddDays(1)),
                paidByUserId = UserId(Cast.Engineer),
                reference = $"DEMO-{key}",
                notes = $"{Marker} wages paid in cash on site",
                idempotencyKey = Key($"settlement:{key}"),
                lines,
            });
            existing = existing["settlement"] ?? existing;
            Log.New($"settlement {key} {lines.Sum(line => line.amount):N2} ({lines.Length} workers): {existing.Str("status")}");
        }

        if (existing.Str("status") == "Pending")
        {
            existing = await As(Cast.Accountant).PostAsync($"{path}/{existing.Id()}/confirm", new { note = $"{Marker} checked against the signed payroll sheet", rowVersion = existing.RowVersion() });
            existing = existing["settlement"] ?? existing;
            Log.New($"settlement {key}: confirmed");
        }
        else
        {
            Log.Kept($"settlement {key} {(decimal?)existing["amount"]:N2}: {existing.Str("status")}");
        }
    }

    /// <summary>
    /// Supplier purchases: on A on credit (reviewed by the Accountant), one above its reference range so the server opens
    /// a price exception for the Executive; on B paid from Engineer 2's custody (one approved, one waiting).
    /// </summary>
    private async Task PersonaPurchasesAsync()
    {
        Log.Section("Supplier purchases and site expenses");
        await ExpenseAsync("p-a-cement", Sites.NileTower, Cast.Engineer, new
        {
            kind = "Supply", expenseDate = Iso(today.AddDays(-20)), supplierId = _supplierIds["cement"], itemName = "أسمنت بورتلاندي",
            unit = "Bag", quantity = 400, unitPrice = 235m, channel = "Credit", invoiceNo = "WC-P-1042", deliveryNoteNo = "WC-P-DN-5531",
            projectItemId = _itemIds["nt.foundations"], priceItemId = _priceItemIds["cement"],
        }, "400 bags of cement (credit)", review: "approve");
        await ExpenseAsync("p-a-rebar", Sites.NileTower, Cast.Engineer, new
        {
            kind = "Supply", expenseDate = Iso(today.AddDays(-18)), supplierId = _supplierIds["steel"], itemName = "حديد تسليح 16 مم",
            unit = "Ton", quantity = 10, unitPrice = 39500m, channel = "Credit", invoiceNo = "UST-P-2231", deliveryNoteNo = "UST-P-DN-778",
            projectItemId = _itemIds["nt.columns"], priceItemId = _priceItemIds["rebar"],
        }, "10 t of rebar (credit)", review: "approve");
        await ExpenseAsync("p-a-bricks-above-range", Sites.NileTower, Cast.Engineer, new
        {
            kind = "Supply", expenseDate = Iso(today.AddDays(-5)), supplierId = _supplierIds["bricks"], itemName = "طوب أحمر",
            unit = "Brick", quantity = 20000, unitPrice = 3.10m, channel = "Credit", invoiceNo = "UEB-P-0312", deliveryNoteNo = "UEB-P-DN-071",
            projectItemId = _itemIds["nt.masonry"], priceItemId = _priceItemIds["bricks"],
            priceJustification = "نقص في المعروض بعد توقف المصانع القريبة / Shortage after nearby kilns stopped",
        }, "20,000 bricks above the reference range (price exception for the Executive)", review: null);

        await ExpenseAsync("p-b-cement", Sites.ShoroukSchools, Cast.Engineer2, new
        {
            kind = "Supply", expenseDate = Iso(today.AddDays(-8)), supplierId = _supplierIds["cement"], itemName = "أسمنت بورتلاندي",
            unit = "Bag", quantity = 50, unitPrice = 245m, channel = "Custody", invoiceNo = "WC-P-1101",
            projectItemId = _itemIds["sh.concrete"], priceItemId = _priceItemIds["cement"],
        }, "50 bags of cement from custody", review: "approve");
        await ExpenseAsync("p-b-transport", Sites.ShoroukSchools, Cast.Engineer2, new
        {
            kind = "Expense", expenseDate = Iso(today.AddDays(-7)), category = "FeesTransport", description = "نقل معدات صغيرة من المخزن للموقع / Small tools from the store to the site",
            amount = 1500m, channel = "Custody", projectItemId = _itemIds["sh.site"], payeeName = "نقل الأمانة (تجريبي)",
        }, "transport 1,500 from custody", review: "approve");
        await ExpenseAsync("p-b-consumables", Sites.ShoroukSchools, Cast.Engineer2, new
        {
            kind = "Expense", expenseDate = Iso(today.AddDays(-1)), category = "Consumables", description = "مسامير وأسلاك رباط / Nails and binding wire",
            amount = 800m, channel = "Custody", projectItemId = _itemIds["sh.concrete"], payeeName = "حدايد الشروق (تجريبي)",
        }, "consumables 800 waiting for review", review: null);
    }

    /// <summary>
    /// A subcontractor; on A a contract written by Engineer 1, submitted, approved by the Executive (locked from then on),
    /// a measurement approved and a cash payment from Engineer 1's custody confirmed by the Accountant; on B a contract
    /// submitted by Engineer 2 that waits for the Executive's review.
    /// </summary>
    private async Task PersonaSubcontractsAsync()
    {
        Log.Section("Subcontractors and contracts");
        var company = (await As(Cast.Accountant).GetAsync("/api/subcontractors?search=Delta&pageSize=10")).Items().FirstOrDefault(row => row.Str("nameEn") == "Delta Insulation (demo)");
        if (company is null)
        {
            company = await As(Cast.Accountant).PostAsync("/api/subcontractors", new
            {
                nameAr = "دلتا للعزل (تجريبي)",
                nameEn = "Delta Insulation (demo)",
                specialty = "Finishing",
                phone = "0220000011",
                notes = $"{Marker} demo subcontractor",
                status = "Active",
            });
            company = company["subcontractor"] ?? company;
            Log.New("subcontractor Delta Insulation (demo)");
        }
        else
        {
            Log.Kept("subcontractor Delta Insulation (demo)");
        }

        var contractA = await ContractAsync(Sites.NileTower, Cast.Engineer, company.Id(), "SC-P-A-01", "nt.waterproofing",
            "عزل الأسطح والحمامات / Roof and wet-area waterproofing", 1800m, 140m, approve: true);
        await ContractAsync(Sites.ShoroukSchools, Cast.Engineer2, company.Id(), "SC-P-B-01", "sh.masonry",
            "عزل الأساسات / Foundation waterproofing", 600m, 120m, approve: false);

        var path = $"/api/projects/{ProjectId(Sites.NileTower)}/subcontracts/{contractA.Id()}";
        var detail = await As(Cast.Ceo).GetAsync(path);
        var line = (detail["items"] as JsonArray ?? detail["contract"]?["items"] as JsonArray ?? []).Where(item => item is not null).Select(item => item!).First();
        var measurements = (detail["measurements"] as JsonArray ?? detail["contract"]?["measurements"] as JsonArray ?? []).Where(item => item is not null).Select(item => item!).ToList();
        if (measurements.Count == 0)
        {
            var measurement = await As(Cast.Engineer).PostAsync($"{path}/measurements", new
            {
                contractItemId = line.Id(),
                measuredOn = Iso(today.AddDays(-4)),
                quantity = 300m,
                note = $"{Marker} roof of block A measured with the subcontractor",
            });
            measurement = measurement["measurement"] ?? measurement;
            await As(Cast.Ceo).PostAsync($"/api/projects/{ProjectId(Sites.NileTower)}/subcontract-measurements/{measurement.Id()}/approve", new { note = Marker, rowVersion = measurement.RowVersion() });
            Log.New("measurement 300 m2 on SC-P-A-01: approved");
        }
        else
        {
            Log.Kept("measurement on SC-P-A-01");
        }

        // Engineer 1 paid 15,000 in cash from the custody; it waits Pending until a custody reviewer confirms it.
        var cash = (await As(Cast.Accountant).GetAsync($"/api/projects/{ProjectId(Sites.NileTower)}/subcontract-cash-payments")).Items().ToList();
        var payment = cash.FirstOrDefault(row => row.Str("reference") == "DEMO-p-sub-cash-1");
        if (payment is null)
        {
            payment = await As(Cast.Engineer).PostAsync($"{path}/payment-requests", new
            {
                funding = "Custody",
                paymentDate = Iso(today.AddDays(-2)),
                amount = 15_000m,
                method = "Cash",
                reference = "DEMO-p-sub-cash-1",
                notes = $"{Marker} first part of the measured roof works",
                idempotencyKey = Key("sub-payment:p-sub-cash-1"),
            });
            payment = payment["cashPayment"] ?? payment["payment"] ?? payment;
            Log.New($"subcontract cash payment 15,000 from Engineer 1's custody: {payment.Str("status")}");
        }

        if (payment.Str("status") == "Pending")
        {
            payment = await As(Cast.Accountant).PostAsync($"/api/projects/{ProjectId(Sites.NileTower)}/subcontract-cash-payments/{payment.Id()}/confirm", new { note = $"{Marker} receipt signed by the subcontractor", rowVersion = payment.RowVersion() });
            payment = payment["cashPayment"] ?? payment["payment"] ?? payment;
            Log.New($"subcontract cash payment: {payment.Str("status")}");
        }
        else
        {
            Log.Kept($"subcontract cash payment 15,000: {payment.Str("status")}");
        }
    }

    private async Task<JsonNode> ContractAsync(ProjectSpec project, Person engineer, int subcontractorId, string contractNo, string itemKey, string scope, decimal quantity, decimal unitPrice, bool approve)
    {
        var path = $"/api/projects/{ProjectId(project)}/subcontracts";
        var contract = (await As(Cast.Ceo).GetAsync(path)).Items().FirstOrDefault(row => row.Str("contractNo") == contractNo);
        if (contract is null)
        {
            contract = await As(engineer).PostAsync(path, new
            {
                subcontractorId,
                model = "UnitRate",
                value = quantity * unitPrice,
                retentionPercent = 5m,
                startDate = Iso(today.AddDays(-20)),
                endDate = Iso(today.AddDays(70)),
                status = "Active",
                contractNo,
                scope,
                projectItemId = _itemIds[itemKey],
            });
            contract = contract["contract"] ?? contract;
            await As(engineer).PostAsync($"{path}/{contract.Id()}/items", new
            {
                name = scope,
                workType = "Waterproofing",
                unit = "M2",
                quantity,
                unitPrice,
                projectItemId = _itemIds[itemKey],
            });
            Log.New($"subcontract {contractNo} by {engineer.NameEn} ({quantity:N0} m2 x {unitPrice:N0})");
        }
        else
        {
            Log.Kept($"subcontract {contractNo}");
        }

        var detail = await As(Cast.Ceo).GetAsync($"{path}/{contract.Id()}");
        var current = detail["contract"] ?? detail;
        var review = current.Str("review");
        if (review is "Draft" or "Returned")
        {
            current = await As(engineer).PostAsync($"{path}/{contract.Id()}/submit", new { note = Marker, rowVersion = current.RowVersion() });
            current = current["contract"] ?? current;
            Log.New($"subcontract {contractNo} submitted for review");
            review = current.Str("review");
        }

        if (approve && review == "Submitted")
        {
            current = await As(Cast.Ceo).PostAsync($"{path}/{contract.Id()}/approve", new { note = $"{Marker} scope and rates checked", rowVersion = current.RowVersion() });
            current = current["contract"] ?? current;
            Log.New($"subcontract {contractNo} approved (locked)");
        }
        else
        {
            Log.Kept($"subcontract {contractNo} review: {review}");
        }

        return contract;
    }

    /// <summary>
    /// Equipment on the projects: an owned concrete mixer on B (registered by the Executive, sent by the Project Manager)
    /// with an approved fuel cost; a rented excavator on A under a rental agreement (30 days at 3,500), a 10-day
    /// extension approved by the Accountant, and the lessor's first invoice (6 days) approved.
    /// </summary>
    private async Task PersonaEquipmentAsync()
    {
        Log.Section("Equipment: owned and rented");
        var ceo = As(Cast.Ceo);
        var manager = As(Cast.Manager);

        var mixer = (await ceo.GetAsync("/api/equipment?search=EQ-OWN-01&pageSize=10")).Items().FirstOrDefault(row => row.Str("assetNo") == "EQ-OWN-01");
        if (mixer is null)
        {
            mixer = await ceo.PostAsync("/api/equipment", new
            {
                assetNo = "EQ-OWN-01",
                nameAr = "خلاطة خرسانة 1 م3",
                nameEn = "Concrete mixer 1 m3",
                category = "Medium",
                typeName = "Mixer",
                ownership = "Owned",
                condition = "Good",
                status = "InService",
                notes = Marker,
            });
            mixer = mixer["equipment"] ?? mixer;
            Log.New("equipment EQ-OWN-01 (owned concrete mixer)");
        }
        else
        {
            Log.Kept("equipment EQ-OWN-01");
        }

        var pathB = $"/api/projects/{ProjectId(Sites.ShoroukSchools)}";
        if (!(await ceo.GetAsync($"{pathB}/equipment?pageSize=50")).Items().Any(row => (int?)row["equipmentId"] == mixer.Id() && row["endDate"] is null))
        {
            await manager.PostAsync($"{pathB}/equipment", new
            {
                equipmentId = mixer.Id(),
                responsibleUserId = UserId(Cast.Engineer2),
                operatorName = "مشغل الشركة",
                startDate = Iso(today.AddDays(-25)),
                projectItemId = _itemIds["sh.concrete"],
                notes = Marker,
            });
            Log.New($"EQ-OWN-01 on {Sites.ShoroukSchools.Code}");
        }
        else
        {
            Log.Kept($"EQ-OWN-01 on {Sites.ShoroukSchools.Code}");
        }

        await EquipmentCostAsync(pathB, mixer.Id(), "NFS-P-77", new
        {
            equipmentId = mixer.Id(), costDate = Iso(today.AddDays(-6)), type = "Fuel", liters = 60m, pricePerLiter = 15m, amount = 900m, priceItemId = _priceItemIds["diesel"],
            description = $"{Marker} diesel for the mixer, one week", supplierId = _supplierIds["fuel"], channel = "Credit",
            invoiceNo = "NFS-P-77", projectItemId = _itemIds["sh.concrete"],
        }, "mixer fuel 900");

        var pathA = $"/api/projects/{ProjectId(Sites.NileTower)}";
        var rentals = (await ceo.GetAsync($"{pathA}/equipment-rentals?includeReturned=true")).Items().ToList();
        var rental = rentals.Select(row => row["agreement"]).FirstOrDefault(agreement => agreement is not null && agreement.Str("contractNo") == "NER-P-2026-01");
        if (rental is null)
        {
            rental = await ceo.PostAsync($"{pathA}/equipment-rentals", new
            {
                idempotencyKey = Key("rental:p-excavator"),
                newEquipment = new { assetNo = "EQ-RENT-01", nameAr = "حفار كاتربيلر 320", nameEn = "Caterpillar 320 excavator", category = "Heavy", typeName = "Excavator", serialNo = "CAT320-DEMO-01", condition = "Good" },
                supplierId = _supplierIds["equipment"],
                contractNo = "NER-P-2026-01",
                rateBasis = "Day",
                rate = 3500m,
                startDate = Iso(today.AddDays(-20)),
                expectedEndDate = Iso(today.AddDays(9)),
                agreedQuantity = 30m,
                projectItemId = _itemIds["nt.site"],
                responsibleUserId = UserId(Cast.Engineer),
                operatorName = "مشغل المؤجر",
                notes = $"{Marker} excavation of the water tank and the basement",
            });
            rental = rental["agreement"] ?? rental;
            Log.New("rental agreement NER-P-2026-01: excavator 30 days x 3,500 = 105,000 committed");
        }
        else
        {
            Log.Kept("rental agreement NER-P-2026-01");
        }

        _equipmentRentalId = rental.Id();
        var agreement = await ceo.GetAsync($"{pathA}/equipment-rentals/{rental.Id()}");
        agreement = agreement["agreement"] ?? agreement;
        var changes = (agreement["changes"] as JsonArray ?? []).Where(item => item is not null).Select(item => item!).ToList();
        var extension = changes.FirstOrDefault(change => change.Str("kind") == "Extension");
        if (extension is null)
        {
            extension = await manager.PostAsync($"{pathA}/equipment-rentals/{rental.Id()}/extensions", new
            {
                idempotencyKey = Key("rental:p-excavator:extension-1"),
                newExpectedEndDate = Iso(today.AddDays(19)),
                additionalQuantity = 10m,
                reason = $"{Marker} the basement excavation needs ten more days",
            });
            // The answer is the whole agreement: read the new change back from it.
            extension = (extension["changes"] as JsonArray ?? []).Where(item => item is not null).Select(item => item!)
                .Last(change => change.Str("kind") == "Extension");
            Log.New("rental extension +10 days requested by the Project Manager");
        }

        if (extension.Str("status") is "Pending" or "Requested")
        {
            await As(Cast.Accountant).PostAsync($"{pathA}/equipment-rentals/{rental.Id()}/changes/{extension.Id()}/approve", new { note = Marker, rowVersion = extension.RowVersion() });
            Log.New("rental extension approved by the Accountant (commitment 140,000)");
        }
        else
        {
            Log.Kept($"rental extension: {extension.Str("status")}");
        }

        var excavatorId = (int?)agreement["equipmentId"] ?? (int?)agreement["equipment"]?["id"] ?? 0;
        await EquipmentCostAsync(pathA, excavatorId, "NER-P-410", new
        {
            equipmentId = excavatorId, costDate = Iso(today.AddDays(-7)), type = "Rental", basis = "Day", quantity = 6m, rate = 3500m, amount = 21000m,
            description = $"{Marker} first invoice: 6 days of excavation", supplierId = _supplierIds["equipment"], channel = "Credit",
            invoiceNo = "NER-P-410", projectItemId = _itemIds["nt.site"], rentalAgreementId = rental.Id(),
        }, "excavator rental invoice 21,000 (6 days)");
    }

    /// <summary>An equipment cost recorded by the Project Manager and approved by the Accountant (found again by its invoice number).</summary>
    private async Task EquipmentCostAsync(string projectPath, int equipmentId, string invoiceNo, object body, string label)
    {
        var costs = (await As(Cast.Ceo).GetAsync($"{projectPath}/equipment-costs?pageSize=100")).Items().ToList();
        var cost = costs.FirstOrDefault(row => row.Str("invoiceNo") == invoiceNo);
        if (cost is null)
        {
            cost = await As(Cast.Manager).PostAsync($"{projectPath}/equipment-costs", body);
            cost = cost["cost"] ?? cost;
            Log.New($"equipment cost {label}: {cost.Str("status")}");
        }

        if (cost.Str("status") is "Recorded" or "Pending" or "Submitted")
        {
            cost = await As(Cast.Accountant).PostAsync($"{projectPath}/equipment-costs/{cost.Id()}/approve", new { note = Marker, rowVersion = cost.RowVersion() });
            cost = cost["cost"] ?? cost;
            Log.New($"equipment cost {label}: {cost.Str("status")}");
        }
        else
        {
            Log.Kept($"equipment cost {label}: {cost.Str("status")}");
        }
    }

    /// <summary>
    /// A camera fuel claim on the pickup by its driver (Project Engineer 1): the receipt, the pump display and the vehicle
    /// at the pump (labelled DEMO images), the total "read" on the phone; approved by the Accountant, which posts it once
    /// to the pickup's custody.
    /// </summary>
    private async Task PersonaFuelClaimAsync()
    {
        Log.Section("Fleet: camera fuel claim");
        var driver = As(Cast.Engineer);
        var existing = (await As(Cast.Accountant).GetAsync($"/api/vehicle-expenses?vehicleId={VehicleId(PersonaPickup)}&pageSize=50")).Items()
            .FirstOrDefault(row => ((string?)row["notes"] ?? "").Contains("p-fuel-1"));
        if (existing is null)
        {
            var receipt = await UploadFleetAsync(driver, "p-fuel-1-receipt", "Invoice");
            var display = await UploadFleetAsync(driver, "p-fuel-1-display", "PumpDisplay");
            var atPump = await UploadFleetAsync(driver, "p-fuel-1-at-pump", "VehicleAtPump");
            existing = await driver.PostAsync("/api/vehicle-expenses", new
            {
                vehicleId = VehicleId(PersonaPickup),
                type = "Fuel",
                amount = 870m,
                invoiceAttachmentId = receipt,
                pumpDisplayAttachmentId = display,
                vehicleAtPumpAttachmentId = atPump,
                capturedAt = DateTime.UtcNow.AddHours(-2).ToString("O"),
                reading = new { source = "Ocr", ocrAmount = 870m, ocrLiters = 60m, ocrUnitPrice = 14.50m, confidence = 0.96m, engine = "demo-seed", text = "TOTAL 870.00 LITRES 60.00 PRICE 14.50" },
                notes = $"{Marker} p-fuel-1",
                idempotencyKey = Key("claim:p-fuel-1"),
            });
            Log.New($"fuel claim {existing.Str("number")} 870.00 (60 L diesel): {existing.Str("status")} price check {existing.Str("priceCheck")}");
        }

        if (existing.Str("status") == "Submitted")
        {
            existing = await As(Cast.Accountant).PostAsync($"/api/vehicle-expenses/{existing.Id()}/approve", new { note = $"{Marker} receipt, display and vehicle match", rowVersion = existing.RowVersion() });
            Log.New($"fuel claim {existing.Str("number")}: approved");
        }
        else
        {
            Log.Kept($"fuel claim {existing.Str("number")}: {existing.Str("status")}");
        }
    }

    /// <summary>Project A's budget: prepared by the Project Manager, approved by the Executive (never the preparer).</summary>
    private async Task PersonaBudgetAsync()
    {
        Log.Section("Budget");
        var path = $"/api/projects/{ProjectId(Sites.NileTower)}/budgets";
        var budget = (await As(Cast.Ceo).GetAsync(path)).Items().FirstOrDefault(row => row.Str("title").Contains("DEMO"));
        if (budget is null)
        {
            (string Group, string Item, string Description, string Unit, decimal Quantity, decimal Price)[] lines =
            [
                ("Materials", "nt.foundations", "أسمنت للأساسات / Foundation cement", "Bag", 1200, 240),
                ("Materials", "nt.columns", "حديد تسليح للأعمدة / Column rebar", "Ton", 40, 40000),
                ("Labor", "nt.slabs", "عمالة الخرسانة / Concrete labor", "Day", 120, 3600),
                ("Subcontractors", "nt.waterproofing", "مقاول العزل / Waterproofing subcontract", "M2", 1800, 140),
                ("Equipment", "nt.site", "حفار / Excavator", "Day", 40, 3500),
            ];
            budget = await As(Cast.Manager).PostAsync(path, new
            {
                title = "ميزانية التنفيذ الأولى (DEMO) / First execution budget",
                notes = Marker,
                lines = lines.Select(line => new
                {
                    costGroup = line.Group,
                    projectItemId = _itemIds[line.Item],
                    description = line.Description,
                    unit = line.Unit,
                    quantity = line.Quantity,
                    unitPrice = line.Price,
                    amount = line.Quantity * line.Price,
                }).ToArray(),
            });
            budget = budget["budget"] ?? budget;
            Log.New($"budget {budget.Str("title")} by the Project Manager");
        }

        if (budget.Str("status") is "Draft" or "Submitted")
        {
            var approved = await As(Cast.Ceo).PostAsync($"{path}/{budget.Id()}/approve", new { rowVersion = budget.RowVersion() });
            Log.New($"budget approved by the Executive ({(approved["budget"] ?? approved).Str("status")})");
        }
        else
        {
            Log.Kept($"budget: {budget.Str("status")}");
        }
    }

    /// <summary>What each persona's notification list holds now (made by the workflows above, never inserted directly).</summary>
    private async Task PersonaNotificationsAsync()
    {
        Log.Section("Notifications (made by the workflows)");
        foreach (var person in People)
        {
            var list = await As(person).GetAsync("/api/notifications?pageSize=100");
            var items = list.Items().ToList();
            var unread = (int?)list["unreadCount"] ?? items.Count(item => item["readAt"] is null);
            Log.Info($"  {PersonaTitle(person),-20} {items.Count,3} notifications, {unread} unread; types: {string.Join(", ", items.Select(item => item.Str("type")).Distinct().Take(8))}");
        }
    }
}
