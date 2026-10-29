using System.Net;
using AlMotaheda.Api.Tests;
using AlMotaheda.Modules.Access.Tests;
using static AlMotaheda.Api.Tests.ApiCalls;

namespace AlMotaheda.Modules.Projects.Tests.Api.Workspace;

/// <summary>
/// <c>GET /api/petty-expenses</c> over real HTTP without SQL Server: sign-in, permission, the review queue only for
/// projects Approve, and the filters checked before any database work. The petty form itself is the expense form
/// (<c>POST /api/projects/{pid}/expenses</c>), whose rules are checked here before any save too.
/// </summary>
public sealed class PettyExpenseApiSecurityTests
{
    [Fact]
    public async Task The_list_needs_a_token_and_projects_view()
    {
        await using var app = await TestApplication.StartAsync();

        var anonymous = await Send(app, "GET", "/api/petty-expenses", token: null);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        var noView = await Send(app, "GET", "/api/petty-expenses", TestTokens.Create(role: "engineer", permissions: [("projects", "CEAF")]));
        Assert.Equal(HttpStatusCode.Forbidden, noView.StatusCode);
        Assert.Equal("forbidden", await CodeOf(noView));
    }

    [Fact]
    public async Task Only_a_reviewer_with_projects_approve_opens_the_review_queue()
    {
        await using var app = await TestApplication.StartAsync();
        var engineer = TestTokens.Create(role: "engineer", permissions: [("projects", "VC")]);

        var response = await Send(app, "GET", "/api/petty-expenses?scope=review", engineer);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("scope=everything", "scope")]
    [InlineData("category=Lab", "category")]
    [InlineData("status=Paid", "status")]
    [InlineData("projectId=0", "projectId")]
    [InlineData("from=2026-02-01&to=2026-01-01", "to")]
    public async Task Bad_filters_are_refused_before_any_query(string query, string field)
    {
        await using var app = await TestApplication.StartAsync();
        var token = TestTokens.Create(role: "accountant", permissions: [("projects", "VAF")]);

        var response = await Send(app, "GET", $"/api/petty-expenses?{query}", token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(field, (await Json(response)).GetProperty("errors").EnumerateObject().Select(error => error.Name));
    }

    [Theory]
    [InlineData("Meals", "Credit", "Lunch for the team", "channel")]
    [InlineData("PettyCash", "Custody", "tea", "description")]
    [InlineData("DrinkingWater", "Custody", "Water bottles", "amount")]
    public async Task The_petty_form_is_checked_before_any_save(string category, string channel, string description, string field)
    {
        await using var app = await TestApplication.StartAsync();
        var token = TestTokens.Create(role: "engineer", permissions: [("projects", "VC")]);

        var response = await Send(app, "POST", "/api/projects/1/expenses", token, new Dictionary<string, object?>
        {
            ["kind"] = "Expense",
            ["expenseDate"] = "2026-01-10",
            ["category"] = category,
            ["description"] = description,
            ["amount"] = field == "amount" ? 0m : 25m,
            ["channel"] = channel,
            ["supplierId"] = channel == "Credit" ? 1 : null,
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(field, (await Json(response)).GetProperty("errors").EnumerateObject().Select(error => error.Name));
    }
}
