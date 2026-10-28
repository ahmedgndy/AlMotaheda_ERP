namespace AlMotaheda.DemoSeed;

/// <summary>
/// One demo person: a sign-in account (Access) and, for everyone who works for the company, an HR employee linked to
/// it. The names are invented; the e-mail addresses use the reserved <c>.test</c> domain (RFC 2606), so nothing can
/// ever be delivered to a real person.
/// </summary>
internal sealed record Person(
    string Key,
    string Role,
    string Email,
    string NameAr,
    string NameEn,
    string JobTitleAr,
    string JobTitleEn,
    string EmployeeKind,
    string Department,
    string NationalId,
    string Phone,
    decimal BasicSalary,
    decimal Allowance);

internal static class Cast
{
    public const string Domain = "almotaheda.test";

    // Role codes as the Access module seeds them (AccessRoles).
    public static Person Ceo { get; private set; } = new("ceo", "executive", $"ceo@{Domain}",
        "كريم منصور", "Karim Mansour", "المدير التنفيذي والمدير المالي", "Chief Executive and Financial Manager",
        "OfficeEmployee", "management", "29900000000001", "01000000001", 60000, 10000);

    public static Person Deputy { get; private set; } = new("deputy", "executive", $"deputy.ceo@{Domain}",
        "سامية رشدي", "Samia Roshdy", "نائب المدير التنفيذي", "Deputy Chief Executive",
        "OfficeEmployee", "management", "29900000000002", "01000000002", 45000, 8000);

    public static Person Manager { get; private set; } = new("pm", "manager", $"pm@{Domain}",
        "محمود فتحي", "Mahmoud Fathy", "مدير مشروعات", "Project Manager",
        "Engineer", "projects", "29900000000003", "01000000003", 35000, 5000);

    public static Person Engineer { get; private set; } = new("engineer", "engineer", $"engineer@{Domain}",
        "عمر حسن", "Omar Hassan", "مهندس موقع", "Site Engineer",
        "Engineer", "projects", "29900000000004", "01000000004", 18000, 3000);

    public static Person Engineer2 { get; private set; } = new("engineer2", "engineer", $"engineer2@{Domain}",
        "يوسف عادل", "Youssef Adel", "مهندس موقع", "Site Engineer",
        "Engineer", "projects", "29900000000005", "01000000005", 17000, 3000);

    public static Person Accountant { get; private set; } = new("accountant", "accountant", $"accountant@{Domain}",
        "منى سمير", "Mona Samir", "محاسبة", "Accountant",
        "OfficeEmployee", "finance", "29900000000006", "01000000006", 16000, 2000);

    public static Person OfficeManager { get; private set; } = new("office", "office_admin", $"office@{Domain}",
        "هبة علي", "Heba Ali", "مديرة المكتب", "Office Manager",
        "OfficeEmployee", "admin", "29900000000007", "01000000007", 12000, 1500);

    public static Person Hr { get; private set; } = new("hr", "hr", $"hr@{Domain}",
        "نور إبراهيم", "Nour Ibrahim", "أخصائية موارد بشرية", "HR Specialist",
        "OfficeEmployee", "hr", "29900000000008", "01000000008", 14000, 1500);

    public static Person Purchasing { get; private set; } = new("purchasing", "purchasing", $"purchasing@{Domain}",
        "طارق سعيد", "Tarek Said", "مسؤول مشتريات", "Purchasing Officer",
        "OfficeEmployee", "procurement", "29900000000009", "01000000009", 13000, 1500);

    // Drivers have the Staff role: fuel View + Create, fleet View, custody View + Create (PermissionCatalog).
    public static Person Driver { get; private set; } = new("driver", "staff", $"driver@{Domain}",
        "سيد عبد الرحمن", "Sayed Abdelrahman", "سائق", "Driver",
        "Staff", "fleet", "29900000000010", "01000000010", 8000, 1000);

