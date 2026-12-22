using Microsoft.EntityFrameworkCore;

namespace Hydrotronics.TimersService.Data;

public sealed class TimersDbContext(DbContextOptions<TimersDbContext> options) : DbContext(options)
{
    public DbSet<TimerRuleEntity> Rules => Set<TimerRuleEntity>();
    public DbSet<SettingsSectionEntity> Settings => Set<SettingsSectionEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TimerRuleEntity>(entity =>
        {
            entity.ToTable("timer_rules");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.DeviceKind).HasMaxLength(32).IsRequired();
            entity.Property(x => x.Name).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Mode).HasMaxLength(16).IsRequired();
            entity.Property(x => x.DaysOfWeekJson).IsRequired();
            entity.Property(x => x.StartTime).HasMaxLength(8);
            entity.Property(x => x.EndTime).HasMaxLength(8);
            entity.Property(x => x.WindowStart).HasMaxLength(8);
            entity.Property(x => x.WindowEnd).HasMaxLength(8);
            entity.HasIndex(x => x.DeviceKind);
            entity.HasIndex(x => x.ActuatorId);
        });

        modelBuilder.Entity<SettingsSectionEntity>(entity =>
        {
            entity.ToTable("settings_sections");
            entity.HasKey(x => x.Section);
            entity.Property(x => x.Section).HasMaxLength(64);
            entity.Property(x => x.Json).IsRequired();
        });
    }
}
