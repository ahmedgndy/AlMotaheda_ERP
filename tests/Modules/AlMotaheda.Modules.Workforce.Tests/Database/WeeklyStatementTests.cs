using System.Net;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database;
using AlMotaheda.Modules.Workforce.Common;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;
using static AlMotaheda.Modules.Workforce.Tests.Database.WorkforceApi;

namespace AlMotaheda.Modules.Workforce.Tests.Database;

/// <summary>
/// The weekly per-worker statement of the engineer workspace on SQL Server (17-engineer-workspace.md): only approved
/// days are pay; a worker approved 120 and paid 100 still has 20 to receive; «دفع الفلوس» is offered only to whoever may
/// pay (payments Create), and the server refuses everyone else.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class WeeklyStatementTests(SqlServerFixture database)
{
    [DatabaseFact]
    public async Task A_worker_approved_120_and_paid_100_has_20_left_and_unapproved_days_are_not_pay()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("ENG-WEEK-001");
        var concrete = await api.CreateItemAsync(cast.Manager, cast.ProjectId, "Concrete works", "Concrete");
        var worker = await api.HireAsync(cast.Executive, cast.ProjectId, Mason, "Helper", dailyRate: 120m);
        var other = await api.HireAsync(cast.Executive, cast.ProjectId, Mason, "Second helper", dailyRate: 150m);

        // One approved day of 120, and one more day of the same week only submitted (not pay yet).
        var day = api.Today().AddDays(-1);
        var week = WorkWeek.Of(day, DayOfWeek.Saturday);
        var waitingDay = day == week.From ? day.AddDays(1) : day.AddDays(-1);
        await api.RecordApprovedSheetAsync(cast, cast.ProjectId, day, Line(worker, allocations: [(concrete, 1m)]));
        await EnsureStatus(await api.RecordSheetAsync(cast.Engineer, cast.ProjectId, waitingDay, submit: true, Line(other, allocations: [(concrete, 1m)])), HttpStatusCode.Created);

        // «دفع الفلوس»: the accountant pays 100 of the 120 (a Finance request the Executive pays).
        var engineerView = await StatementAsync(api, cast.Engineer, cast.ProjectId, day);
        Assert.False(engineerView.GetProperty("canPay").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await api.PayAsync(cast.Engineer, worker, 100m)).StatusCode);
        await api.PaidAsync(cast.Accountant, worker, 100m);

        var statement = await StatementAsync(api, cast.Accountant, cast.ProjectId, day);
        Assert.Equal((week.From.Iso(), week.To.Iso()), (statement.GetProperty("weekFrom").GetString(), statement.GetProperty("weekTo").GetString()));
        Assert.True(statement.GetProperty("canPay").GetBoolean());
        var line = statement.GetProperty("items").EnumerateArray().Single(row => row.GetProperty("workerId").GetInt32() == worker);
        Assert.Equal((120m, 100m, 20m), (line.Money("approved"), line.Money("paid"), line.Money("remaining")));

        // The submitted day is counted apart, with no money: it is not in any total until it is approved.
        var waiting = statement.GetProperty("items").EnumerateArray().Single(row => row.GetProperty("workerId").GetInt32() == other);
        Assert.Equal((0m, 0m, 1), (waiting.Money("approved"), waiting.Money("remaining"), waiting.GetProperty("waitingLines").GetInt32()));
        Assert.Equal((120m, 100m, 20m), (statement.Money("approved"), statement.Money("paid"), statement.Money("remaining")));

        // More than what is left is refused; the last 20 is accepted.
        Assert.Equal(HttpStatusCode.Conflict, (await api.PayAsync(cast.Accountant, worker, 20.01m)).StatusCode);
        await api.PaidAsync(cast.Accountant, worker, 20m);
        var settled = (await StatementAsync(api, cast.Accountant, cast.ProjectId, day)).GetProperty("items").EnumerateArray()
            .Single(row => row.GetProperty("workerId").GetInt32() == worker);
        Assert.Equal((120m, 0m), (settled.Money("paid"), settled.Money("remaining")));
    }

    private static async Task<System.Text.Json.JsonElement> StatementAsync(ProjectsApi api, Session session, int projectId, DateOnly day)
    {
        var response = await api.SendAsync(HttpMethod.Get, $"/api/projects/{projectId}/labor/weekly-statement?weekOf={day.Iso()}", session);
        await EnsureStatus(response, HttpStatusCode.OK);
        return await Json(response);
    }
}