    public static Person Driver2 { get; private set; } = new("driver2", "staff", $"driver2@{Domain}",
        "أشرف كمال", "Ashraf Kamal", "سائق", "Driver",
        "Staff", "fleet", "29900000000011", "01000000011", 7500, 1000);

    public static IReadOnlyList<Person> Everyone =>
        [Ceo, Deputy, Manager, Engineer, Engineer2, Accountant, OfficeManager, Hr, Purchasing, Driver, Driver2];

    /// <summary>
    /// The development personas (<c>--personas</c>): Executive, Project Manager, Project Engineer 1 (project A), Project
    /// Engineer 2 (project B), Accountant and Office Manager, who carry the data set, plus a Deputy Executive, HR,
    /// Purchasing and a Driver so every role can be signed in to (ten accounts).
    /// </summary>
    public static IReadOnlyList<Person> Personas => [Ceo, Manager, Engineer, Engineer2, Accountant, OfficeManager, Deputy, Hr, Purchasing, Driver];

    /// <summary>The five-account set (<c>--five</c>): exactly these five sign in.</summary>
    public static IReadOnlyList<Person> Five => [Ceo, Manager, Engineer, Accountant, Driver];

    /// <summary>
    /// Switches to the five-account set (<c>--five</c>), before anything reads the cast. The five get their own
    /// <c>demo.*</c> e-mails; every other part is played by the account that holds that permission in the real role
    /// table (PermissionCatalog), never by a new account or a widened permission:
    /// Project Engineer 2 → the one engineer (site engineer on both active projects); Office Manager → the Accountant
    /// (office VCEAF; an office custody needs an office_admin holder, so the five have no office petty cash); HR, Purchasing and the Deputy → the Executive (the only role with
    /// hr and procurement Edit); the second driver → the one driver.
    /// </summary>
    public static void UseFiveAccounts()
    {
        Ceo = new("ceo", "executive", $"demo.executive@{Domain}",
            "خالد عبد العزيز", "Khaled Abdelaziz", "المدير التنفيذي", "Executive Manager",
            "OfficeEmployee", "management", "29900000300001", "01000000301", 60000, 10000);
        Manager = new("pm", "manager", $"demo.manager@{Domain}",
            "أحمد الشريف", "Ahmed El Sherif", "مدير المشروعات", "Projects Manager",
            "Engineer", "projects", "29900000300002", "01000000302", 35000, 5000);
        Engineer = new("engineer", "engineer", $"demo.engineer@{Domain}",
            "محمد عبد الحميد", "Mohamed Abdelhamid", "مهندس موقع", "Site Engineer",
            "Engineer", "projects", "29900000300003", "01000000303", 18000, 3000);
        Accountant = new("accountant", "accountant", $"demo.accountant@{Domain}",
            "سارة محمود", "Sara Mahmoud", "محاسبة", "Accountant",
            "OfficeEmployee", "finance", "29900000300004", "01000000304", 16000, 2000);
        Driver = new("driver", "staff", $"demo.driver@{Domain}",
            "حسن عبد الله", "Hassan Abdallah", "سائق", "Driver",
            "Staff", "fleet", "29900000300005", "01000000305", 8000, 1000);
        Engineer2 = Engineer;
        OfficeManager = Accountant;
        Hr = Ceo;
        Purchasing = Ceo;
        Deputy = Ceo;
        Driver2 = Driver;
    }

    /// <summary>The HR departments the employees belong to (key, Arabic, English).</summary>
    public static readonly IReadOnlyList<(string Key, string Ar, string En)> Departments =
    [
        ("management", "الإدارة العليا", "Management"),
        ("projects", "المشروعات", "Projects"),
        ("finance", "الحسابات", "Finance"),
        ("admin", "الشؤون الإدارية", "Administration"),
        ("hr", "الموارد البشرية", "Human Resources"),
        ("procurement", "المشتريات", "Procurement"),
        ("fleet", "الحركة والنقل", "Fleet and Transport"),
    ];
}
