START TRANSACTION;

CREATE TABLE `ArchiveMembers` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `TenantId` char(36) COLLATE ascii_general_ci NOT NULL,
    `PackageFileId` char(36) COLLATE ascii_general_ci NOT NULL,
    `DocumentVersion` bigint NOT NULL,
    `Path` varchar(512) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
    `ParentPath` varchar(512) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
    `Name` varchar(512) CHARACTER SET utf8mb4 NOT NULL,
    `IsDirectory` tinyint(1) NOT NULL,
    `SizeBytes` bigint NOT NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `UpdatedAt` datetime(6) NULL,
    CONSTRAINT `PK_ArchiveMembers` PRIMARY KEY (`Id`),
    CONSTRAINT `FK_ArchiveMembers_FileEntries_TenantId_PackageFileId` FOREIGN KEY (`TenantId`, `PackageFileId`) REFERENCES `FileEntries` (`TenantId`, `Id`) ON DELETE CASCADE
) CHARACTER SET=utf8mb4;

CREATE UNIQUE INDEX `IX_ArchiveMembers_TenantId_PackageFileId_DocumentVersion_Path` ON `ArchiveMembers` (`TenantId`, `PackageFileId`, `DocumentVersion`, `Path`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261030152944_AddArchiveMembers', '8.0.25');

COMMIT;

