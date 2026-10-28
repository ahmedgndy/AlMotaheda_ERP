namespace AlMotaheda.DemoSeed;

/// <summary>
/// The five-account set (<c>seed-demo.sh --five --accounts-file &lt;outside the repo&gt;</c>): exactly five people sign in
/// (Executive, Manager, Engineer, Accountant, Driver). The Executive is the API's bootstrap account
/// (<c>Access__Bootstrap__Email</c> must be <c>demo.executive@almotaheda.test</c>), so no sixth account exists. It runs the
/// persona data set with the cast of <see cref="Cast.UseFiveAccounts"/> and adds what the five need of their own: two
/// more projects (one completed, one planned) that the engineer is not on, the driver's truck with its custody and
/// fuel claims, the HR and procurement chains, and a rejected funding request and a returned expense. There is no office
/// petty cash: its custodian must be an Office Manager (office_admin), and none of the five is one.
/// </summary>
internal sealed partial class Demo
{
    /// <summary>The truck, driven by the demo driver (staff role); it works for the head office, not a project.</summary>
    private static readonly VehicleSpec FiveTruck = new("truck", "VH-002", "ن ق ل 7310", "نقل مرسيدس أكتروس", "Mercedes Actros truck", "Truck", 2019, "Diesel", 211500, Cast.Driver, null);

