using FileProcessing.ProcessingWorker.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace FileProcessing.ProcessingWorker.Data;

public sealed class WorkerDbContext(DbContextOptions<WorkerDbContext> options) : DbContext(options)
{
    public DbSet<FileRecord> Files => Set<FileRecord>();
    public DbSet<JobRecord> Jobs => Set<JobRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<FileRecord>(entity =>
        {
            entity.ToTable("Files");
            entity.HasKey(e => e.Id);

            entity.Property(e => e.FileName)
                .IsRequired()
                .HasMaxLength(512);

            entity.Property(e => e.ContentType)
                .IsRequired()
                .HasMaxLength(256);

            entity.Property(e => e.SizeBytes)
                .IsRequired();

            entity.Property(e => e.OriginalPath)
                .IsRequired()
                .HasMaxLength(1024);

            entity.Property(e => e.ResultPath)
                .HasMaxLength(1024);

            entity.Property(e => e.CreatedAt)
                .IsRequired();
        });

        modelBuilder.Entity<JobRecord>(entity =>
        {
            entity.ToTable("Jobs");
            entity.HasKey(e => e.Id);

            entity.Property(e => e.OperationType)
                .HasConversion<string>()
                .HasMaxLength(64)
                .IsRequired();

            entity.Property(e => e.Status)
                .HasConversion<string>()
                .HasMaxLength(32)
                .IsRequired();

            entity.Property(e => e.ResultMessage)
                .HasMaxLength(2000);

            entity.Property(e => e.CreatedAt)
                .IsRequired();

            entity.Property(e => e.UpdatedAt)
                .IsRequired();

            entity.HasIndex(e => e.FileId);
            entity.HasIndex(e => e.CreatedAt);
            entity.HasIndex(e => e.Status);

            entity.HasOne(e => e.File)
                .WithMany(f => f.Jobs)
                .HasForeignKey(e => e.FileId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
