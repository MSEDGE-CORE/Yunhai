using Microsoft.EntityFrameworkCore;
using YunhaiServer.Models;

namespace YunhaiServer.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    public DbSet<UserEntity> Users { get; set; } = null!;
    public DbSet<MessageEntity> Messages { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<UserEntity>(eb =>
        {
            eb.HasKey(u => u.Uid);
            eb.Property(u => u.Email).IsRequired();
            eb.Property(u => u.UserId).IsRequired();
        });

        modelBuilder.Entity<MessageEntity>(eb =>
        {
            eb.HasKey(m => m.Uid);
            eb.Property(m => m.Content).IsRequired();
            eb.Property(m => m.Timestamp).HasDefaultValueSql("GETUTCDATE()");
        });
    }
}
