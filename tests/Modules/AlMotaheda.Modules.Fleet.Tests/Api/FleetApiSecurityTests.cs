using System.Net;
using System.Security.Claims;
using AlMotaheda.Api.Tests;
using AlMotaheda.Modules.Access.Tests;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.Extensions.DependencyInjection;
using static AlMotaheda.Api.Tests.ApiCalls;

namespace AlMotaheda.Modules.Fleet.Tests.Api;

/// <summary>
/// Every Fleet endpoint over real HTTP without SQL Server: sign-in, permissions, project scope (404), validation
/// (400), and the rule checks that run before any save.
/// </summary>
public sealed class FleetApiSecurityTests
{
    private const string Executive = "executive";
    private const string Manager = "manager";
    private const string RowVersion = "AAAAAAAAB9E=";

    /// <summary>Every endpoint, with the permission it needs ("CE" = Create or Edit).</summary>
    public static TheoryData<string, string, string> Endpoints => new()
    {
        { "GET", "/api/equipment", "equipment:V" },
        { "GET", "/api/equipment/1", "equipment:V" },
        { "POST", "/api/equipment", "equipment:CA" },
        { "PUT", "/api/equipment/1", "equipment:E" },
        { "POST", "/api/equipment/1/rentals", "equipment:E" },
        { "GET", "/api/projects/1/equipment", "equipment:V" },
        { "POST", "/api/projects/1/equipment", "equipment:E" },
        { "POST", "/api/projects/1/equipment/2/end", "equipment:E" },
        { "GET", "/api/projects/1/equipment-costs", "equipment:V" },
        { "GET", "/api/projects/1/equipment-costs/2", "equipment:V" },
        { "POST", "/api/projects/1/equipment-costs", "equipment:CE" },
        { "PUT", "/api/projects/1/equipment-costs/2", "equipment:CE" },
        { "POST", "/api/projects/1/equipment-costs/2/approve", "equipment:A" },
        { "POST", "/api/projects/1/equipment-costs/2/return", "equipment:A" },
        { "POST", "/api/projects/1/equipment-costs/2/reject", "equipment:A" },
        { "POST", "/api/projects/1/equipment-costs/2/payment", "payments:C" },
        { "POST", "/api/projects/1/equipment-costs/2/payment/void", "payments:A" },
        { "GET", "/api/projects/1/equipment-costs/2/voided-payments", "equipment:V" },
        { "GET", "/api/projects/1/equipment-summary", "equipment:F" },
        { "POST", "/api/projects/1/equipment-costs/2/adjustments", "equipment:CE" },
        { "PUT", "/api/projects/1/equipment-costs/2/item", "equipment:A" },
        { "PUT", "/api/projects/1/equipment/2/item", "equipment:E" },
        { "GET", "/api/projects/1/equipment-rentals", "equipment:V" },
        { "GET", "/api/projects/1/equipment-rentals/2", "equipment:V" },
        { "POST", "/api/projects/1/equipment-rentals", "equipment:CE" },
        { "POST", "/api/projects/1/equipment-rentals/2/extensions", "equipment:E" },
        { "POST", "/api/projects/1/equipment-rentals/2/charges", "equipment:CE" },
        { "POST", "/api/projects/1/equipment-rentals/2/changes/3/approve", "equipment:A" },
        { "POST", "/api/projects/1/equipment-rentals/2/changes/3/reject", "equipment:A" },
        { "POST", "/api/projects/1/equipment-rentals/2/return", "equipment:E" },
        { "GET", "/api/equipment-requests", "equipment:V" },
        { "GET", "/api/projects/1/equipment-requests", "equipment:V" },
        { "GET", "/api/projects/1/equipment-requests/2", "equipment:V" },
        { "POST", "/api/projects/1/equipment-requests", "equipment:C" },
        { "PUT", "/api/projects/1/equipment-requests/2", "equipment:C" },
        { "POST", "/api/projects/1/equipment-requests/2/cancel", "equipment:C" },
        { "POST", "/api/projects/1/equipment-requests/2/start", "equipment:C" },
        { "POST", "/api/projects/1/equipment-requests/2/approve", "equipment:A" },
        { "POST", "/api/projects/1/equipment-requests/2/return", "equipment:A" },
        { "POST", "/api/projects/1/equipment-requests/2/reject", "equipment:A" },
        { "GET", "/api/equipment-owners", "equipment:V" },
        { "GET", "/api/equipment-owners/1", "equipment:V" },
        { "POST", "/api/equipment-owners", "equipment:C" },
        { "PUT", "/api/equipment-owners/1", "equipment:E" },
        { "GET", "/api/equipment-owners/1/statement", "equipment:F" },
        { "GET", "/api/equipment-owners/1/payable", "equipment:F" },
        { "GET", "/api/equipment-owners/1/payments", "equipment:F" },
        { "POST", "/api/equipment-owners/1/payment-requests", "payments:C" },
        { "POST", "/api/equipment-owners/1/payments/2/void", "payments:A" },
        { "GET", "/api/rented-equipment", "equipment:V" },
        { "GET", "/api/rented-equipment/1", "equipment:V" },
        { "POST", "/api/rented-equipment", "equipment:C" },
        { "PUT", "/api/rented-equipment/1", "equipment:CE" },
        { "GET", "/api/rented-equipment/1/statement", "equipment:F" },
        { "GET", "/api/projects/1/equipment-rentals/2/account", "equipment:V" },
        { "POST", "/api/projects/1/equipment-rentals/2/usage", "equipment:CE" },
        { "POST", "/api/projects/1/equipment-rentals/2/fuel", "equipment:CE" },
        { "POST", "/api/projects/1/equipment-rentals/2/deductions", "equipment:CE" },
        { "POST", "/api/projects/1/equipment-rentals/2/usage/3/approve", "equipment:A" },
        { "POST", "/api/projects/1/equipment-rentals/2/usage/3/reject", "equipment:A" },
        { "POST", "/api/projects/1/equipment-rentals/2/usage/3/reverse", "equipment:A" },
        // The three-stage review (owner request 2026-12-14).
        { "POST", "/api/projects/1/equipment-rentals/2/usage/3/return", "equipment:A" },
        { "PUT", "/api/projects/1/equipment-rentals/2/usage/3", "equipment:CE" },
        { "GET", "/api/equipment-rate-items", "equipment:VC" },
        { "POST", "/api/equipment/1/registration/approve", "equipment:A" },
        { "POST", "/api/equipment/1/registration/reject", "equipment:A" },
        { "POST", "/api/equipment/1/registration/return", "equipment:A" },
        { "GET", "/api/equipment-reviews", "equipment:V" },
        { "GET", "/api/equipment-reviews/history?stage=Usage&subjectId=1", "equipment:V" },
        { "POST", "/api/projects/1/equipment-rentals/2/fuel/3/approve", "equipment:A" },
        { "POST", "/api/projects/1/equipment-rentals/2/fuel/3/reject", "equipment:A" },
        { "POST", "/api/projects/1/equipment-rentals/2/fuel/3/reverse", "equipment:A" },
        { "POST", "/api/projects/1/equipment-rentals/2/deductions/3/approve", "equipment:A" },
        { "POST", "/api/projects/1/equipment-rentals/2/deductions/3/reject", "equipment:A" },
        { "POST", "/api/projects/1/equipment-rentals/2/deductions/3/reverse", "equipment:A" },
    };

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task Requests_without_a_token_get_401(string method, string path, string permission)
    {
        _ = permission;
        await using var app = await TestApplication.StartAsync();

        var response = await Send(app, method, path, token: null, ValidBody(method, path));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("unauthenticated", await CodeOf(response));
    }

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task Requests_without_the_permission_get_403(string method, string path, string permission)
    {
        await using var app = await TestApplication.StartAsync();
        // Every other permission of both modules, but not the one(s) this endpoint needs.
        var (module, letters) = (permission.Split(':')[0], permission.Split(':')[1]);
        var others = new string("VCEAF".Where(letter => !letters.Contains(letter)).ToArray());
        var token = TestTokens.Create(role: Manager, permissions:
            [(module, others), (module == "equipment" ? "payments" : "equipment", "VCEAF"), ("projects", "VCEAF")]);

        var response = await Send(app, method, path, token, ValidBody(method, path));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("forbidden", await CodeOf(response));
    }

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task A_project_the_caller_cannot_see_answers_404_on_every_project_endpoint(string method, string path, string permission)
    {
        _ = permission;
        if (!path.StartsWith("/api/projects/", StringComparison.Ordinal))
        {
            return; // the register is company-wide
        }

        var (app, _) = await StartAsync();
        await using var __ = app;
        var token = TestTokens.Create(role: Manager, permissions: [("equipment", "VCEAF"), ("payments", "VCEAF"), ("projects", "VCEAF")]);

        var response = await Send(app, method, path, token, ValidBody(method, path));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("not_found", await CodeOf(response));
    }

