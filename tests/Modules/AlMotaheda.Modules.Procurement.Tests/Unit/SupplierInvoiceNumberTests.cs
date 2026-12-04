using AlMotaheda.Modules.Projects.Contracts;

namespace AlMotaheda.Modules.Procurement.Tests.Unit;

/// <summary>G4: how two supplier invoice numbers are judged the same invoice.</summary>
public sealed class SupplierInvoiceNumberTests
{
    [Theory]
    [InlineData("INV-0012", "INV0012")]
    [InlineData(" inv 0012 ", "INV0012")]
    [InlineData("INV/0012", "INV0012")]
    [InlineData("INV-٠٠١٢", "INV0012")]
    [InlineData("INV-۰۰۱۲", "INV0012")]
    [InlineData("ف-١٢", "ف12")]
    [InlineData("ＩＮＶ１２", "INV12")]
    public void Spelling_punctuation_case_and_digit_script_dont_make_a_different_invoice(string written, string key) =>
        Assert.Equal(key, SupplierInvoiceNumbers.Normalize(written));

    [Fact]
    public void Leading_zeros_and_other_characters_still_do() =>
        Assert.NotEqual(SupplierInvoiceNumbers.Normalize("012"), SupplierInvoiceNumbers.Normalize("12"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" - / ")]
    public void A_number_without_letters_or_digits_is_no_invoice_number(string? written) =>
        Assert.Null(SupplierInvoiceNumbers.Normalize(written));
}
