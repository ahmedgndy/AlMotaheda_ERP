using System.Net;
using AlMotaheda.Api.Tests;
using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.Modules.Access.Tests;
using AlMotaheda.Modules.Projects.Features.DailyTransactions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using static AlMotaheda.Modules.Projects.Tests.Api.ProjectsApiSecurityTests;

namespace AlMotaheda.Modules.Projects.Tests.Api;

/// <summary>
/// The daily transactions registry against the real endpoint table (doc 24 §3): a capability whose module endpoint is
/// missing, renamed, or guarded by another permission fails here, so the hub can't route an entry anywhere but the
/// module's own endpoint.
/// </summary>
public sealed class DailyCapabilityTests
{
    [Fact]
    public async Task Every_capability_routes_to_a_mapped_post_endpoint_whose_permission_agrees()
    {
        await using var app = await TestApplication.StartAsync();
        var endpoints = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();

        Assert.Equal(DailyCapabilities.All.Count, DailyCapabilities.All.Select(capability => capability.Key).Distinct().Count());
        foreach (var capability in DailyCapabilities.All)
        {
            var endpoint = endpoints.SingleOrDefault(candidate =>
                candidate.RoutePattern.RawText == capability.Route
                && candidate.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("POST") == true);
            Assert.True(endpoint is not null, $"{capability.Key}: no POST endpoint is mapped at {capability.Route}.");

            // Where the endpoint states its permission, the registry must offer the capability on exactly that permission.
            var declared = endpoint!.Metadata.GetOrderedMetadata<PermissionRequirement>()
                .Concat(endpoint.Metadata.GetOrderedMetadata<AnyPermissionRequirement>().SelectMany(any => any.Alternatives))
                .Select(requirement => (requirement.Module, requirement.Action))
                .ToHashSet();
            if (declared.Count > 0)
            {
                Assert.True(declared.SetEquals(capability.AnyOf), $"{capability.Key}: the endpoint needs {string.Join(" or ", declared)}.");
            }

            Assert.All(capability.RouteValues, name => Assert.NotEqual("projectId", name));
        }
    }

    [Fact]
    public async Task The_capabilities_offered_follow_the_callers_permissions()
    {
        var (app, _) = await StartAsync();
        await using var __ = app;
        var engineer = TestTokens.Create(userId: 7, role: "engineer", permissions: [("projects", "VC"), ("subcontractors", "VC"), ("workers", "VC"), ("equipment", "V")]);

        var response = await Send(app, "GET", "/api/daily-transactions/capabilities", engineer);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var keys = (await Json(response)).GetProperty("items").EnumerateArray().Select(item => item.GetProperty("key").GetString()).ToList();
        Assert.Equal(
            ["workforce.attendance", "subcontractors.work", "subcontractors.payment", "suppliers.purchase", "expenses.site"],
            keys);
    }

    [Fact]
    public async Task A_site_expense_lists_the_categories_the_expense_module_takes_only_from_custody()
    {
        var (app, _) = await StartAsync();
        await using var __ = app;
        var engineer = TestTokens.Create(userId: 7, role: "engineer", permissions: [("projects", "VC")]);

        var response = await Send(app, "GET", "/api/daily-transactions/capabilities", engineer);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = (await Json(response)).GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("key").GetString()!);
        var custodyOnly = items["expenses.site"].GetProperty("custodyOnlyCategories").EnumerateArray().Select(item => item.GetString()).ToList();
        Assert.Equal(["Meals", "DrinkingWater", "Hospitality"], custodyOnly);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, items["suppliers.purchase"].GetProperty("custodyOnlyCategories").ValueKind);
    }

    private static async Task<(TestApplication App, StandInDatabase Database)> StartAsync()
    {
        var database = new StandInDatabase();
        var app = await TestApplication.StartAsync(configureBuilder: database.AddTo);
        return (app, database);
    }
}
