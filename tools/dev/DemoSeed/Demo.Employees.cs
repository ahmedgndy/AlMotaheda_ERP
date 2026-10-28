namespace AlMotaheda.DemoSeed;

internal sealed partial class Demo
{
    /// <summary>HR departments, an employee linked to every account, and a salary structure each (the HR user's work).</summary>
    private async Task EmployeesAsync()
    {
        Log.Section("HR employees");
        var hr = HrDesk;

        var departments = List(await hr.GetAsync("/api/hr/departments")).ToList();
        var departmentIds = new Dictionary<string, int>();
        foreach (var (key, ar, en) in Cast.Departments)
        {
            var found = departments.FirstOrDefault(department => department.Str("nameEn") == en);
            if (found is null)
            {
                found = await hr.PostAsync("/api/hr/departments", new { nameAr = ar, nameEn = en, isActive = true });
                Log.New($"department {en}");
            }
            else
            {
                Log.Kept($"department {en}");
            }

            departmentIds[key] = found.Id();
        }

        var hireDate = today.AddYears(-2);
        foreach (var person in People)
        {
            if (five && person == Cast.Ceo)
            {
                // The owner-Executive is not on the payroll: without an HR account nobody may record their pay (H2), and a
                // salary sheet refuses an employee with no salary in force.
                Log.Info($"  skipped   employee {person.NameEn}: the owner-Executive is not on the payroll in the five-account set");
                continue;
            }

            var employee = (await hr.GetAsync($"/api/hr/employees?search={person.NationalId}&status=Active"))
                .Items().FirstOrDefault(item => item.Str("nationalId") == person.NationalId);
            if (employee is null)
            {
                employee = await hr.PostAsync("/api/hr/employees", new
                {
                    nameAr = person.NameAr,
                    nameEn = person.NameEn,
                    nationalId = person.NationalId,
                    phone = person.Phone,
                    email = person.Email,
                    jobTitle = person.JobTitleEn,
                    departmentId = departmentIds[person.Department],
                    kind = person.EmployeeKind,
                    hireDate = Iso(hireDate),
                    userId = UserId(person),
                    notes = $"{Marker} demo employee",
                });
                Log.New($"employee {employee.Str("employeeNo")} {person.NameEn} -> user {UserId(person)}");
            }
            else
            {
                Log.Kept($"employee {employee.Str("employeeNo")} {person.NameEn}");
            }

            _employeeIds[person.Key] = employee.Id();

            var salaries = List(await hr.GetAsync($"/api/hr/employees/{employee.Id()}/salaries")).ToList();
            if (salaries.Count == 0 && UserId(person) == hr.UserId)
            {
                // Nobody in HR records their own pay (H2): without an HR account, the Executive's salary waits for one.
                Log.Info($"  skipped   salary structure {person.NameEn}: nobody records their own pay; it needs an HR user");
            }
            else if (salaries.Count == 0)
            {
                await hr.PostAsync($"/api/hr/employees/{employee.Id()}/salaries", new
                {
                    effectiveFrom = Iso(hireDate),
                    basicSalary = person.BasicSalary,
                    fixedAllowance = person.Allowance,
                    note = $"{Marker} starting salary",
                });
                Log.New($"salary structure {person.NameEn}: {person.BasicSalary:N0} + {person.Allowance:N0}");
            }
            else
            {
                Log.Kept($"salary structure {person.NameEn}");
            }
        }
    }
}
