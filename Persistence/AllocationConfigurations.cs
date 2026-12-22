using MacAllocator.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MacAllocator.Persistence;

public sealed class AllocationRequestConfiguration : IEntityTypeConfiguration<AllocationRequest>
{
    public void Configure(EntityTypeBuilder<AllocationRequest> request)
    {
        request.ToTable("AllocationRequests", table =>
        {
            table.HasCheckConstraint("CK_AllocationRequests_Count", "\"InterfaceCount\" BETWEEN 1 AND 1000");
            table.HasCheckConstraint("CK_AllocationRequests_Hash", "\"RequestHash\" ~ '^[0-9A-F]{64}$'");
            table.HasCheckConstraint("CK_AllocationRequests_Client", "length(btrim(\"ClientId\")) > 0");
            table.HasCheckConstraint("CK_AllocationRequests_Key", "length(btrim(\"IdempotencyKey\")) > 0");
        });
        request.HasKey(value => value.Id);
        request.HasAlternateKey(value => new { value.Id, value.PoolId });
        request.Property(value => value.ClientId).HasMaxLength(200).UseCollation("C");
        request.Property(value => value.IdempotencyKey).HasMaxLength(128).UseCollation("C");
        request.Property(value => value.RequestHash).HasMaxLength(64);
        request.Property(value => value.TraceId).HasMaxLength(200);
        request.HasIndex(value => new { value.ClientId, value.IdempotencyKey })
            .IsUnique().HasDatabaseName("UX_AllocationRequests_ClientKey");
        request.HasOne<MacPool>().WithMany().HasForeignKey(value => value.PoolId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class MacAssignmentConfiguration : IEntityTypeConfiguration<MacAssignment>
{
    public void Configure(EntityTypeBuilder<MacAssignment> assignment)
    {
        assignment.ToTable("MacAssignments", table =>
        {
            table.HasCheckConstraint("CK_MacAssignments_Mac", "\"MacValue\" BETWEEN 0 AND 281474976710655");
            table.HasCheckConstraint("CK_MacAssignments_Interface", "\"InterfaceIndex\" BETWEEN 0 AND 65535");
            table.HasCheckConstraint("CK_MacAssignments_Device", "length(btrim(\"DeviceSerial\")) > 0");
        });
        assignment.HasKey(value => value.MacValue);
        assignment.Property(value => value.MacValue).ValueGeneratedNever();
        assignment.HasAlternateKey(value => new { value.MacValue, value.PoolId });
        assignment.Property(value => value.DeviceSerial).HasMaxLength(200).UseCollation("C");
        assignment.HasIndex(value => new { value.DeviceSerial, value.InterfaceIndex })
            .IsUnique().HasDatabaseName("UX_MacAssignments_DeviceInterface");
        assignment.HasOne<AllocationRequest>().WithMany()
            .HasForeignKey(value => new { value.OriginalAllocationId, value.PoolId })
            .HasPrincipalKey(value => new { value.Id, value.PoolId }).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class AllocationItemConfiguration : IEntityTypeConfiguration<AllocationItem>
{
    public void Configure(EntityTypeBuilder<AllocationItem> item)
    {
        item.ToTable("AllocationItems", table =>
            table.HasCheckConstraint("CK_AllocationItems_Position", "\"Position\" BETWEEN 0 AND 999"));
        item.HasKey(value => new { value.AllocationId, value.Position });
        item.HasIndex(value => new { value.AllocationId, value.MacValue }).IsUnique();
        item.HasOne<AllocationRequest>().WithMany(value => value.Items)
            .HasForeignKey(value => new { value.AllocationId, value.PoolId })
            .HasPrincipalKey(value => new { value.Id, value.PoolId }).OnDelete(DeleteBehavior.Restrict);
        item.HasOne(value => value.Assignment).WithMany()
            .HasForeignKey(value => new { value.MacValue, value.PoolId })
            .HasPrincipalKey(value => new { value.MacValue, value.PoolId }).OnDelete(DeleteBehavior.Restrict);
    }
}
