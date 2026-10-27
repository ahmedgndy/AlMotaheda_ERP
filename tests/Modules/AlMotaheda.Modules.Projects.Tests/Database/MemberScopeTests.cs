using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using Microsoft.EntityFrameworkCore;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;

namespace AlMotaheda.Modules.Projects.Tests.Database;

/// <summary>
/// A membership limited to some module actions (19-permissions.md): the project shows in the member's list, but every
/// other module of it, and every other project, answers 404, through the same check every module uses.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class MemberScopeTests(SqlServerFixture database)
{
    [DatabaseFact]
    public async Task A_member_limited_to_subcontractors_reaches_nothing_else_of_the_project_or_other_projects()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var executive = await api.SignInExecutiveAsync();
        var (engineer, session) = await api.CreateSignedInUserAsync(executive, "engineer");
        var projectA = (await api.CreateProjectAsync(executive, "SCP-A01", executive.UserId, siteEngineers: [engineer])).GetProperty("id").GetInt32();
        var projectB = (await api.CreateProjectAsync(executive, "SCP-B01", executive.UserId)).GetProperty("id").GetInt32();

        var member = (await api.MembersAsync(executive, projectA)).Single(row => row.GetProperty("userId").GetInt32() == engineer);
        var limited = await SetScopeAsync(api, executive, projectA, member, limited: true, new { subcontractors = new[] { "View" } });
        await EnsureStatus(limited, HttpStatusCode.OK);

        // The project itself still lists, with what the membership allows.
        var list = await Json(await api.SendAsync(HttpMethod.Get, "/api/projects?assignedTo=me", session));
        var listed = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Equal(projectA, listed.GetProperty("id").GetInt32());
        Assert.Equal(["View"], listed.GetProperty("myScope").GetProperty("subcontractors").EnumerateArray().Select(action => action.GetString()));
        await EnsureStatus(await api.SendAsync(HttpMethod.Get, $"/api/projects/{projectA}", session), HttpStatusCode.OK);

        // The allowed section answers; every other section of A, and anything of B, is "not found".
        await EnsureStatus(await api.SendAsync(HttpMethod.Get, $"/api/projects/{projectA}/subcontracts", session), HttpStatusCode.OK);
        foreach (var path in new[]
                 {
                     $"/api/projects/{projectA}/expenses", $"/api/projects/{projectA}/workers", $"/api/projects/{projectA}/documents",
                     $"/api/projects/{projectA}/custody", $"/api/projects/{projectB}", $"/api/projects/{projectB}/subcontracts",
                 })
        {
            var response = await api.SendAsync(HttpMethod.Get, path, session);
            Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden, $"{path}: {response.StatusCode}");
        }

        // View only: writing a subcontract on A is refused like a project the engineer can't see (the token alone
        // would allow it: the engineer's role has subcontractors Create).
        var company = await api.SendAsync(HttpMethod.Post, "/api/subcontractors", executive, new { nameAr = "شركة البناء", nameEn = "Build Co", specialty = "Civil" });
        await EnsureStatus(company, HttpStatusCode.Created);
        var create = await api.SendAsync(HttpMethod.Post, $"/api/projects/{projectA}/subcontracts", session, new
        {
            subcontractorId = (await Json(company)).GetProperty("id").GetInt32(), model = "UnitRate", value = 100_000m, retentionPercent = 0m,
            startDate = "2026-01-01", endDate = "2026-12-31", status = "Active", scope = "Concrete",
        });
        Assert.Equal(HttpStatusCode.NotFound, create.StatusCode);
        Assert.Equal(0, (await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{projectA}/subcontracts", session))).GetProperty("items").GetArrayLength());
    }

    [DatabaseFact]
    public async Task Lifting_the_limit_restores_access_at_once_and_every_change_is_audited()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var executive = await api.SignInExecutiveAsync();
        var (engineer, session) = await api.CreateSignedInUserAsync(executive, "engineer");
        var project = (await api.CreateProjectAsync(executive, "SCP-C01", executive.UserId, siteEngineers: [engineer])).GetProperty("id").GetInt32();
        var member = (await api.MembersAsync(executive, project)).Single(row => row.GetProperty("userId").GetInt32() == engineer);

        var limited = await Json(await SetScopeAsync(api, executive, project, member, limited: true, new { workers = new[] { "View", "Create" } }));
        Assert.True(limited.GetProperty("limited").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await api.SendAsync(HttpMethod.Get, $"/api/projects/{project}/expenses", session)).StatusCode);
        await EnsureStatus(await api.SendAsync(HttpMethod.Get, $"/api/projects/{project}/workers", session), HttpStatusCode.OK);

        var lifted = await api.SendAsync(HttpMethod.Put, $"/api/projects/{project}/members/{member.GetProperty("memberId").GetInt32()}/scope", executive,
            new { limited = false, rowVersion = limited.GetProperty("rowVersion").GetString() });
        await EnsureStatus(lifted, HttpStatusCode.OK);
        Assert.Equal(JsonValueKind.Null, (await Json(lifted)).GetProperty("permissions").ValueKind);

        // The same access token: membership and scope are read from the database on every request.
        await EnsureStatus(await api.SendAsync(HttpMethod.Get, $"/api/projects/{project}/expenses", session), HttpStatusCode.OK);

        // Who allowed what, and when it was removed, stays in the audit trail (added rows, then deleted rows).
        var audit = await Json(await api.SendAsync(HttpMethod.Get, "/api/audit-entries?entityType=ProjectMemberScope&pageSize=50", executive));
        var actions = audit.GetProperty("items").EnumerateArray().Select(entry => entry.GetProperty("action").GetString()).ToList();
        Assert.Equal(2, actions.Count(action => action == "Added"));
        Assert.Equal(2, actions.Count(action => action == "Deleted"));
        Assert.All(audit.GetProperty("items").EnumerateArray(), entry => Assert.Equal(executive.UserId, entry.GetProperty("userId").GetInt32()));
        var rows = await api.QueryAsync(db => db.ProjectMembers.AsNoTracking().SingleAsync(row => row.ProjectId == project && row.UserId == engineer));
        Assert.Equal(executive.UserId, rows.ScopeChangedBy);
    }

    [DatabaseFact]
    public async Task Only_an_executive_sets_a_scope_and_never_on_the_manager_or_with_unknown_modules()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var executive = await api.SignInExecutiveAsync();
        var (manager, managerSession) = await api.CreateSignedInUserAsync(executive, "manager");
        var engineer = await api.CreateUserAsync(executive, "engineer");
        var project = (await api.CreateProjectAsync(executive, "SCP-D01", manager, siteEngineers: [engineer])).GetProperty("id").GetInt32();
        var members = await api.MembersAsync(executive, project);
        var engineerRow = members.Single(row => row.GetProperty("userId").GetInt32() == engineer);
        var managerRow = members.Single(row => row.GetProperty("userId").GetInt32() == manager);

        var byManager = await SetScopeAsync(api, managerSession, project, engineerRow, limited: true, new { workers = new[] { "View" } });
        var onManager = await SetScopeAsync(api, executive, project, managerRow, limited: true, new { workers = new[] { "View" } });
        var unknown = await SetScopeAsync(api, executive, project, engineerRow, limited: true, new Dictionary<string, string[]> { ["nope"] = ["View"], ["workers"] = ["Fly"] });

        Assert.Equal(HttpStatusCode.Forbidden, byManager.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, onManager.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal(0, await api.QueryAsync(db => db.ProjectMemberScopes.CountAsync()));
    }

    [DatabaseFact]
    public async Task Ending_a_limited_membership_removes_access_and_keeps_its_scope_as_history()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var executive = await api.SignInExecutiveAsync();
        var (engineer, session) = await api.CreateSignedInUserAsync(executive, "engineer");
        var project = (await api.CreateProjectAsync(executive, "SCP-E01", executive.UserId, siteEngineers: [engineer])).GetProperty("id").GetInt32();
        var member = (await api.MembersAsync(executive, project)).Single(row => row.GetProperty("userId").GetInt32() == engineer);
        var limited = await Json(await SetScopeAsync(api, executive, project, member, limited: true, new { subcontractors = new[] { "View" } }));

        await EnsureStatus(await api.SendAsync(HttpMethod.Post, $"/api/projects/{project}/members/{member.GetProperty("memberId").GetInt32()}/end", executive,
            new { reason = "Moved", rowVersion = limited.GetProperty("rowVersion").GetString() }), HttpStatusCode.OK);

        Assert.Equal(HttpStatusCode.NotFound, (await api.SendAsync(HttpMethod.Get, $"/api/projects/{project}", session)).StatusCode);
        Assert.Equal(1, await api.QueryAsync(db => db.ProjectMemberScopes.CountAsync(scope => scope.MemberId == member.GetProperty("memberId").GetInt32())));
    }

    private static Task<HttpResponseMessage> SetScopeAsync(ProjectsApi api, Session session, int projectId, JsonElement member, bool limited, object permissions) =>
        api.SendAsync(HttpMethod.Put, $"/api/projects/{projectId}/members/{member.GetProperty("memberId").GetInt32()}/scope", session,
            new { limited, permissions, rowVersion = member.GetProperty("rowVersion").GetString() });
}
