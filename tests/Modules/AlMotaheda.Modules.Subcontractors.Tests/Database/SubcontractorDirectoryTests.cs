using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;

namespace AlMotaheda.Modules.Subcontractors.Tests.Database;

/// <summary>
/// The quick-access directory: one row per company whatever the projects, found by name, phone or number, with the
/// projects it works on among the caller's own and, for whoever sees money, its account over those projects only.
/// A project the caller doesn't see never tells who works there.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class SubcontractorDirectoryTests(SqlServerFixture database)
{
    private static async Task EntryAsync(ProjectsApi api, Session session, int projectId, int subcontractorId, decimal amount)
    {
        var response = await api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/subcontractor-work", session, new
        {
            subcontractorId, workDate = "2026-03-10", description = "توريد عمال", pricingMethod = "FixedAmount", agreedAmount = amount, idempotencyKey = Guid.NewGuid().ToString(),
        });
        await EnsureStatus(response, HttpStatusCode.Created);
    }

    private static async Task<JsonElement> DirectoryAsync(ProjectsApi api, Session session, string query)
    {
        var response = await api.SendAsync(HttpMethod.Get, $"/api/subcontractors/directory?{query}", session);
        await EnsureStatus(response, HttpStatusCode.OK);
        return await Json(response);
    }

    [DatabaseFact]
    public async Task The_directory_finds_a_company_once_with_its_projects_and_money_in_the_callers_scope()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var executive = await api.SignInExecutiveAsync();
        var (managerId, _) = await api.CreateSignedInUserAsync(executive, "manager");
        var (engineerId, engineer) = await api.CreateSignedInUserAsync(executive, "engineer");
        var projectId = (await api.CreateProjectAsync(executive, "SUB-DIR-001", managerId, siteEngineers: [engineerId])).Id();
        var other = (await api.CreateProjectAsync(executive, "SUB-DIR-002", managerId)).Id();
        var cast = (Executive: executive, Engineer: engineer, ProjectId: projectId);
        var toto = await api.CreateCompanyAsync(cast.Executive, "Toto Works");
        var idle = await api.CreateCompanyAsync(cast.Executive, "Idle Builders");
        await EntryAsync(api, cast.Executive, cast.ProjectId, toto, 1_000m);
        await EntryAsync(api, cast.Executive, other, toto, 2_000m);

        // The Executive: one row for the company, both projects, the account over both.
        var all = await DirectoryAsync(api, cast.Executive, "search=Toto");
        var row = Assert.Single(all.GetProperty("items").EnumerateArray());
        Assert.Equal(toto, row.GetProperty("company").GetProperty("id").GetInt32());
        Assert.Equal(2, row.GetProperty("activeProjectCount").GetInt32());
        Assert.Equal((3_000m, 0m, 3_000m), (row.GetProperty("money").Money("executed"), row.GetProperty("money").Money("paidTotal"), row.GetProperty("money").Money("outstandingWork")));

        // Found by phone and by its number too; an inactive filter finds none of these.
        Assert.Equal(2, (await DirectoryAsync(api, cast.Executive, "search=733")).GetProperty("totalCount").GetInt32());
        Assert.Equal(idle, Assert.Single((await DirectoryAsync(api, cast.Executive, $"search=%23{idle}")).GetProperty("items").EnumerateArray()).GetProperty("company").GetProperty("id").GetInt32());
        Assert.Equal(0, (await DirectoryAsync(api, cast.Executive, "status=Inactive")).GetProperty("totalCount").GetInt32());

        // The site engineer: only their project is listed, and money (if they see it) counts only their project.
        var mine = Assert.Single((await DirectoryAsync(api, cast.Engineer, "search=Toto")).GetProperty("items").EnumerateArray());
        Assert.Equal(cast.ProjectId, Assert.Single(mine.GetProperty("projects").EnumerateArray()).GetProperty("projectId").GetInt32());
        if (mine.GetProperty("money").ValueKind != JsonValueKind.Null)
        {
            Assert.Equal(1_000m, mine.GetProperty("money").Money("executed"));
        }

        // Filtered by project: their own lists the company; a project they don't see lists nothing.
        Assert.Equal(toto, Assert.Single((await DirectoryAsync(api, cast.Engineer, $"projectId={cast.ProjectId}")).GetProperty("items").EnumerateArray())
            .GetProperty("company").GetProperty("id").GetInt32());
        Assert.Equal(0, (await DirectoryAsync(api, cast.Engineer, $"projectId={other}")).GetProperty("totalCount").GetInt32());

        // Without subcontractors View the directory is closed, and a bad filter is a 400.
        var (_, driver) = await api.CreateSignedInUserAsync(cast.Executive, "staff");
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Get, "/api/subcontractors/directory", driver)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Get, "/api/subcontractors/directory?status=Gone", cast.Executive)).StatusCode);
    }
}
