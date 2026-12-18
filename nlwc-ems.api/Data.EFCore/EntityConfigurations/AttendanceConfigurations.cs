using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using nlwc.ems.Core.Models;

namespace nlwc.ems.Data.EFCore.EntityConfigurations;

internal static class CustodyRecordConfiguration
{
    public static void ConfigureCustody<T>(this EntityTypeBuilder<T> builder, string table) where T : CustodyRecord
    {
        builder.ConfigureBase(table);
        builder.Property(r => r.BroughtBy).HasMaxLength(200);
        builder.Property(r => r.CollectorSource).HasConversion<string>().HasMaxLength(20);
        builder.Property(r => r.CollectorName).HasMaxLength(200);
        builder.Property(r => r.CollectorRelationship).HasMaxLength(100);
        builder.Property(r => r.ReleaseReason).HasMaxLength(500);
        builder.HasIndex(r => r.EditionId);
        builder.HasOne<EventEdition>().WithMany().HasForeignKey(r => r.EditionId);
        builder.HasOne<Registration>().WithMany().HasForeignKey(r => r.RegistrationId);
        builder.HasOne<Person>().WithMany().HasForeignKey(r => r.PersonId);
        builder.HasOne<Person>().WithMany().HasForeignKey(r => r.CheckedInBy);
        builder.HasOne<Person>().WithMany().HasForeignKey(r => r.CheckedOutBy);
        builder.HasOne<Person>().WithMany().HasForeignKey(r => r.ReleaseApprovedBy);
    }
}

public class DayAttendanceConfiguration : IEntityTypeConfiguration<DayAttendance>
{
    public void Configure(EntityTypeBuilder<DayAttendance> builder)
    {
        builder.ConfigureCustody("day_attendances");
        // One row per child per day: a second check-in the same day is refused by the database, not just by the service.
        builder.HasIndex(r => new { r.RegistrationId, r.Day }).IsUnique().HasDatabaseName("ix_day_attendances_one_per_day");
        builder.HasIndex(r => new { r.EditionId, r.Day });
    }
}

public class CampStayConfiguration : IEntityTypeConfiguration<CampStay>
{
    public void Configure(EntityTypeBuilder<CampStay> builder)
    {
        builder.ConfigureCustody("camp_stays");
        builder.HasIndex(r => r.RegistrationId).IsUnique().HasDatabaseName("ix_camp_stays_one_per_registration");
    }
}