    [Theory]
    [InlineData("GET", "/api/equipment/1")]
    [InlineData("PUT", "/api/equipment/1")]
    [InlineData("POST", "/api/equipment/1/rentals")]
    public async Task A_machine_that_is_not_in_the_register_answers_404(string method, string path)
    {
        var (app, _) = await StartAsync();
        await using var __ = app;
        var token = TestTokens.Create(role: Executive, permissions: [("equipment", "VCEAF")]);

        var response = await Send(app, method, path, token, ValidBody(method, path));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("not_found", await CodeOf(response));
    }

    [Theory]
    [InlineData("POST", "/api/equipment", "assetNo,category,condition,nameAr,nameEn,ownership,typeName")]
    [InlineData("PUT", "/api/equipment/1", "assetNo,category,condition,nameAr,nameEn,ownership,rowVersion,typeName")]
    [InlineData("POST", "/api/equipment/1/rentals", "rate,rateBasis,startDate,supplierId")]
    [InlineData("POST", "/api/projects/1/equipment", "equipmentId")]
    [InlineData("POST", "/api/projects/1/equipment/2/end", "rowVersion")]
    [InlineData("POST", "/api/projects/1/equipment-costs", "channel,costDate,equipmentId,type")]
    [InlineData("PUT", "/api/projects/1/equipment-costs/2", "channel,costDate,equipmentId,rowVersion,type")]
    [InlineData("POST", "/api/projects/1/equipment-costs/2/approve", "rowVersion")]
    [InlineData("POST", "/api/projects/1/equipment-costs/2/return", "note,rowVersion")]
    [InlineData("POST", "/api/projects/1/equipment-costs/2/reject", "note,rowVersion")]
    [InlineData("POST", "/api/projects/1/equipment-costs/2/payment", "method,paidOn,rowVersion")]
    [InlineData("POST", "/api/projects/1/equipment-costs/2/payment/void", "reason,rowVersion")]
    [InlineData("PUT", "/api/projects/1/equipment-costs/2/item", "rowVersion")]
    [InlineData("PUT", "/api/projects/1/equipment/2/item", "rowVersion")]
    [InlineData("POST", "/api/projects/1/equipment-rentals", "agreedQuantity,equipmentId,expectedEndDate,idempotencyKey,ownerId,rate,rateBasis,startDate")]
    [InlineData("POST", "/api/projects/1/equipment-rentals/2/extensions", "additionalQuantity,idempotencyKey,newExpectedEndDate,reason")]
    [InlineData("POST", "/api/projects/1/equipment-rentals/2/charges", "amount,idempotencyKey,reason")]
    [InlineData("POST", "/api/projects/1/equipment-rentals/2/changes/3/approve", "rowVersion")]
    [InlineData("POST", "/api/projects/1/equipment-rentals/2/changes/3/reject", "note,rowVersion")]
    [InlineData("POST", "/api/projects/1/equipment-rentals/2/return", "actualReturnDate,condition,rowVersion")]
    public async Task Empty_forms_list_their_required_fields(string method, string path, string fields)
    {
        var (app, database) = await StartAsync();
        await using var _ = app;
        var token = TestTokens.Create(role: Executive, permissions: [("equipment", "VCEAF"), ("payments", "VCEAF")]);

        var response = await Send(app, method, path, token, new { });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("validation_failed", await CodeOf(response));
        Assert.Equal(fields.Split(','), (await ErrorFields(response)).Order());
        Assert.Empty(database.Commands);
    }

