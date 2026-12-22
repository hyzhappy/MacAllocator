using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MacAllocator.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMacPools : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "AK_IeeeAddressBlocks_Id_StartValue_EndValue",
                table: "IeeeAddressBlocks",
                columns: new[] { "Id", "StartValue", "EndValue" });

            migrationBuilder.CreateTable(
                name: "MacPools",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AddressBlockId = table.Column<Guid>(type: "uuid", nullable: false),
                    AddressBlockStartValue = table.Column<long>(type: "bigint", nullable: false),
                    AddressBlockEndValue = table.Column<long>(type: "bigint", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    StartValue = table.Column<long>(type: "bigint", nullable: false),
                    EndValue = table.Column<long>(type: "bigint", nullable: false),
                    NextValue = table.Column<long>(type: "bigint", nullable: false),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MacPools", x => x.Id);
                    table.CheckConstraint("CK_MacPools_Contained", "\"StartValue\" >= \"AddressBlockStartValue\" AND \"EndValue\" <= \"AddressBlockEndValue\"");
                    table.CheckConstraint("CK_MacPools_Cursor", "\"NextValue\" >= \"StartValue\" AND \"NextValue\" <= \"EndValue\" + 1");
                    table.CheckConstraint("CK_MacPools_Name", "length(btrim(\"Name\")) > 0");
                    table.CheckConstraint("CK_MacPools_Range", "\"StartValue\" >= 0 AND \"EndValue\" <= 281474976710655 AND \"StartValue\" <= \"EndValue\"");
                    table.ForeignKey(
                        name: "FK_MacPools_IeeeAddressBlocks_AddressBlockId_AddressBlockStart~",
                        columns: x => new { x.AddressBlockId, x.AddressBlockStartValue, x.AddressBlockEndValue },
                        principalTable: "IeeeAddressBlocks",
                        principalColumns: new[] { "Id", "StartValue", "EndValue" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MacPools_AddressBlockId_AddressBlockStartValue_AddressBlock~",
                table: "MacPools",
                columns: new[] { "AddressBlockId", "AddressBlockStartValue", "AddressBlockEndValue" });

            migrationBuilder.CreateIndex(
                name: "IX_MacPools_StartValue",
                table: "MacPools",
                column: "StartValue");

            migrationBuilder.Sql("""
                ALTER TABLE "MacPools"
                ADD CONSTRAINT "EX_MacPools_NoOverlap"
                EXCLUDE USING gist (int8range("StartValue", "EndValue", '[]') WITH &&);

                CREATE FUNCTION "ProtectMacPoolAllocation"() RETURNS trigger
                LANGUAGE plpgsql AS $function$
                BEGIN
                    IF ROW(NEW."Id", NEW."AddressBlockId", NEW."AddressBlockStartValue",
                           NEW."AddressBlockEndValue", NEW."StartValue", NEW."EndValue", NEW."CreatedAt")
                       IS DISTINCT FROM
                       ROW(OLD."Id", OLD."AddressBlockId", OLD."AddressBlockStartValue",
                           OLD."AddressBlockEndValue", OLD."StartValue", OLD."EndValue", OLD."CreatedAt") THEN
                        RAISE EXCEPTION 'Pool identity and address range are immutable.'
                            USING ERRCODE = '23514', CONSTRAINT = 'CK_MacPools_ImmutableRange';
                    END IF;
                    IF NEW."NextValue" < OLD."NextValue" THEN
                        RAISE EXCEPTION 'The allocation cursor cannot move backwards.'
                            USING ERRCODE = '23514', CONSTRAINT = 'CK_MacPools_CursorMonotonic';
                    END IF;
                    RETURN NEW;
                END;
                $function$;

                CREATE TRIGGER "TR_MacPools_ProtectAllocation"
                BEFORE UPDATE ON "MacPools"
                FOR EACH ROW EXECUTE FUNCTION "ProtectMacPoolAllocation"();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MacPools");

            migrationBuilder.Sql("DROP FUNCTION \"ProtectMacPoolAllocation\"();");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_IeeeAddressBlocks_Id_StartValue_EndValue",
                table: "IeeeAddressBlocks");
        }
    }
}
