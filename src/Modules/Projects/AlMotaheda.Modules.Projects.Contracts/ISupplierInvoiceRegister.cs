using System.Text;
using AlMotaheda.BuildingBlocks.Data;

namespace AlMotaheda.Modules.Projects.Contracts;

/// <summary>
/// One supplier invoice is one obligation, whichever module records it (G4). A supplier's invoice number is used by
/// either one Procurement invoice or the manual records of one project (each record a line of that invoice), never
/// both, and never by two projects. Every path that writes a supplier invoice number checks here first, under the
/// supplier's lock, in its own transaction.
/// </summary>
public interface ISupplierInvoiceRegister
{
    /// <summary>
    /// For Procurement, before it saves a new supplier invoice: takes the supplier's invoice lock in
    /// <paramref name="transaction"/> (held until it commits) and returns the manual records that already use
    /// this invoice number.
    /// </summary>
    Task<SupplierInvoiceCheck> CheckProcurementInvoiceAsync(int supplierId, string invoiceNo, SharedTransaction transaction, CancellationToken cancellationToken);
}

/// <summary>Busy: the lock wasn't granted (answer 503). Otherwise the manual records already using the number (empty = free).</summary>
public sealed record SupplierInvoiceCheck(bool Busy, IReadOnlyList<ManualInvoiceUse> ManualUses)
{
    public static readonly SupplierInvoiceCheck LockTimeout = new(true, []);

    public bool IsFree => !Busy && ManualUses.Count == 0;
}

/// <summary>A manual record (not rejected) that carries the supplier's invoice number.</summary>
public sealed record ManualInvoiceUse(int ExpenseId, int ProjectId, string InvoiceNo, decimal Amount, string Status);

/// <summary>
/// The comparable form of a supplier invoice number: letters upper-cased, Arabic-Indic digits as 0-9, and spaces and
/// punctuation dropped, so "inv-0012", "INV 0012" and "INV/٠٠١٢" are the same invoice. Leading zeros are kept
/// ("12" and "012" stay different). Stored numbers are never rewritten; this is applied when comparing.
/// </summary>
public static class SupplierInvoiceNumbers
{
    /// <summary>Null when the number has no letter or digit.</summary>
    public static string? Normalize(string? invoiceNo)
    {
        if (string.IsNullOrWhiteSpace(invoiceNo))
        {
            return null;
        }

        var key = new StringBuilder(invoiceNo.Length);
        foreach (var character in invoiceNo.Normalize(NormalizationForm.FormKC))
        {
            if (character is >= '٠' and <= '٩')
            {
                key.Append((char)('0' + (character - '٠')));
            }
            else if (character is >= '۰' and <= '۹')
            {
                key.Append((char)('0' + (character - '۰')));
            }
            else if (char.IsLetterOrDigit(character))
            {
                key.Append(char.ToUpperInvariant(character));
            }
        }

        return key.Length == 0 ? null : key.ToString();
    }

    /// <summary>The application-lock name every invoice-number check of this supplier takes.</summary>
    public static string LockName(int supplierId) => $"AlMotaheda.Projects.SupplierInvoice.{supplierId}";
}