    public async Task RunFiveAsync()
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
        await FiveTruckAsync();
        await PersonaFinanceAsync();
        await FiveFinanceAsync();
        await PersonaWorkforceAsync();
        await PersonaPurchasesAsync();
        await FiveExpensesAsync();
        await PersonaSubcontractsAsync();
        await PersonaEquipmentAsync();
        await PersonaFuelClaimAsync();
        await FiveDriverClaimsAsync();
        await PersonaBudgetAsync();
        await DailyReportsAsync();
        await ReportRequestAsync();
        await DocumentsAsync();
        await HrAsync();
        await PricesAndProcurementAsync();
        await PersonaNotificationsAsync();
        await ReconcileAsync();
    }

    private static string FiveScope(Person person) => person.Key switch
    {
        "ceo" => "every project; treasury, custody approvals, price exceptions, contract reviews, budgets, HR decisions, quotations",
        "pm" => "manager of every project: daily sheets, labor corrections, daily reports, requisitions, budgets, rentals",
        "engineer" => "site engineer on NT-2026-01 and SH-2026-02 only (not MV-2025-07 or OB-2026-03); drives the pickup VH-001",
        "accountant" => "custody transfers, expense and claim reviews, settlements, worker payments",
        "driver" => "staff role: drives the truck VH-002; fuel claims, HR requests",
        _ => "",
    };

    /// <summary>The truck with its driver, the diesel price item, and an operating custody the Accountant funds below.</summary>
    private async Task FiveTruckAsync()
    {
        Log.Section("Driver and truck");
        var ceo = As(Cast.Ceo);
        var spec = FiveTruck;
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
                startDate = Iso(today.AddDays(-90)),
                startOdometerKm = spec.OdometerKm,
                notes = $"{Marker} handed over with a full tank",
            });
            Log.New($"driver {spec.Driver.NameEn} on {spec.AssetNo}");
        }
        else
        {
            Log.Kept($"driver on {spec.AssetNo}");
        }
    }

    /// <summary>
    /// The truck's operating custody (2,000 from the Accountant's custody), and the engineer's request for 50,000 on
    /// project B that the Executive rejects (a funding request is not money until it is paid).
    /// </summary>
    private async Task FiveFinanceAsync()
    {
        Log.Section("Truck custody and a rejected funding request");
        var ceo = As(Cast.Ceo);
        var accountant = As(Cast.Accountant);
        await TransferAsync("f-accountant-to-truck", accountant, new { kind = "Custody", accountId = _accountantAccountId },
            new { kind = "Custody", accountKind = "Vehicle", referenceId = VehicleId(FiveTruck) }, 2_000m,
            "عهدة تشغيل النقل VH-002", "Truck VH-002 operating custody",
            approver: ceo, disburser: accountant, receiver: ceo, until: "Received");
        await FundingRequestAsync("f-eng-asks-50000", Cast.Engineer, Sites.ShoroukSchools, 50_000m,
            "طلب عهدة لأعمال الخرسانة دون بيان تفصيلي", "Concrete works advance without a breakdown", decision: "reject");
    }

    /// <summary>A site expense on B sent back to the engineer for the lab's original invoice.</summary>
    private async Task FiveExpensesAsync()
    {
        await ExpenseAsync("f-b-lab", Sites.ShoroukSchools, Cast.Engineer, new
        {
            kind = "Expense", expenseDate = Iso(today.AddDays(-5)), category = "Lab", description = "اختبار مكعبات خرسانة / Concrete cube tests",
            amount = 2200m, channel = "Custody", projectItemId = _itemIds["sh.concrete"], payeeName = "معمل الجودة (تجريبي)",
        }, "lab tests returned for the invoice", review: "return");
    }

    /// <summary>
    /// The driver's camera fuel claims on the truck: one approved by the Accountant (posted once to the truck's
    /// custody), one waiting for review; and a speeding ticket the Executive records against the truck.
    /// </summary>
    private async Task FiveDriverClaimsAsync()
    {
        Log.Section("Fleet: the driver's fuel claims");
        var driver = As(Cast.Driver);
        foreach (var (key, amount, liters, approve) in new[] { ("f-truck-fuel-1", 1770m, 120m, true), ("f-truck-fuel-2", 1475m, 100m, false) })
        {
            var existing = (await As(Cast.Accountant).GetAsync($"/api/vehicle-expenses?vehicleId={VehicleId(FiveTruck)}&pageSize=50")).Items()
                .FirstOrDefault(row => ((string?)row["notes"] ?? "").Contains(key));
            if (existing is null)
            {
                var receipt = await UploadFleetAsync(driver, $"{key}-receipt", "Invoice");
                var display = await UploadFleetAsync(driver, $"{key}-display", "PumpDisplay");
                var atPump = await UploadFleetAsync(driver, $"{key}-at-pump", "VehicleAtPump");
                existing = await driver.PostAsync("/api/vehicle-expenses", new
                {
                    vehicleId = VehicleId(FiveTruck),
                    type = "Fuel",
                    amount,
                    invoiceAttachmentId = receipt,
                    pumpDisplayAttachmentId = display,
                    vehicleAtPumpAttachmentId = atPump,
                    capturedAt = DateTime.UtcNow.AddHours(approve ? -30 : -3).ToString("O"),
                    reading = new { source = "Ocr", ocrAmount = amount, ocrLiters = liters, ocrUnitPrice = 14.75m, confidence = 0.95m, engine = "demo-seed", text = $"TOTAL {amount:F2} LITRES {liters:F2} PRICE 14.75" },
                    notes = $"{Marker} {key}",
                    idempotencyKey = Key($"claim:{key}"),
                });
                Log.New($"fuel claim {existing.Str("number")} {amount:N2} ({liters:N0} L diesel) by the driver: {existing.Str("status")} price check {existing.Str("priceCheck")}");
            }

            if (approve && existing.Str("status") == "Submitted")
            {
                existing = await As(Cast.Accountant).PostAsync($"/api/vehicle-expenses/{existing.Id()}/approve", new { note = $"{Marker} receipt, display and truck match", rowVersion = existing.RowVersion() });
                Log.New($"fuel claim {existing.Str("number")}: approved");
            }
            else
            {
                Log.Kept($"fuel claim {existing.Str("number")}: {existing.Str("status")}");
            }
        }

        var violations = (await As(Cast.Ceo).GetAsync($"/api/vehicle-violations?vehicleId={VehicleId(FiveTruck)}")).Items().ToList();
        if (!violations.Any(row => row.Str("ticketNo") == "TRF-DEMO-7781"))
        {
            await As(Cast.Ceo).PostAsync("/api/vehicle-violations", new
            {
                vehicleId = VehicleId(FiveTruck),
                violationDate = Iso(today.AddDays(-15)),
                category = "Speeding",
                description = $"{Marker} مخالفة سرعة على الطريق الإقليمي / Speeding on the Regional Ring Road",
                amount = 500m,
                ticketNo = "TRF-DEMO-7781",
            });
            Log.New("violation TRF-DEMO-7781 (speeding, truck)");
        }
        else
        {
            Log.Kept("violation TRF-DEMO-7781");
        }
    }
}
