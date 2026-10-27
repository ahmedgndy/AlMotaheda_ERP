using System.Net;
using AlMotaheda.Api.Tests;
using AlMotaheda.Modules.Access.Tests;
using static AlMotaheda.Api.Tests.ApiCalls;

namespace AlMotaheda.Modules.Projects.Tests.Api.Core;

/// <summary>
/// The client contract and client certificates over real HTTP without SQL Server: every endpoint needs a token, the
/// certificates need income View and See money, the terms are written only by an Executive or income Edit, and
/// decisions are the Executive's. These refusals happen before any database work.
/// </summary>
public sealed class ContractApiSecurityTests
{
    private const string RowVersion = "AAAAAAAAB9E=";

    public static TheoryData<string, string> Endpoints => new()
    {
        { "GET", "/api/projects/1/contract" },
        { "PUT", "/api/projects/1/contract" },
        { "GET", "/api/projects/1/contract/change-requests" },
        { "POST", "/api/projects/1/contract/change-requests" },
        { "POST", "/api/projects/1/contract-change-requests/2/approve" },
        { "POST", "/api/projects/1/contract-change-requests/2/reject" },
        { "GET", "/api/projects/1/extensions" },
        { "POST", "/api/projects/1/extensions" },
        { "POST", "/api/projects/1/extensions/2/approve" },
        { "POST", "/api/projects/1/extensions/2/reject" },
        { "GET", "/api/projects/1/client-certificates" },
        { "GET", "/api/projects/1/client-certificates/2" },
        { "POST", "/api/projects/1/client-certificates" },
        { "PUT", "/api/projects/1/client-certificates/2" },
        { "POST", "/api/projects/1/client-certificates/2/approve" },
        { "POST", "/api/projects/1/client-certificates/2/return" },
        { "POST", "/api/projects/1/client-certificates/2/reject" },
    };

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task Requests_without_a_token_get_401(string method, string path)
    {
        await using var app = await TestApplication.StartAsync();

        var response = await Send(app, method, path, token: null, new { });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("unauthenticated", await CodeOf(response));
    }

    [Theory]
    [InlineData("GET", "/api/projects/1/client-certificates")]
    [InlineData("GET", "/api/projects/1/client-certificates/2")]
    [InlineData("POST", "/api/projects/1/client-certificates")]
    [InlineData("POST", "/api/projects/1/client-certificates/2/approve")]
    public async Task Client_certificates_need_income_see_money_whatever_the_projects_permissions(string method, string path)
    {
        await using var app = await TestApplication.StartAsync();

        // A project manager by default: income View only, every projects letter. No See money on income, no certificates.
        var manager = TestTokens.Create(role: "manager", permissions: [("projects", "VCEAF"), ("income", "VCA")]);
        var noIncome = TestTokens.Create(role: "engineer", permissions: [("projects", "VCEAF")]);

        var managerResponse = await Send(app, method, path, manager, new { rowVersion = RowVersion });
        var engineerResponse = await Send(app, method, path, noIncome, new { rowVersion = RowVersion });

        Assert.Equal(HttpStatusCode.Forbidden, managerResponse.StatusCode);
        Assert.Equal("certificates_not_allowed", await CodeOf(managerResponse));
        Assert.Equal(HttpStatusCode.Forbidden, engineerResponse.StatusCode);
        Assert.Equal("forbidden", await CodeOf(engineerResponse));
    }

    [Fact]
    public async Task Only_an_executive_or_income_edit_writes_the_contract_terms()
    {
        await using var app = await TestApplication.StartAsync();
        var manager = TestTokens.Create(role: "manager", permissions: [("projects", "VCEAF"), ("income", "VCF")]);

        var response = await Send(app, "PUT", "/api/projects/1/contract", manager, new { fundingSource = "Ministry of Housing" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("contract_edit_not_allowed", await CodeOf(response));
    }

    [Theory]
    [InlineData("/api/projects/1/contract-change-requests/2/approve")]
    [InlineData("/api/projects/1/contract-change-requests/2/reject")]
    [InlineData("/api/projects/1/extensions/2/approve")]
    [InlineData("/api/projects/1/extensions/2/reject")]
    public async Task Contract_changes_and_extensions_are_decided_by_an_executive_only(string path)
    {
        await using var app = await TestApplication.StartAsync();
        var accountant = TestTokens.Create(role: "accountant", permissions: [("projects", "VCEAF"), ("income", "VCEAF")]);

        var response = await Send(app, "POST", path, accountant, new { note = "ok", rowVersion = RowVersion });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Someone_who_may_not_edit_the_project_or_record_income_cannot_ask_for_changes()
    {
        await using var app = await TestApplication.StartAsync();
        var engineer = TestTokens.Create(role: "engineer", permissions: [("projects", "VC")]);

        var change = await Send(app, "POST", "/api/projects/1/contract/change-requests", engineer, new { fundingSource = "x", reason = "y" });
        var extension = await Send(app, "POST", "/api/projects/1/extensions", engineer, new { days = 10, reason = "Rain" });

        Assert.Equal(HttpStatusCode.Forbidden, change.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, extension.StatusCode);
    }

    [Fact]
    public async Task Invalid_contract_terms_are_reported_together_before_any_database_work()
    {
        await using var app = await TestApplication.StartAsync();
        var executive = TestTokens.Create(role: "executive", permissions: [("projects", "VCEAF"), ("income", "VCEAF")]);

        var response = await Send(app, "PUT", "/api/projects/1/contract", executive, new
        {
            awardOrderValue = -5m,
            awardOrderDate = "not a date",
            durationDays = 0,
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(["awardOrderDate", "awardOrderValue", "durationDays"], (await ErrorFields(response)).Order());
    }
}
