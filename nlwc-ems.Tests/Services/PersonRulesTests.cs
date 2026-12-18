using nlwc.ems.Core.Models;
using nlwc.ems.Data;
using nlwc.ems.Services.Implementations;

namespace nlwc.ems.Tests.Services;

public class PersonRulesTests
{
    [Theory]
    [InlineData("08031234567", "+2348031234567")]
    [InlineData("0803 123 4567", "+2348031234567")]
    [InlineData("0803-123-4567", "+2348031234567")]
    [InlineData("2348031234567", "+2348031234567")]
    [InlineData("+2348031234567", "+2348031234567")]
    [InlineData("+44 7911 123456", "+447911123456")]
    public void Phones_are_normalised_to_e164(string input, string expected) =>
        PersonRules.NormalizePhone(input).Should().Be(expected);

    [Theory]
    [InlineData("")]
    [InlineData("123")]
    [InlineData("0803123456")]      // one digit short
    [InlineData("not a number")]
    [InlineData("+0123456789")]     // a country code cannot start with 0
    public void Bad_phones_are_rejected(string input)
    {
        var act = () => PersonRules.NormalizePhone(input);
        act.Should().Throw<ValidationException>().Which.Code.Should().Be("invalid_phone");
    }

    [Fact]
    public void Age_is_computed_on_the_reference_date()
    {
        PersonRules.AgeOn(new DateOnly(2017, 12, 22), new DateOnly(2026, 12, 21)).Should().Be(8);    // birthday is the day after
        PersonRules.AgeOn(new DateOnly(2016, 12, 21), new DateOnly(2026, 12, 21)).Should().Be(10);   // birthday on the day
        PersonRules.AgeOn(new DateOnly(2013, 12, 22), new DateOnly(2026, 12, 21)).Should().Be(12);   // a day short of 13
    }

    [Fact]
    public void A_leap_day_birthday_counts_from_28_february_in_a_non_leap_year()
    {
        // The documented convention (see AgeOn). Pinned so a change to it is a decision, not an accident.
        PersonRules.AgeOn(new DateOnly(2016, 2, 29), new DateOnly(2026, 2, 27)).Should().Be(9);
        PersonRules.AgeOn(new DateOnly(2016, 2, 29), new DateOnly(2026, 2, 28)).Should().Be(10);
    }

    [Theory]
    [InlineData(1899, 12, 31)]
    [InlineData(2999, 1, 1)]
    public void An_impossible_date_of_birth_is_rejected(int y, int m, int d)
    {
        var act = () => PersonRules.ValidateDateOfBirth(new DateOnly(y, m, d));
        act.Should().Throw<ValidationException>().Which.Code.Should().Be("invalid_date_of_birth");
    }

    [Fact]
    public async Task A_guardian_check_answers_not_found_for_a_stranger()
    {
        var dao = new Mock<IGuardianAuthorizationDao>();
        dao.Setup(d => d.RetrieveActiveAsync(It.IsAny<Guid>(), It.IsAny<Guid>())).ReturnsAsync((nlwc.ems.Core.Models.GuardianAuthorization?)null);
        var act = () => PersonRules.RequireGuardianAsync(dao.Object, Guid.NewGuid(), Guid.NewGuid());
        await act.Should().ThrowAsync<NotFoundException>();
    }

    // ---- merging ----
    private static PersonMergeFacts Facts(DateOnly? dobA = null, DateOnly? dobB = null, Gender? gA = null, Gender? gB = null) => new()
    {
        Survivor = new Person { Id = Guid.NewGuid(), GivenName = "Tobi", FamilyName = "Obi", DateOfBirth = dobA, Gender = gA },
        Merged = new Person { Id = Guid.NewGuid(), GivenName = "Tobi", FamilyName = "Obi", DateOfBirth = dobB, Gender = gB }
    };

    private static string? Code(Action act)
    {
        try { act(); return null; }
        catch (AppException e) { return e.Code; }
        catch (ValidationException e) { return e.Code; }
    }

    [Fact]
    public void A_merge_with_nothing_in_the_way_passes_and_a_missing_birth_date_or_gender_is_not_a_difference()
    {
        Code(() => PersonRules.CheckMerge(Facts(new(2017, 5, 1), null, Gender.Male, null), Guid.NewGuid())).Should().BeNull();
        var f = Facts();
        f.MergedHasAccount = true;
        f.SurvivorSpouseId = f.MergedSpouseId = Guid.NewGuid();   // the same spouse on both is fine
        Code(() => PersonRules.CheckMerge(f, Guid.NewGuid())).Should().BeNull();
    }

    [Fact]
    public void Merges_that_suggest_two_people_or_would_lose_data_are_refused()
    {
        Code(() => PersonRules.CheckMerge(Facts(new(2017, 5, 1), new(2017, 5, 2)), Guid.NewGuid())).Should().Be("different_birth_dates");
        Code(() => PersonRules.CheckMerge(Facts(gA: Gender.Male, gB: Gender.Female), Guid.NewGuid())).Should().Be("different_gender");

        var related = Facts(); related.RelatedToEachOther = true;
        Code(() => PersonRules.CheckMerge(related, Guid.NewGuid())).Should().Be("related_to_each_other");
        var accounts = Facts(); accounts.SurvivorHasAccount = accounts.MergedHasAccount = true;
        Code(() => PersonRules.CheckMerge(accounts, Guid.NewGuid())).Should().Be("both_have_accounts");
        var clash = Facts(); clash.ClashingEditions = ["Bible Bootcamp 2026"];
        Code(() => PersonRules.CheckMerge(clash, Guid.NewGuid())).Should().Be("registration_clash");
        var spouses = Facts(); spouses.SurvivorSpouseId = Guid.NewGuid(); spouses.MergedSpouseId = Guid.NewGuid();
        Code(() => PersonRules.CheckMerge(spouses, Guid.NewGuid())).Should().Be("two_spouses");

        var done = Facts(); done.Merged.MergedIntoPersonId = Guid.NewGuid();
        Code(() => PersonRules.CheckMerge(done, Guid.NewGuid())).Should().Be("already_merged");
        var own = Facts();
        Code(() => PersonRules.CheckMerge(own, own.Merged.Id)).Should().Be("own_record");
    }
}
