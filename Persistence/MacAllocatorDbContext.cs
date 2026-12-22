using MacAllocator.Domain;
using Microsoft.EntityFrameworkCore;

namespace MacAllocator.Persistence;

public sealed class MacAllocatorDbContext(DbContextOptions<MacAllocatorDbContext> options) : DbContext(options)
{
    public DbSet<IeeeAddressBlock> AddressBlocks => Set<IeeeAddressBlock>();
    public DbSet<MacPool> MacPools => Set<MacPool>();
    public DbSet<AllocationRequest> AllocationRequests => Set<AllocationRequest>();
    public DbSet<MacAssignment> MacAssignments => Set<MacAssignment>();
    public DbSet<AllocationItem> AllocationItems => Set<AllocationItem>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var block = modelBuilder.Entity<IeeeAddressBlock>();
        block.ToTable("IeeeAddressBlocks", table =>
        {
            table.HasCheckConstraint("CK_IeeeAddressBlocks_Range",
                "\"StartValue\" >= 0 AND \"EndValue\" <= 281474976710655 AND \"StartValue\" <= \"EndValue\"");
            table.HasCheckConstraint("CK_IeeeAddressBlocks_PrefixLength", "\"PrefixLength\" IN (24, 28, 36)");
            table.HasCheckConstraint("CK_IeeeAddressBlocks_Alignment",
                "\"StartValue\" % (1::bigint << (48 - \"PrefixLength\")) = 0 AND " +
                "\"EndValue\" = \"StartValue\" + (1::bigint << (48 - \"PrefixLength\")) - 1");
            table.HasCheckConstraint("CK_IeeeAddressBlocks_Unicast", "((\"StartValue\" >> 40) & 3) = 0");
            table.HasCheckConstraint("CK_IeeeAddressBlocks_Name", "length(btrim(\"Name\")) > 0");
            table.HasCheckConstraint("CK_IeeeAddressBlocks_Registration", "length(btrim(\"RegistrationNumber\")) > 0");
        });
        block.HasKey(value => value.Id);
        block.Property(value => value.Name).HasMaxLength(200).IsRequired();
        block.Property(value => value.RegistrationNumber).HasMaxLength(200).IsRequired();
        block.Property(value => value.Notes).HasMaxLength(2000);
        block.HasIndex(value => value.StartValue);
        block.HasAlternateKey(value => new { value.Id, value.StartValue, value.EndValue });
        // The migration additionally installs a GiST exclusion constraint on the address range.

        var pool = modelBuilder.Entity<MacPool>();
        pool.ToTable("MacPools", table =>
        {
            table.HasCheckConstraint("CK_MacPools_Range",
                "\"StartValue\" >= 0 AND \"EndValue\" <= 281474976710655 AND \"StartValue\" <= \"EndValue\"");
            table.HasCheckConstraint("CK_MacPools_Contained",
                "\"StartValue\" >= \"AddressBlockStartValue\" AND \"EndValue\" <= \"AddressBlockEndValue\"");
            table.HasCheckConstraint("CK_MacPools_Cursor",
                "\"NextValue\" >= \"StartValue\" AND \"NextValue\" <= \"EndValue\" + 1");
            table.HasCheckConstraint("CK_MacPools_Name", "length(btrim(\"Name\")) > 0");
        });
        pool.HasKey(value => value.Id);
        pool.Property(value => value.Name).HasMaxLength(200).IsRequired();
        pool.Property(value => value.Notes).HasMaxLength(2000);
        pool.HasOne<IeeeAddressBlock>().WithMany()
            .HasForeignKey(value => new { value.AddressBlockId, value.AddressBlockStartValue, value.AddressBlockEndValue })
            .HasPrincipalKey(value => new { value.Id, value.StartValue, value.EndValue })
            .OnDelete(DeleteBehavior.Restrict);
        pool.HasIndex(value => value.StartValue);
        // The migration also installs a global range exclusion constraint and an
        // immutable-range/monotonic-cursor trigger for permanent allocation safety.

        modelBuilder.ApplyConfiguration(new AllocationRequestConfiguration());
        modelBuilder.ApplyConfiguration(new MacAssignmentConfiguration());
        modelBuilder.ApplyConfiguration(new AllocationItemConfiguration());
    }
}
