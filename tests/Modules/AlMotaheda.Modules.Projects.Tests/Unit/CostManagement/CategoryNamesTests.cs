using AlMotaheda.BuildingBlocks.Validation;
using AlMotaheda.Modules.Projects.Features.PriceControl;

namespace AlMotaheda.Modules.Projects.Tests.Unit.CostManagement;

/// <summary>How a category typed in a picker is read and compared, with no database.</summary>
public sealed class CategoryNamesTests
{
    [Theory]
    [InlineData("Heavy Equipment", "  heavy   EQUIPMENT ")]
    [InlineData("معدات ثقيله", "معدات   ثقيله ")]
    public void Names_match_ignoring_case_and_repeated_spaces(string stored, string typed) =>
        Assert.Equal(CategoryNames.Key(stored), CategoryNames.Key(typed));

    [Theory]
    [InlineData("معدات ثقيله", "معدات ثقيلة")]
    [InlineData("أعمال", "اعمال")]
    public void Arabic_letter_variants_are_different_names(string stored, string typed) =>
        Assert.NotEqual(CategoryNames.Key(stored), CategoryNames.Key(typed));

    [Theory]
    [InlineData("معدات ثقيله / Heavy Equipment", "معدات ثقيله", "Heavy Equipment")]
    [InlineData("Heavy  Equipment/معدات ثقيله", "معدات ثقيله", "Heavy Equipment")]
    [InlineData("سقالات", "سقالات", "سقالات")]
    [InlineData("Lifting gear", "Lifting gear", "Lifting gear")]
    [InlineData("Doors / windows", "Doors / windows", "Doors / windows")]
    public void A_typed_name_gives_the_arabic_and_english_names(string typed, string nameAr, string nameEn)
    {
        var errors = new ValidationErrors();

        Assert.Equal((nameAr, nameEn), CategoryNames.FromTyped(typed, 100, errors));
        Assert.False(errors.HasErrors);
    }

    [Theory]
    [InlineData("   ")]
    [InlineData(null)]
    public void A_blank_name_is_refused(string? typed)
    {
        var errors = new ValidationErrors();

        Assert.Equal((null, null), CategoryNames.FromTyped(typed, 100, errors));
        Assert.True(errors.HasErrors);
    }

    [Fact]
    public void A_name_longer_than_the_column_is_refused()
    {
        var errors = new ValidationErrors();

        CategoryNames.FromTyped(new string('x', 101), 100, errors);

        Assert.True(errors.HasErrors);
    }
}
