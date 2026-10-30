using AlMotaheda.Modules.Projects.Common;
using AlMotaheda.Modules.Projects.Data;
using AlMotaheda.Modules.Projects.Data.Configurations;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Projects.Features.Suppliers;

/// <summary>The supplier form, as sent on create and on edit.</summary>
internal interface ISupplierFieldsRequest
{
    string? NameAr { get; }
    string? NameEn { get; }
    string? Kind { get; }
    string? Phone { get; }
    string? TaxNumber { get; }
    string? Notes { get; }
    string? Status { get; }

    /// <summary>What the supplier provides; required when the supplier is registered for review.</summary>
    string? SuppliedItems { get; }

    /// <summary>The project the supplier is registered for, optional.</summary>
    int? ProjectId { get; }
}

/// <summary>The supplier form after validation. One set of rules for create and edit.</summary>
internal sealed record SupplierFields(
    string NameAr,
    string NameEn,
    SupplierKind Kind,
    string? Phone,
    string? TaxNumber,
    string? Notes,
    SupplierStatus Status,
    string? SuppliedItems,
    int? ProjectId)
{
    /// <summary>The statuses a form may set. Pending review and rejected come only from the review flow.</summary>
    public static bool IsFormStatus(SupplierStatus status) => status is SupplierStatus.Active or SupplierStatus.Inactive;

    /// <param name="defaultStatus">Used when the form sends no status (create); <c>null</c> makes the status required (edit).</param>
    public static SupplierFields? Validate(ISupplierFieldsRequest request, SupplierStatus? defaultStatus, ValidationErrors errors)
    {
        var nameAr = Input.RequiredText(request.NameAr, SupplierConfiguration.NameMaxLength, errors, "nameAr", "The Arabic name");
        var nameEn = Input.RequiredText(request.NameEn, SupplierConfiguration.NameMaxLength, errors, "nameEn", "The English name");

        if (!Input.TryParseName<SupplierKind>(request.Kind, out var kind))
        {
            errors.Add("kind", $"kind must be one of: {string.Join(", ", Enum.GetNames<SupplierKind>())}.");
        }

        var phone = Input.OptionalText(request.Phone, SupplierConfiguration.PhoneMaxLength, errors, "phone", "The phone");
        var taxNumber = Input.OptionalText(request.TaxNumber, SupplierConfiguration.TaxNumberMaxLength, errors, "taxNumber", "The tax number");
        var notes = Input.OptionalText(request.Notes, SupplierConfiguration.NotesMaxLength, errors, "notes", "Notes");
        var suppliedItems = Input.OptionalText(request.SuppliedItems, SupplierConfiguration.SuppliedItemsMaxLength, errors, "suppliedItems", "The supplied items");
        if (request.ProjectId is <= 0)
        {
            errors.Add("projectId", "projectId must be a project id.");
        }

        var status = defaultStatus ?? SupplierStatus.Active;
        if (Input.Clean(request.Status) is { } statusText)
        {
            if (!Input.TryParseName(statusText, out status) || !IsFormStatus(status))
            {
                errors.Add("status", "status must be Active or Inactive.");
            }
        }
        else if (defaultStatus is null)
        {
            errors.Add("status", "status is required.");
        }

        return errors.HasErrors ? null : new SupplierFields(nameAr!, nameEn!, kind, phone, taxNumber, notes, status, suppliedItems, request.ProjectId);
    }

    /// <summary>
    /// Copies the form onto <paramref name="supplier"/>. The status is the caller's to set (see <see cref="IsFormStatus"/>);
    /// supplied items and project are kept when the form leaves them out, so older edit forms don't erase them.
    /// </summary>
    public void ApplyTo(Supplier supplier)
    {
        supplier.SuppliedItems = SuppliedItems ?? supplier.SuppliedItems;
        supplier.ProjectId = ProjectId ?? supplier.ProjectId;
        supplier.NameAr = NameAr;
        supplier.NameEn = NameEn;
        supplier.Kind = Kind;
        supplier.Phone = Phone;
        supplier.TaxNumber = TaxNumber;
        supplier.Notes = Notes;
        supplier.Status = Status;
    }
}

