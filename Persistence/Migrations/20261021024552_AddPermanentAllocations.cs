using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MacAllocator.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPermanentAllocations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AllocationRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PoolId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClientId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "C"),
                    IdempotencyKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false, collation: "C"),
                    RequestHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TraceId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    InterfaceCount = table.Column<int>(type: "integer", nullable: false),
                    ReusedExisting = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AllocationRequests", x => x.Id);
                    table.UniqueConstraint("AK_AllocationRequests_Id_PoolId", x => new { x.Id, x.PoolId });
                    table.CheckConstraint("CK_AllocationRequests_Client", "length(btrim(\"ClientId\")) > 0");
                    table.CheckConstraint("CK_AllocationRequests_Count", "\"InterfaceCount\" BETWEEN 1 AND 1000");
                    table.CheckConstraint("CK_AllocationRequests_Hash", "\"RequestHash\" ~ '^[0-9A-F]{64}$'");
                    table.CheckConstraint("CK_AllocationRequests_Key", "length(btrim(\"IdempotencyKey\")) > 0");
                    table.ForeignKey(
                        name: "FK_AllocationRequests_MacPools_PoolId",
                        column: x => x.PoolId,
                        principalTable: "MacPools",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MacAssignments",
                columns: table => new
                {
                    MacValue = table.Column<long>(type: "bigint", nullable: false),
                    PoolId = table.Column<Guid>(type: "uuid", nullable: false),
                    OriginalAllocationId = table.Column<Guid>(type: "uuid", nullable: false),
                    DeviceSerial = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "C"),
                    InterfaceIndex = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MacAssignments", x => x.MacValue);
                    table.UniqueConstraint("AK_MacAssignments_MacValue_PoolId", x => new { x.MacValue, x.PoolId });
                    table.CheckConstraint("CK_MacAssignments_Device", "length(btrim(\"DeviceSerial\")) > 0");
                    table.CheckConstraint("CK_MacAssignments_Interface", "\"InterfaceIndex\" BETWEEN 0 AND 65535");
                    table.CheckConstraint("CK_MacAssignments_Mac", "\"MacValue\" BETWEEN 0 AND 281474976710655");
                    table.ForeignKey(
                        name: "FK_MacAssignments_AllocationRequests_OriginalAllocationId_Pool~",
                        columns: x => new { x.OriginalAllocationId, x.PoolId },
                        principalTable: "AllocationRequests",
                        principalColumns: new[] { "Id", "PoolId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AllocationItems",
                columns: table => new
                {
                    AllocationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    PoolId = table.Column<Guid>(type: "uuid", nullable: false),
                    MacValue = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AllocationItems", x => new { x.AllocationId, x.Position });
                    table.CheckConstraint("CK_AllocationItems_Position", "\"Position\" BETWEEN 0 AND 999");
                    table.ForeignKey(
                        name: "FK_AllocationItems_AllocationRequests_AllocationId_PoolId",
                        columns: x => new { x.AllocationId, x.PoolId },
                        principalTable: "AllocationRequests",
                        principalColumns: new[] { "Id", "PoolId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AllocationItems_MacAssignments_MacValue_PoolId",
                        columns: x => new { x.MacValue, x.PoolId },
                        principalTable: "MacAssignments",
                        principalColumns: new[] { "MacValue", "PoolId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AllocationItems_AllocationId_MacValue",
                table: "AllocationItems",
                columns: new[] { "AllocationId", "MacValue" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AllocationItems_AllocationId_PoolId",
                table: "AllocationItems",
                columns: new[] { "AllocationId", "PoolId" });

            migrationBuilder.CreateIndex(
                name: "IX_AllocationItems_MacValue_PoolId",
                table: "AllocationItems",
                columns: new[] { "MacValue", "PoolId" });

            migrationBuilder.CreateIndex(
                name: "IX_AllocationRequests_PoolId",
                table: "AllocationRequests",
                column: "PoolId");

            migrationBuilder.CreateIndex(
                name: "UX_AllocationRequests_ClientKey",
                table: "AllocationRequests",
                columns: new[] { "ClientId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MacAssignments_OriginalAllocationId_PoolId",
                table: "MacAssignments",
                columns: new[] { "OriginalAllocationId", "PoolId" });

            migrationBuilder.CreateIndex(
                name: "UX_MacAssignments_DeviceInterface",
                table: "MacAssignments",
                columns: new[] { "DeviceSerial", "InterfaceIndex" },
                unique: true);

            migrationBuilder.Sql("""
                CREATE FUNCTION "RejectPermanentAllocationMutation"() RETURNS trigger
                LANGUAGE plpgsql AS $function$
                BEGIN
                    RAISE EXCEPTION 'Permanent allocation records cannot be updated or deleted.'
                        USING ERRCODE = '23514', CONSTRAINT = 'CK_PermanentAllocation_Immutable';
                END;
                $function$;

                CREATE TRIGGER "TR_AllocationRequests_Immutable"
                BEFORE UPDATE OR DELETE ON "AllocationRequests"
                FOR EACH ROW EXECUTE FUNCTION "RejectPermanentAllocationMutation"();
                CREATE TRIGGER "TR_MacAssignments_Immutable"
                BEFORE UPDATE OR DELETE ON "MacAssignments"
                FOR EACH ROW EXECUTE FUNCTION "RejectPermanentAllocationMutation"();
                CREATE TRIGGER "TR_AllocationItems_Immutable"
                BEFORE UPDATE OR DELETE ON "AllocationItems"
                FOR EACH ROW EXECUTE FUNCTION "RejectPermanentAllocationMutation"();

                CREATE FUNCTION "ValidateMacAssignmentRange"() RETURNS trigger
                LANGUAGE plpgsql AS $function$
                DECLARE
                    pool_start bigint;
                    pool_end bigint;
                BEGIN
                    SELECT "StartValue", "EndValue" INTO pool_start, pool_end
                    FROM "MacPools" WHERE "Id" = NEW."PoolId";
                    IF NOT FOUND OR NEW."MacValue" < pool_start OR NEW."MacValue" > pool_end THEN
                        RAISE EXCEPTION 'MAC must be inside the allocation pool.'
                            USING ERRCODE = '23514', CONSTRAINT = 'CK_MacAssignments_PoolRange';
                    END IF;
                    RETURN NEW;
                END;
                $function$;
                CREATE TRIGGER "TR_MacAssignments_ValidateRange"
                BEFORE INSERT ON "MacAssignments"
                FOR EACH ROW EXECUTE FUNCTION "ValidateMacAssignmentRange"();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AllocationItems");

            migrationBuilder.DropTable(
                name: "MacAssignments");

            migrationBuilder.DropTable(
                name: "AllocationRequests");

            migrationBuilder.Sql("""
                DROP FUNCTION "RejectPermanentAllocationMutation"();
                DROP FUNCTION "ValidateMacAssignmentRange"();
                """);
        }
    }
}
