CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
    "MigrationId" character varying(150) NOT NULL,
    "ProductVersion" character varying(32) NOT NULL,
    CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY ("MigrationId")
);

START TRANSACTION;
CREATE TABLE "IeeeAddressBlocks" (
    "Id" uuid NOT NULL,
    "Name" character varying(200) NOT NULL,
    "StartValue" bigint NOT NULL,
    "EndValue" bigint NOT NULL,
    "PrefixLength" integer NOT NULL,
    "RegistrationNumber" character varying(200) NOT NULL,
    "Notes" character varying(2000),
    "CreatedAt" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_IeeeAddressBlocks" PRIMARY KEY ("Id"),
    CONSTRAINT "CK_IeeeAddressBlocks_Alignment" CHECK ("StartValue" % (1::bigint << (48 - "PrefixLength")) = 0 AND "EndValue" = "StartValue" + (1::bigint << (48 - "PrefixLength")) - 1),
    CONSTRAINT "CK_IeeeAddressBlocks_Name" CHECK (length(btrim("Name")) > 0),
    CONSTRAINT "CK_IeeeAddressBlocks_PrefixLength" CHECK ("PrefixLength" IN (24, 28, 36)),
    CONSTRAINT "CK_IeeeAddressBlocks_Range" CHECK ("StartValue" >= 0 AND "EndValue" <= 281474976710655 AND "StartValue" <= "EndValue"),
    CONSTRAINT "CK_IeeeAddressBlocks_Registration" CHECK (length(btrim("RegistrationNumber")) > 0),
    CONSTRAINT "CK_IeeeAddressBlocks_Unicast" CHECK ((("StartValue" >> 40) & 3) = 0)
);

CREATE INDEX "IX_IeeeAddressBlocks_StartValue" ON "IeeeAddressBlocks" ("StartValue");

ALTER TABLE "IeeeAddressBlocks"
ADD CONSTRAINT "EX_IeeeAddressBlocks_NoOverlap"
EXCLUDE USING gist (int8range("StartValue", "EndValue", '[]') WITH &&);

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261020175852_InitialAddressBlocks', '10.0.12');

COMMIT;

