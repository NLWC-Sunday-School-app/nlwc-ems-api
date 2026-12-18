using System.Text.RegularExpressions;
using nlwc.ems.Core.Models;

namespace nlwc.ems.Services.Implementations;

/// <summary>Pure rules for people and family data, kept out of the services so they can be tested on their own.</summary>
public static partial class PersonRules
{
    /// <summary>Refuses a merge that would lose or confuse something, so staff resolve it by hand first. Merging is for one human
    /// recorded twice; anything that suggests two different people, or that the database could only keep one of, stops it.</summary>
    public static void CheckMerge(PersonMergeFacts f, Guid staffPersonId)
    {
        string Name(Person p) => $"{p.GivenName} {p.FamilyName}".Trim();
        if (f.Survivor.MergedIntoPersonId is not null || f.Merged.MergedIntoPersonId is not null)
            throw new AppException("One of these records was already merged. Refresh the page.", isConflict: true, code: "already_merged");
        if (staffPersonId == f.Survivor.Id || staffPersonId == f.Merged.Id)
            throw new AppException("You can't merge your own record. Ask another administrator.", isConflict: true, code: "own_record");
        if (f.Survivor.DateOfBirth is { } a && f.Merged.DateOfBirth is { } b && a != b)
            throw new ValidationException([$"The two records have different dates of birth ({a:yyyy-MM-dd} and {b:yyyy-MM-dd}). Correct the wrong one first."], "different_birth_dates");
        if (f.Survivor.Gender is { } g1 && f.Merged.Gender is { } g2 && g1 != g2)
            throw new ValidationException(["The two records have different genders. Correct the wrong one first."], "different_gender");
        if (f.RelatedToEachOther)
            throw new AppException($"{Name(f.Survivor)} and {Name(f.Merged)} are recorded as relatives of each other, so they look like different people. Remove that link first if it is wrong.",
                isConflict: true, code: "related_to_each_other");
        if (f.SurvivorHasAccount && f.MergedHasAccount)
            throw new AppException("Both records have their own sign-in. Only one account can belong to a person, so these can't be merged here.", isConflict: true, code: "both_have_accounts");
        if (f.ClashingEditions.Count > 0)
            throw new AppException($"Both records are registered for {string.Join(", ", f.ClashingEditions)}. Cancel the duplicate registration first.", isConflict: true, code: "registration_clash");
        if (f.SurvivorSpouseId is { } s1 && f.MergedSpouseId is { } s2 && s1 != s2)
            throw new AppException("The two records have different spouses on record. Remove the wrong spouse link first.", isConflict: true, code: "two_spouses");
    }

    /// <summary>Every child must be recorded as male or female. Throws <c>gender_required</c> naming the child when it is missing.</summary>
    public static Gender RequireChildGender(Gender? gender, string childName)
        => gender ?? throw new ValidationException([$"Select male or female for {childName}."], "gender_required");

    /// <summary>Dependants are guardian-managed minors with no account of their own: 0 to 17. A person aged 13 or over is still an
    /// independent person with their own registration and price, but until they are 18 a guardian registers for them and gives
    /// the consents (ADR-0009).</summary>
    public const int MaxDependantAge = 17;

    /// <summary>Whole years on <paramref name="on"/>. A 29 February birthday counts as 28 February in a non-leap year
    /// (the <see cref="DateOnly.AddYears"/> convention), so a leap-day child is a year older one day earlier than under the
    /// 1 March convention. It only matters when an age band boundary falls on that exact day.</summary>
    public static int AgeOn(DateOnly dob, DateOnly on) => on.Year - dob.Year - (on < dob.AddYears(on.Year - dob.Year) ? 1 : 0);

    public static DateOnly TodayLagos() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow, "Africa/Lagos"));

    /// <summary>A birth date must be a real, past date in the last 120 years or so.</summary>
    public static DateOnly ValidateDateOfBirth(DateOnly dob)
    {
        if (dob > TodayLagos() || dob.Year < 1900) throw new ValidationException(["Enter a valid date of birth."], "invalid_date_of_birth");
        return dob;
    }

    /// <summary>E.164. Accepts +234…, 234…, or a Nigerian national number starting with 0.</summary>
    public static string NormalizePhone(string? raw)
    {
        var s = Regex.Replace(raw ?? "", @"[\s\-().]", "");
        if (s.StartsWith('0') && s.Length == 11) s = "+234" + s[1..];
        else if (s.StartsWith("234") && s.Length == 13) s = "+" + s;
        if (!E164().IsMatch(s)) throw new ValidationException(["Enter a valid phone number."], "invalid_phone");
        return s;
    }

    [GeneratedRegex(@"^\+[1-9]\d{7,14}$")]
    private static partial Regex E164();

    /// <summary>Not-found rather than forbidden, so a guardian cannot probe for other people's children.</summary>
    public static async Task RequireGuardianAsync(IGuardianAuthorizationDao guardians, Guid guardianPersonId, Guid dependantPersonId)
    {
        if (await guardians.RetrieveActiveAsync(guardianPersonId, dependantPersonId) is null) throw new NotFoundException("Not found.");
    }
}
