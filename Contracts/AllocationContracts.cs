using System.Text.Json.Serialization;
using MacAllocator.Domain;

namespace MacAllocator.Contracts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DeviceInterfaceRequest(string? DeviceSerial, int? InterfaceIndex);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateAllocationRequest(Guid PoolId, List<DeviceInterfaceRequest?>? Interfaces);

public sealed record AssignmentResponse(
    string DeviceSerial, int InterfaceIndex, string Mac, Guid PoolId,
    Guid OriginalAllocationId, DateTimeOffset CreatedAt)
{
    public static AssignmentResponse FromEntity(MacAssignment assignment) => new(
        assignment.DeviceSerial, assignment.InterfaceIndex, new MacAddress(assignment.MacValue).ToString(),
        assignment.PoolId, assignment.OriginalAllocationId, assignment.CreatedAt);
}

public sealed record AllocationResponse(
    Guid AllocationId, Guid PoolId, bool ReusedExisting,
    DateTimeOffset CreatedAt, IReadOnlyList<AssignmentResponse> Assignments)
{
    public static AllocationResponse FromEntity(AllocationRequest request) => new(
        request.Id, request.PoolId, request.ReusedExisting, request.CreatedAt,
        request.Items.OrderBy(item => item.Position).Select(item => AssignmentResponse.FromEntity(item.Assignment)).ToArray());
}
