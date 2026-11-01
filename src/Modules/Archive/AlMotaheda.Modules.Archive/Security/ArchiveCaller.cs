using System.Security.Claims;
using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.Modules.Archive.Data;

namespace AlMotaheda.Modules.Archive.Security;

/// <summary>The signed-in caller, as read from the access token, with the archive's permission rules.</summary>
/// <remarks>
/// The archive has no permission module of its own (decision A1): it uses <c>projects</c>. Which projects the caller
/// may open is not in the token; it is asked from the Projects module on every request (<c>IProjectAccess</c>).
/// </remarks>
internal sealed class ArchiveCaller
{
    /// <summary>The permission module the archive checks.</summary>
    public const string Module = "projects";

    private readonly ClaimsPrincipal _principal;

    private ArchiveCaller(ClaimsPrincipal principal, int userId)
    {
        _principal = principal;
        UserId = userId;
    }

    public int UserId { get; }

    public bool Can(PermissionAction action) => _principal.HasPermission(Module, action);

    /// <summary>Upload needs projects Create or projects Edit.</summary>
    public bool CanUpload => Can(PermissionAction.Create) || Can(PermissionAction.Edit);

    /// <summary>
    /// Filing the proof of a payment (linked to its payment request): whoever asks for or pays out payments, an
    /// accountant included, without projects Create.
    /// </summary>
    public bool CanFilePaymentProof =>
        _principal.HasPermission("payments", PermissionAction.Create) || _principal.HasPermission("payments", PermissionAction.Approve)
        || _principal.HasPermission("finance", PermissionAction.Edit);

    /// <summary>
    /// Changing or deleting a document: anyone with projects Edit, or the person who uploaded it while they still
    /// may upload. Someone whose upload permission was taken away can no longer change what they uploaded.
    /// </summary>
    public bool CanChange(int uploadedBy) => Can(PermissionAction.Edit) || (uploadedBy == UserId && CanUpload);

    /// <summary>
    /// Client payment certificates are income: their documents (category <see cref="DocumentCategory.PaymentCertificate"/>
    /// or linked to a <see cref="LinkedEntityType.ClientCertificate"/>) are seen only with income See money, like the
    /// certificates themselves. Everyone else gets 404 for them, exactly as for a document that doesn't exist.
    /// </summary>
    public bool SeesIncome => _principal.HasPermission(IncomeModule, PermissionAction.SeeMoney);

    /// <summary>The permission module that guards client income.</summary>
    public const string IncomeModule = "income";

    /// <summary>False when the caller would create or keep a certificate document they may not see.</summary>
    public bool MayHold(DocumentCategory category, IEnumerable<LinkedEntityType> links) =>
        SeesIncome || (category != DocumentCategory.PaymentCertificate && !links.Contains(LinkedEntityType.ClientCertificate));

    /// <summary>The caller, or <c>null</c> for a token without a user id (never issued by Access).</summary>
    public static ArchiveCaller? From(ClaimsPrincipal principal) =>
        principal.GetUserId() is { } userId ? new ArchiveCaller(principal, userId) : null;
}
