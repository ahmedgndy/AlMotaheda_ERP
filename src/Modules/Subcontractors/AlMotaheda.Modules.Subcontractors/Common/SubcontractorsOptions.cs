namespace AlMotaheda.Modules.Subcontractors.Common;

/// <summary>The module's settings (section <c>Subcontractors</c>).</summary>
internal sealed class SubcontractorsOptions
{
    public const string Section = "Subcontractors";

    /// <summary>
    /// <c>Required</c>: a new contract is a draft until someone else approves it, and an approved contract changes only
    /// through an Executive-approved amendment (17-engineer-workspace.md). <c>Off</c> (the code's default, so installs
    /// and tests that never set it keep their behaviour): contracts are used as soon as they are saved.
    /// <c>appsettings.json</c> ships <c>Required</c>.
    /// </summary>
    public string ContractReview { get; set; } = ContractReviewPolicies.Off;

    public bool ReviewRequired => string.Equals(ContractReview, ContractReviewPolicies.Required, StringComparison.OrdinalIgnoreCase);
}

internal static class ContractReviewPolicies
{
    public const string Off = "Off";
    public const string Required = "Required";
}