    [Fact]
    public async Task A_fuel_cost_form_reports_every_failing_field_before_any_database_work()
    {
        var (app, database) = await StartAsync();
        await using var _ = app;
        var token = TestTokens.Create(role: Manager, permissions: [("equipment", "VE")]);

        var response = await Send(app, "POST", "/api/projects/1/equipment-costs", token, new
        {
            equipmentId = 0,
            costDate = "2999-01-01",
            type = "Fuel",
            basis = "Day",
            liters = -5,
            channel = "Credit",
            invoiceNo = new string('x', 51),
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(
            ["basis", "costDate", "equipmentId", "invoiceNo", "liters", "pricePerLiter", "supplierId"],
            (await ErrorFields(response)).Order());
        Assert.Empty(database.Commands);
    }

    [Theory]
    [InlineData("Rental", "Custody")]
    [InlineData("Fuel", "Credit")]
    [InlineData("Repair", "Credit")]
    public async Task Rental_and_credit_costs_need_a_supplier(string type, string channel)
    {
        await using var app = await TestApplication.StartAsync();
        var token = TestTokens.Create(role: Manager, permissions: [("equipment", "VE")]);

        var response = await Send(app, "POST", "/api/projects/1/equipment-costs", token, CostBody(type, channel, supplierId: null));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(["supplierId"], await ErrorFields(response));
    }

    [Theory]
    [InlineData("C")]
    [InlineData("E")]
    public async Task Recording_a_cost_needs_equipment_create_or_edit_and_either_one_is_enough(string letter)
    {
        await using var app = await TestApplication.StartAsync();
        var viewer = TestTokens.Create(role: "engineer", permissions: [("equipment", "VAF")]);
        var recorder = TestTokens.Create(role: "engineer", permissions: [("equipment", letter)]);

        var refused = await Send(app, "POST", "/api/projects/1/equipment-costs", viewer, CostBody("Fuel", "Custody", null));
        var reached = await Send(app, "POST", "/api/projects/1/equipment-costs", recorder, new { });

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, reached.StatusCode);
    }

    [Fact]
    public async Task A_rented_machine_is_registered_with_its_rental_terms_and_an_owned_one_without()
    {
        await using var app = await TestApplication.StartAsync();
        var token = TestTokens.Create(role: Executive, permissions: [("equipment", "VCEAF")]);

        var rentedWithout = await Send(app, "POST", "/api/equipment", token, EquipmentBody("Rented", rental: null));
        var ownedWith = await Send(app, "POST", "/api/equipment", token, EquipmentBody("Owned", rental: RentalBody()));
        var badTerms = await Send(app, "POST", "/api/equipment", token, EquipmentBody("Rented", rental: new { rateBasis = "Week", rate = 0 }));

        Assert.Equal(["rental"], await ErrorFields(rentedWithout));
        Assert.Equal(["rental"], await ErrorFields(ownedWith));
        Assert.Equal(["rental.rate", "rental.rateBasis", "rental.startDate", "rental.supplierId"], (await ErrorFields(badTerms)).Order());
    }

    [Theory]
    [InlineData("POST", "/api/projects/1/equipment")]
    [InlineData("POST", "/api/projects/1/equipment/2/end")]
    [InlineData("POST", "/api/projects/1/equipment-costs")]
    [InlineData("PUT", "/api/projects/1/equipment-costs/2")]
    [InlineData("POST", "/api/projects/1/equipment-costs/2/approve")]
    [InlineData("POST", "/api/projects/1/equipment-costs/2/reject")]
    [InlineData("POST", "/api/projects/1/equipment-costs/2/payment")]
    [InlineData("POST", "/api/projects/1/equipment-costs/2/payment/void")]
    [InlineData("PUT", "/api/projects/1/equipment-costs/2/item")]
    [InlineData("PUT", "/api/projects/1/equipment/2/item")]
    [InlineData("POST", "/api/projects/1/equipment-rentals")]
    [InlineData("POST", "/api/projects/1/equipment-rentals/2/extensions")]
    [InlineData("POST", "/api/projects/1/equipment-rentals/2/charges")]
    [InlineData("POST", "/api/projects/1/equipment-rentals/2/changes/3/approve")]
    [InlineData("POST", "/api/projects/1/equipment-rentals/2/return")]
    public async Task A_completed_project_takes_no_change_from_anyone_but_an_executive(string method, string path)
    {
        var (app, _) = await StartAsync(new VisibleProject(IsCompleted: true, Executive: false));
        await using var __ = app;
        var token = TestTokens.Create(role: Manager, permissions: [("equipment", "VCEAF"), ("payments", "VCEAF")]);

        var response = await Send(app, method, path, token, ValidBody(method, path));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("project_completed", await CodeOf(response));
    }

    [Fact]
    public async Task An_executive_gets_past_the_completed_check_to_the_reference_checks()
    {
        var (app, database) = await StartAsync(new VisibleProject(IsCompleted: true, Executive: true));
        await using var _ = app;
        var token = TestTokens.Create(role: Executive, permissions: [("equipment", "VCEAF")]);

        // The stand-in database knows no machine and no supplier.
        var response = await Send(app, "POST", "/api/projects/1/equipment-costs", token, CostBody("Rental", "Credit", supplierId: 4));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(["equipmentId", "supplierId"], (await ErrorFields(response)).Order());
        Assert.Contains(database.Commands, sql => sql.Contains("[fleet].[Equipment]", StringComparison.Ordinal));
        Assert.Contains(database.Commands, sql => sql.Contains("[projects].[Supplier]", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("POST", "/api/projects/1/equipment-costs")]
    [InlineData("PUT", "/api/projects/1/equipment-costs/2")]
    public async Task A_work_item_id_that_is_not_valid_is_refused_before_any_database_work(string method, string path)
    {
        var (app, database) = await StartAsync(new VisibleProject(IsCompleted: false, Executive: true));
        await using var _ = app;
        var token = TestTokens.Create(role: Manager, permissions: [("equipment", "VE")]);

        var response = await Send(app, method, path, token, new
        {
            equipmentId = 3, costDate = "2026-01-15", type = "Fuel", liters = 182.5m, pricePerLiter = 15.25m, channel = "Custody",
            projectItemId = 0, rowVersion = RowVersion,
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(["projectItemId"], await ErrorFields(response));
        Assert.Empty(database.Commands);
    }

    [Fact]
    public async Task A_work_item_that_is_not_on_the_project_is_a_form_error_asked_of_projects_in_sql()
    {
        var (app, database) = await StartAsync(new VisibleProject(IsCompleted: false, Executive: false));
        await using var _ = app;
        var token = TestTokens.Create(role: Manager, permissions: [("equipment", "VE")]);

        // The stand-in database knows no machine and no work item: the item of another project looks the same.
        var response = await Send(app, "POST", "/api/projects/1/equipment-costs", token, new
        {
            equipmentId = 3, costDate = "2026-01-15", type = "Fuel", liters = 182.5m, pricePerLiter = 15.25m, channel = "Custody", projectItemId = 9,
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(["equipmentId", "projectItemId"], (await ErrorFields(response)).Order());
        var lookup = Assert.Single(database.Commands, sql => sql.Contains("[projects].[ProjectItem]", StringComparison.Ordinal));
        Assert.Contains("[ProjectId] = @", lookup);
    }

    [Fact]
    public async Task Assigning_a_machine_that_is_not_in_the_register_answers_400_before_any_lock()
    {
        var (app, database) = await StartAsync(new VisibleProject(IsCompleted: false, Executive: false));
        await using var _ = app;
        var token = TestTokens.Create(role: Manager, permissions: [("equipment", "VE")]);

        var response = await Send(app, "POST", "/api/projects/1/equipment", token, ValidBody("POST", "/api/projects/1/equipment"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(["equipmentId"], await ErrorFields(response));
        Assert.DoesNotContain(database.Commands, sql => sql.Contains("sp_getapplock", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Records_of_a_project_are_read_with_the_project_id_in_the_sql()
    {
        var (app, database) = await StartAsync(new VisibleProject(IsCompleted: false, Executive: true));
        await using var _ = app;
        var token = TestTokens.Create(role: Executive, permissions: [("equipment", "VCEAF")]);

        var costs = await Send(app, "GET", "/api/projects/1/equipment-costs?type=Fuel&status=Approved&equipmentId=3&from=2026-01-01&to=2026-12-31", token);
        var summary = await Send(app, "GET", "/api/projects/1/equipment-summary", token);
        var machines = await Send(app, "GET", "/api/projects/1/equipment?includeEnded=true", token);
        var missingCost = await Send(app, "GET", "/api/projects/1/equipment-costs/2", token);

        Assert.Equal(HttpStatusCode.OK, costs.StatusCode);
        Assert.Equal(HttpStatusCode.OK, summary.StatusCode);
        Assert.Equal(HttpStatusCode.OK, machines.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missingCost.StatusCode);

        var body = await Json(summary);
        Assert.Equal(0m, body.GetProperty("toDate").GetProperty("total").GetDecimal());
        Assert.Equal(0, body.GetProperty("pendingReviewCount").GetInt32());
        Assert.Empty(body.GetProperty("machines").EnumerateArray());

        Assert.All(
            database.Commands.Where(sql => sql.Contains("[fleet].[EquipmentCost]", StringComparison.Ordinal)
                                           || sql.Contains("[fleet].[EquipmentAssignment]", StringComparison.Ordinal)),
            sql => Assert.Contains("[ProjectId] = @", sql));
    }

    [Fact]
    public async Task Without_see_money_the_cost_list_is_limited_to_the_callers_own_records_in_sql()
    {
        var (app, database) = await StartAsync(new VisibleProject(IsCompleted: false, Executive: false));
        await using var _ = app;
        var token = TestTokens.Create(userId: 42, role: Manager, permissions: [("equipment", "VEA")]);

        var response = await Send(app, "GET", "/api/projects/1/equipment-costs", token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var count = Assert.Single(database.Commands, sql => sql.TrimStart().StartsWith("SELECT COUNT(*)", StringComparison.Ordinal));
        Assert.Contains("[CreatedBy] = @", count);
    }

    [Fact]
    public async Task Register_search_text_is_sent_as_a_parameter_never_inside_the_sql()
    {
        var (app, database) = await StartAsync();
        await using var _ = app;
        var token = TestTokens.Create(role: "engineer", permissions: [("equipment", "V")]);

        var response = await Send(app, "GET", "/api/equipment?search=x'%20OR%201=1--&category=heavy&ownership=rented&available=true", token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotEmpty(database.Commands);
        Assert.All(database.Commands, sql => Assert.DoesNotContain("OR 1=1", sql));
    }

    [Fact]
    public async Task Equipment_fuel_and_rental_can_not_be_recorded_as_a_project_expense()
    {
        // No double counting: the expense form of the Projects module has no equipment, fuel or rental category,
        // so equipment costs can only be recorded here.
        await using var app = await TestApplication.StartAsync();
        var token = TestTokens.Create(role: "engineer", permissions: [("projects", "VC")]);

        foreach (var category in new[] { "Fuel", "Equipment", "EquipmentRental", "Rental", "Maintenance" })
        {
            var response = await Send(app, "POST", "/api/projects/1/expenses", token, new
            {
                kind = "Expense",
                expenseDate = "2026-01-15",
                category,
                description = "Diesel for the excavator",
                amount = 450,
                channel = "Custody",
            });

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(["category"], await ErrorFields(response));
        }
    }

    [Theory]
    [InlineData("/api/equipment?category=Cars", "category")]
    [InlineData("/api/equipment?ownership=Leased", "ownership")]
    [InlineData("/api/equipment?status=Assigned", "status")]
    [InlineData("/api/equipment?pageSize=101", "pageSize")]
    [InlineData("/api/projects/1/equipment?page=0", "page")]
    [InlineData("/api/projects/1/equipment-costs?type=Purchase", "type")]
    [InlineData("/api/projects/1/equipment-costs?status=Paid", "status")]
    [InlineData("/api/projects/1/equipment-costs?equipmentId=0", "equipmentId")]
    [InlineData("/api/projects/1/equipment-costs?from=2026-13-01", "from")]
    [InlineData("/api/projects/1/equipment-costs?from=2026-02-01&to=2026-01-01", "to")]
    public async Task List_parameters_are_validated(string path, string field)
    {
        await using var app = await TestApplication.StartAsync();
        var token = TestTokens.Create(role: Executive, permissions: [("equipment", "VCEAF")]);

        var response = await Send(app, "GET", path, token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(field, await ErrorFields(response));
    }

    [Fact]
    public async Task A_rental_form_reports_every_failing_field_before_any_database_work()
    {
        var (app, database) = await StartAsync();
        await using var _ = app;
        var token = TestTokens.Create(role: Manager, permissions: [("equipment", "VCE")]);

        var response = await Send(app, "POST", "/api/projects/1/equipment-rentals", token, new
        {
            idempotencyKey = Guid.NewGuid(),
            equipmentId = 3,
            supplierId = 4,
            rateBasis = "Week",
            rate = 0,
            startDate = "2999-01-05",
            expectedEndDate = "2999-01-01",
            agreedQuantity = -3,
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(["agreedQuantity", "expectedEndDate", "rate", "rateBasis", "startDate"], (await ErrorFields(response)).Order());
        Assert.Empty(database.Commands);
    }

    [Fact]
    public async Task Registering_a_new_machine_while_renting_it_needs_equipment_create()
    {
        await using var app = await TestApplication.StartAsync();
        var token = TestTokens.Create(role: Manager, permissions: [("equipment", "VEAF")]);

        var response = await Send(app, "POST", "/api/projects/1/equipment-rentals", token, new
        {
            idempotencyKey = Guid.NewGuid(),
            newEquipment = new { assetNo = "MX-9", nameAr = "خلاطة", nameEn = "Mixer", category = "Medium", typeName = "Concrete mixer" },
            supplierId = 4, rateBasis = "Day", rate = 2000, startDate = "2026-01-01", expectedEndDate = "2026-01-03", agreedQuantity = 3,
        });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_rental_cost_names_an_agreement_only_as_a_rental_and_a_lump_sum_is_never_price_checked()
    {
        var (app, database) = await StartAsync();
        await using var _ = app;
        var token = TestTokens.Create(role: Manager, permissions: [("equipment", "VE")]);

        var fuelOnAgreement = await Send(app, "POST", "/api/projects/1/equipment-costs", token, new
        {
            equipmentId = 3, costDate = "2026-01-15", type = "Fuel", liters = 40, pricePerLiter = 15.25m, channel = "Custody", rentalAgreementId = 2,
        });
        var lumpPriced = await Send(app, "POST", "/api/projects/1/equipment-costs", token, new
        {
            equipmentId = 3, costDate = "2026-01-15", type = "Maintenance", basis = "Lump", amount = 900, description = "Hydraulic hose", channel = "Custody", priceItemId = 7,
        });

        Assert.Equal(["rentalAgreementId"], await ErrorFields(fuelOnAgreement));
        Assert.Equal(["priceItemId"], await ErrorFields(lumpPriced));
        Assert.Empty(database.Commands);
    }

    /// <summary>A body that passes validation for each endpoint, so tests reach the checks after it.</summary>
    internal static object? ValidBody(string method, string path)
    {
        if (method == "GET")
        {
            return null;
        }

        if (path.EndsWith("/item", StringComparison.Ordinal))
        {
            return new { projectItemId = 5, rowVersion = RowVersion };
        }

        // A review decision of the three stages: a note (needed to reject or return) and the row version.
        if (path.Contains("/registration/", StringComparison.Ordinal)
            || (path.Contains("/usage/", StringComparison.Ordinal) && path.EndsWith("/return", StringComparison.Ordinal)))
        {
            return new { note = "Not as agreed", rowVersion = RowVersion };
        }

        if (method == "PUT" && path.Contains("/usage/", StringComparison.Ordinal))
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");
            return new { workDate = today, quantity = 1m, rate = 900m, priceItemId = 7, rowVersion = RowVersion };
        }

        if (path.StartsWith("/api/equipment-owners", StringComparison.Ordinal))
        {
            if (path.EndsWith("/payment-requests", StringComparison.Ordinal))
            {
                return new { idempotencyKey = Guid.NewGuid(), amount = 1000m, method = "Cash", paymentDate = "2026-01-20", funding = "Treasury" };
            }

            return path.EndsWith("/void", StringComparison.Ordinal)
                ? new { reason = "Entered twice", rowVersion = RowVersion }
                : new { name = "Al Amal Equipment Rental", phone = "01000000000", isActive = true, rowVersion = RowVersion };
        }

        if (path.StartsWith("/api/rented-equipment", StringComparison.Ordinal))
        {
            return new
            {
                nameAr = "جرار", nameEn = "Tractor", category = "Medium", typeName = "Tractor", ownerId = 1, defaultPricingMethod = "Day",
                defaultRate = 250m, isGeneric = true, isActive = true, rowVersion = RowVersion,
            };
        }

        if (path.Contains("/equipment-rentals/", StringComparison.Ordinal))
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");
            if (path.EndsWith("/usage", StringComparison.Ordinal))
            {
                return new { idempotencyKey = Guid.NewGuid(), workDate = today, quantity = 1m };
            }

            if (path.EndsWith("/fuel", StringComparison.Ordinal))
            {
                return new { idempotencyKey = Guid.NewGuid(), fuelDate = today, liters = 50m, pricePerLiter = 10m, paidBy = "Owner", includedInRate = false };
            }

            if (path.EndsWith("/deductions", StringComparison.Ordinal))
            {
                return new { idempotencyKey = Guid.NewGuid(), deductionDate = today, amount = 100m, reason = "Idle half a day" };
            }

            if (path.EndsWith("/reverse", StringComparison.Ordinal))
            {
                return new { note = "Entered on the wrong rental", rowVersion = RowVersion };
            }
        }

        if (path.Contains("/equipment-requests", StringComparison.Ordinal))
        {
            if (path.EndsWith("/equipment-requests", StringComparison.Ordinal) || method == "PUT")
            {
                return new
                {
                    idempotencyKey = Guid.NewGuid(), kind = "CompanyEquipment", equipmentId = 3, projectItemId = 5,
                    startDate = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd"), rowVersion = RowVersion,
                };
            }

            return new { note = "Agreed", assetNo = "EX-1", rowVersion = RowVersion };
        }

        if (path.Contains("/equipment-rentals", StringComparison.Ordinal))
        {
            if (path.EndsWith("/extensions", StringComparison.Ordinal))
            {
                return new { idempotencyKey = Guid.NewGuid(), newExpectedEndDate = "2026-01-04", additionalQuantity = 1, reason = "Pouring took a day longer" };
            }

            if (path.EndsWith("/charges", StringComparison.Ordinal))
            {
                return new { idempotencyKey = Guid.NewGuid(), amount = 750, reason = "Transport back to the lessor's yard" };
            }

            if (path.EndsWith("/return", StringComparison.Ordinal))
            {
                return new { actualReturnDate = "2026-01-04", actualReturnTime = "17:30", condition = "Good", rowVersion = RowVersion };
            }

            if (path.EndsWith("/approve", StringComparison.Ordinal) || path.EndsWith("/reject", StringComparison.Ordinal))
            {
                return new { note = "Agreed with the lessor", rowVersion = RowVersion };
            }

            return RentalAgreementBody();
        }

        if (path.EndsWith("/adjustments", StringComparison.Ordinal))
        {
            return new { amount = -100m, reason = "Fuel invoice counted twice" };
        }

        if (path.EndsWith("/payment/void", StringComparison.Ordinal))
        {
            return new { reason = "Entered twice", rowVersion = RowVersion };
        }

        if (path.EndsWith("/payment", StringComparison.Ordinal))
        {
            return new { paidOn = "2026-01-20", method = "BankTransfer", reference = "TRF-1", rowVersion = RowVersion };
        }

        if (path.EndsWith("/approve", StringComparison.Ordinal) || path.EndsWith("/return", StringComparison.Ordinal)
            || path.EndsWith("/reject", StringComparison.Ordinal))
        {
            return new { note = "Attach the fuel receipt", rowVersion = RowVersion };
        }

        if (path.Contains("/equipment-costs", StringComparison.Ordinal))
        {
            // Fixing a cost also sends the rowVersion of the last read.
            return method == "PUT"
                ? new { equipmentId = 3, costDate = "2026-01-15", type = "Fuel", liters = 182.5m, pricePerLiter = 15.25m, channel = "Custody", rowVersion = RowVersion }
                : CostBody("Fuel", "Custody", supplierId: null);
        }

        if (path.EndsWith("/end", StringComparison.Ordinal))
        {
            return new { endDate = "2026-01-20", rowVersion = RowVersion };
        }

        if (path.StartsWith("/api/projects/", StringComparison.Ordinal))
        {
            return new { equipmentId = 3, operatorName = "Hany Wagdy", startDate = "2026-01-05" };
        }

        if (path.EndsWith("/rentals", StringComparison.Ordinal))
        {
            return RentalBody();
        }

        return EquipmentBody("Owned", rental: null);
    }

    private static object CostBody(string type, string channel, int? supplierId) => type == "Fuel"
        ? new { equipmentId = 3, costDate = "2026-01-15", type, liters = 182.5m, pricePerLiter = 15.25m, channel, supplierId }
        : new { equipmentId = 3, costDate = "2026-01-15", type, basis = "Day", quantity = 15, rate = 3500, description = "Rental 1-15 Jan", channel, supplierId };

    /// <summary>A concrete mixer rented for three days at EGP 2,000 per day (illustrative figures).</summary>
    internal static object RentalAgreementBody() => new
    {
        idempotencyKey = Guid.NewGuid(),
        equipmentId = 3,
        supplierId = 4,
        contractNo = "RC-2026-118",
        rateBasis = "Day",
        rate = 2000,
        startDate = "2026-01-01",
        expectedEndDate = "2026-01-03",
        agreedQuantity = 3,
        projectItemId = 5,
    };

    private static object RentalBody() => new { supplierId = 4, rateBasis = "Day", rate = 3500, startDate = "2026-01-01" };

    private static object EquipmentBody(string ownership, object? rental) => new
    {
        assetNo = "ex-104",
        nameAr = "حفار EX-104",
        nameEn = "Excavator EX-104",
        category = "Heavy",
        typeName = "Excavator",
        serialNo = "CAT320-2019-7741",
        ownership,
        condition = "Good",
        rental,
        rowVersion = RowVersion,
    };

    private static async Task<(TestApplication App, StandInDatabase Database)> StartAsync(IProjectAccess? access = null)
    {
        var database = new StandInDatabase();
        var app = await TestApplication.StartAsync(configureBuilder: builder =>
        {
            database.AddTo(builder);
            if (access is not null)
            {
                builder.Services.AddScoped(_ => access);
            }
        });
        return (app, database);
    }

    /// <summary>Says every project is visible, so tests reach the rules that come after the scope check.</summary>
    private sealed record VisibleProject(bool IsCompleted, bool Executive) : IProjectAccess
    {
        public Task<ProjectAccessInfo?> FindVisibleAsync(ClaimsPrincipal caller, int projectId, CancellationToken cancellationToken) =>
            Task.FromResult<ProjectAccessInfo?>(new ProjectAccessInfo(projectId, "P-1", "مشروع", "Project", IsCompleted, null, Executive));
    }
}
