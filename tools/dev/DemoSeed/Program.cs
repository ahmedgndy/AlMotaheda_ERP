using System.Security.Cryptography;
using AlMotaheda.DemoSeed;

// Development-only demo data. Run with the demo API up (tools/dev/run-demo-api.sh), then:
//
//   tools/dev/seed-demo.sh
//
// Every step looks for what it would create first (by e-mail, code, plate, idempotency key or a "[DEMO …]" marker),
// so running it again creates nothing twice and never deletes or resets anything. It refuses any API that is not on
// this machine.

var root = FindRoot();
// DEMO_ENV_FILE picks another demo environment (default .local/demo.env), so several local demo databases can live side by side.
var env = EnvFile.Read(Environment.GetEnvironmentVariable("DEMO_ENV_FILE") is { Length: > 0 } envFile ? envFile : Path.Combine(root, ".local", "demo.env"));
var baseUrl = env.GetValueOrDefault("ASPNETCORE_URLS", "https://localhost:7200").Split(';')[0];
if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri) || !(baseUri.IsLoopback || baseUri.Host == "localhost"))
{
    Console.Error.WriteLine($"Refusing: the demo seed only talks to an API on this machine (got {baseUrl}).");
    return 1;
}

// --personas: the persona development data set (two projects, ten accounts). --five: exactly five accounts
// (Executive, Manager, Engineer, Accountant, Driver), the Executive being the API's bootstrap account. Their accounts
// file must be outside the repository (--accounts-file), so the passwords never sit in a working tree.
var five = args.Contains("--five");
var personas = args.Contains("--personas") && !five;
if (five)
{
    Cast.UseFiveAccounts();
    if (!string.Equals(env.GetValueOrDefault("Access__Bootstrap__Email"), Cast.Ceo.Email, StringComparison.OrdinalIgnoreCase))
    {
        Console.Error.WriteLine($"Refusing: --five makes the bootstrap account the demo Executive, so Access__Bootstrap__Email must be {Cast.Ceo.Email} (a sixth account would exist otherwise).");
        return 1;
    }
}

var accountsFile = Path.Combine(root, ".local", "demo-accounts.env");
if (personas || five)
{
    var index = Array.IndexOf(args, "--accounts-file");
    if (index < 0 || index + 1 >= args.Length)
    {
        Console.Error.WriteLine($"{(five ? "--five" : "--personas")} needs --accounts-file <path outside the repository>.");
        return 1;
    }

    accountsFile = Path.GetFullPath(args[index + 1]);
    if (accountsFile.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
    {
        Console.Error.WriteLine($"Refusing: the persona accounts file must be outside the repository (got {accountsFile}).");
        return 1;
    }
}

var accounts = EnvFile.Read(accountsFile);
if (!accounts.ContainsKey("DEMO_PASSWORD"))
{
    // One development-only password for every demo account, made once and kept for this machine.
    accounts["DEMO_PASSWORD"] = $"Demo-{Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant()}-2026";
    EnvFile.Write(accountsFile, accounts, "Development-only passwords of the demo accounts (git-ignored). Keep this file to keep signing in.");
}

var http = new HttpClient { BaseAddress = baseUri, Timeout = TimeSpan.FromMinutes(5) };
var health = await http.GetAsync("/health");
if (!health.IsSuccessStatusCode)
{
    Console.Error.WriteLine($"The API at {baseUri} is not healthy ({(int)health.StatusCode}). Start it with tools/dev/run-demo-api.sh.");
    return 1;
}

var demo = new Demo(http, env, accounts, accountsFile, DateOnly.FromDateTime(DateTime.Today), personas, five);
try
{
    if (five)
    {
        await demo.RunFiveAsync();
    }
    else if (personas)
    {
        await demo.RunPersonasAsync();
    }
    else
    {
        await demo.RunAsync();
    }
}
catch (ApiError error)
{
    Console.Error.WriteLine($"\nStopped: {error.Message}");
    return 2;
}

Console.WriteLine($"\nDone: {Log.Created} created, {Log.Reused} already there. Accounts: {(personas || five ? accountsFile : ".local/demo-credentials.md")}");
return 0;

static string FindRoot()
{
    var directory = new DirectoryInfo(AppContext.BaseDirectory);
    while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AlMotahedaERP.slnx")))
    {
        directory = directory.Parent;
    }

    return directory?.FullName ?? throw new InvalidOperationException("Run from inside the repository.");
}

internal static class EnvFile
{
    public static Dictionary<string, string> Read(string path)
    {
        var values = new Dictionary<string, string>();
        if (!File.Exists(path))
        {
            return values;
        }

        foreach (var line in File.ReadAllLines(path))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || !trimmed.Contains('='))
            {
                continue;
            }

            var index = trimmed.IndexOf('=');
            values[trimmed[..index]] = trimmed[(index + 1)..].Trim('\'', '"');
        }

        return values;
    }

    public static void Write(string path, IReadOnlyDictionary<string, string> values, string header)
    {
        var lines = new List<string> { $"# {header}" };
        lines.AddRange(values.Select(pair => $"{pair.Key}='{pair.Value}'"));
        File.WriteAllLines(path, lines);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
}