/// <summary>One supplier, as the list and the forms return it.</summary>
internal sealed record SupplierView(
    int Id,
    string NameAr,
    string NameEn,
    string Kind,
    string? Phone,
    string? TaxNumber,
    string? Notes,
    string Status,
    DateTime CreatedAt,
    int CreatedBy,
    DateTime? UpdatedAt,
    int? UpdatedBy,
    string RowVersion,
    string? SuppliedItems = null,
    int? ProjectId = null,
    int? ReviewedBy = null,
    DateTime? ReviewedAt = null,
    string? ReviewNote = null,
    string? ProjectCode = null,
    string? CreatedByNameAr = null,
    string? CreatedByNameEn = null,
    string? ReviewedByNameAr = null,
    string? ReviewedByNameEn = null)
{
    /// <summary>Whether it may be chosen for new records: approved and active. Pending and rejected suppliers are shown, not used.</summary>
    public bool Usable => Status == nameof(SupplierStatus.Active);

    public static SupplierView From(Supplier supplier) => new(
        supplier.Id,
        supplier.NameAr,
        supplier.NameEn,
        supplier.Kind.ToString(),
        supplier.Phone,
        supplier.TaxNumber,
        supplier.Notes,
        supplier.Status.ToString(),
        supplier.CreatedAt,
        supplier.CreatedBy,
        supplier.UpdatedAt,
        supplier.UpdatedBy,
        RowVersions.Format(supplier.RowVersion),
        supplier.SuppliedItems,
        supplier.ProjectId,
        supplier.ReviewedBy,
        supplier.ReviewedAt,
        supplier.ReviewNote);

    /// <summary>
    /// The views of <paramref name="suppliers"/> with the names people read: the project's code and who registered and
    /// reviewed each one (two queries, whatever the count).
    /// </summary>
    public static async Task<List<SupplierView>> ListAsync(
        ProjectsDbContext db, Access.Contracts.IUserDirectory users, IReadOnlyCollection<Supplier> suppliers, CancellationToken cancellationToken)
    {
        var projectIds = suppliers.Where(supplier => supplier.ProjectId != null).Select(supplier => supplier.ProjectId!.Value).Distinct().ToList();
        var codes = projectIds.Count == 0
            ? new Dictionary<int, string>()
            : await db.Projects.AsNoTracking().Where(project => projectIds.Contains(project.Id)).ToDictionaryAsync(project => project.Id, project => project.Code, cancellationToken);
        var people = await users.FindAsync(
            suppliers.Select(supplier => supplier.CreatedBy).Concat(suppliers.Where(supplier => supplier.ReviewedBy != null).Select(supplier => supplier.ReviewedBy!.Value)).Distinct().ToList(),
            cancellationToken);

        return suppliers.Select(supplier =>
        {
            people.TryGetValue(supplier.CreatedBy, out var creator);
            Access.Contracts.UserSummary? reviewer = null;
            if (supplier.ReviewedBy is { } reviewedBy)
            {
                people.TryGetValue(reviewedBy, out reviewer);
            }

            return From(supplier) with
            {
                ProjectCode = supplier.ProjectId is { } projectId && codes.TryGetValue(projectId, out var code) ? code : null,
                CreatedByNameAr = creator?.NameAr,
                CreatedByNameEn = creator?.NameEn,
                ReviewedByNameAr = reviewer?.NameAr,
                ReviewedByNameEn = reviewer?.NameEn,
            };
        }).ToList();
    }
}

/// <summary>The supplier queries, as <see cref="IQueryable{T}"/> so tests can prove they translate to SQL.</summary>
internal static class SupplierQueries
{
    /// <summary>The company's suppliers, filtered in SQL and ordered by English name.</summary>
    public static IQueryable<Supplier> Search(ProjectsDbContext db, string? search, SupplierStatus? status, SupplierKind? kind)
    {
        var query = db.Suppliers.AsNoTracking();

        if (search is not null)
        {
            // The database collation ignores case, so "cem" finds "Cemex".
            query = query.Where(supplier =>
                supplier.NameEn.Contains(search)
                || supplier.NameAr.Contains(search)
                || (supplier.Phone != null && supplier.Phone.Contains(search)));
        }

        if (status is { } wanted)
        {
            query = query.Where(supplier => supplier.Status == wanted);
        }

        if (kind is { } wantedKind)
        {
            query = query.Where(supplier => supplier.Kind == wantedKind);
        }

        return query.OrderBy(supplier => supplier.NameEn).ThenBy(supplier => supplier.Id);
    }
}
