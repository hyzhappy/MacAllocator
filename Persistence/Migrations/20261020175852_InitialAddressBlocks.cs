using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MacAllocator.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialAddressBlocks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "IeeeAddressBlocks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    StartValue = table.Column<long>(type: "bigint", nullable: false),
                    EndValue = table.Column<long>(type: "bigint", nullable: false),
                    PrefixLength = table.Column<int>(type: "integer", nullable: false),
                    RegistrationNumber = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IeeeAddressBlocks", x => x.Id);
                    table.CheckConstraint("CK_IeeeAddressBlocks_Alignment", "\"StartValue\" % (1::bigint << (48 - \"PrefixLength\")) = 0 AND \"EndValue\" = \"StartValue\" + (1::bigint << (48 - \"PrefixLength\")) - 1");
                    table.CheckConstraint("CK_IeeeAddressBlocks_Name", "length(btrim(\"Name\")) > 0");
                    table.CheckConstraint("CK_IeeeAddressBlocks_PrefixLength", "\"PrefixLength\" IN (24, 28, 36)");
                    table.CheckConstraint("CK_IeeeAddressBlocks_Range", "\"StartValue\" >= 0 AND \"EndValue\" <= 281474976710655 AND \"StartValue\" <= \"EndValue\"");
                    table.CheckConstraint("CK_IeeeAddressBlocks_Registration", "length(btrim(\"RegistrationNumber\")) > 0");
                    table.CheckConstraint("CK_IeeeAddressBlocks_Unicast", "((\"StartValue\" >> 40) & 3) = 0");
                });

            migrationBuilder.CreateIndex(
                name: "IX_IeeeAddressBlocks_StartValue",
                table: "IeeeAddressBlocks",
                column: "StartValue");

            // A database constraint, rather than a pre-insert query, also protects concurrent writers.
            // Inclusive endpoints are canonicalized by int8range; adjacent blocks do not overlap.
            migrationBuilder.Sql("""
                ALTER TABLE "IeeeAddressBlocks"
                ADD CONSTRAINT "EX_IeeeAddressBlocks_NoOverlap"
                EXCLUDE USING gist (int8range("StartValue", "EndValue", '[]') WITH &&);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "IeeeAddressBlocks");
        }
    }
}
