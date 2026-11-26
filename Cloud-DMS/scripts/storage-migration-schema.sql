START TRANSACTION;

CREATE TABLE `StorageMigrationGate` (`Id` int NOT NULL PRIMARY KEY) ENGINE=InnoDB;

INSERT INTO `StorageMigrationGate` (`Id`) VALUES (1);

ALTER TABLE `StorageProviders` ADD `MigrationReservedBytes` bigint NOT NULL DEFAULT 0;

ALTER TABLE `StorageProviders` ADD `MigrationReservedGrantBytes` bigint NOT NULL DEFAULT 0;

ALTER TABLE `StorageProviders` ADD `MigrationRetainedBytes` bigint NOT NULL DEFAULT 0;

CREATE TABLE `StorageMigrationItems` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `JobId` char(36) COLLATE ascii_general_ci NOT NULL,
    `TenantId` char(36) COLLATE ascii_general_ci NOT NULL,
    `FileId` char(36) COLLATE ascii_general_ci NOT NULL,
    `DocumentVersion` bigint NOT NULL,
    `SourceKey` varchar(256) CHARACTER SET utf8mb4 NOT NULL,
    `SourceFingerprint` longtext CHARACTER SET utf8mb4 NOT NULL,
    `DestinationKey` longtext CHARACTER SET utf8mb4 NOT NULL,
    `ParentKey` longtext CHARACTER SET utf8mb4 NOT NULL,
    `ContentType` longtext CHARACTER SET utf8mb4 NOT NULL,
    `SizeBytes` bigint NOT NULL,
    `Sha256` longtext CHARACTER SET utf8mb4 NOT NULL,
    `State` varchar(255) CHARACTER SET utf8mb4 NOT NULL,
    `ProtectedSession` longtext CHARACTER SET utf8mb4 NULL,
    `ConfirmedBytes` bigint NOT NULL,
    `Attempts` int NOT NULL,
    `RetryAfter` datetime(6) NULL,
    `ErrorCode` longtext CHARACTER SET utf8mb4 NOT NULL,
    `SourceDeleted` tinyint(1) NOT NULL,
    `IsArtifact` tinyint(1) NOT NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `UpdatedAt` datetime(6) NULL,
    CONSTRAINT `PK_StorageMigrationItems` PRIMARY KEY (`Id`)
) CHARACTER SET=utf8mb4;

CREATE TABLE `StorageMigrationJobs` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `SourceProviderId` char(36) COLLATE ascii_general_ci NOT NULL,
    `DestinationProviderId` char(36) COLLATE ascii_general_ci NOT NULL,
    `RequestedBy` char(36) COLLATE ascii_general_ci NOT NULL,
    `RequestKey` varchar(128) CHARACTER SET utf8mb4 NOT NULL,
    `State` longtext CHARACTER SET utf8mb4 NOT NULL,
    `ResumeState` longtext CHARACTER SET utf8mb4 NOT NULL,
    `SourceIdentity` longtext CHARACTER SET utf8mb4 NOT NULL,
    `DestinationIdentity` longtext CHARACTER SET utf8mb4 NOT NULL,
    `SourceConfigHash` longtext CHARACTER SET utf8mb4 NOT NULL,
    `DestinationConfigHash` longtext CHARACTER SET utf8mb4 NOT NULL,
    `InventoryHash` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Revision` bigint NOT NULL,
    `TotalBytes` bigint NOT NULL,
    `GrantBytes` bigint NOT NULL,
    `ReservedBytes` bigint NOT NULL,
    `ReservedGrantBytes` bigint NOT NULL,
    `ErrorCode` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Maintenance` tinyint(1) NOT NULL,
    `Participating` tinyint(1) NOT NULL,
    `LeaseOwner` char(36) COLLATE ascii_general_ci NULL,
    `LeaseUntil` datetime(6) NULL,
    `CleanupAfter` datetime(6) NULL,
    `CleanupAuthorized` tinyint(1) NOT NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `UpdatedAt` datetime(6) NULL,
    CONSTRAINT `PK_StorageMigrationJobs` PRIMARY KEY (`Id`)
) CHARACTER SET=utf8mb4;

CREATE TABLE `StorageMigrationTenants` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `JobId` char(36) COLLATE ascii_general_ci NOT NULL,
    `TenantId` char(36) COLLATE ascii_general_ci NOT NULL,
    `CutOver` tinyint(1) NOT NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `UpdatedAt` datetime(6) NULL,
    CONSTRAINT `PK_StorageMigrationTenants` PRIMARY KEY (`Id`)
) CHARACTER SET=utf8mb4;

CREATE INDEX `IX_StorageMigrationItems_JobId_State` ON `StorageMigrationItems` (`JobId`, `State`);

CREATE UNIQUE INDEX `IX_StorageMigrationItems_JobId_TenantId_SourceKey` ON `StorageMigrationItems` (`JobId`, `TenantId`, `SourceKey`);

CREATE INDEX `IX_StorageMigrationJobs_Participating_Maintenance` ON `StorageMigrationJobs` (`Participating`, `Maintenance`);

CREATE UNIQUE INDEX `IX_StorageMigrationJobs_RequestKey` ON `StorageMigrationJobs` (`RequestKey`);

CREATE UNIQUE INDEX `IX_StorageMigrationTenants_JobId_TenantId` ON `StorageMigrationTenants` (`JobId`, `TenantId`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261108103754_AddStorageMigrations', '8.0.25');

COMMIT;

START TRANSACTION;

ALTER TABLE `StorageMigrationJobs` ADD `ProbeCleaned` tinyint(1) NOT NULL DEFAULT FALSE;

ALTER TABLE `StorageMigrationJobs` ADD `ProbeKey` longtext CHARACTER SET utf8mb4 NOT NULL;

ALTER TABLE `StorageMigrationJobs` ADD `ProbeVerified` tinyint(1) NOT NULL DEFAULT FALSE;

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261108105600_AddMigrationPreflightProbe', '8.0.25');

COMMIT;

START TRANSACTION;

CREATE TABLE `StorageMigrationProviderLocks` (
    `ProviderId` char(36) COLLATE ascii_general_ci NOT NULL,
    `JobId` char(36) COLLATE ascii_general_ci NOT NULL,
    CONSTRAINT `PK_StorageMigrationProviderLocks` PRIMARY KEY (`ProviderId`),
    CONSTRAINT `FK_StorageMigrationProviderLocks_StorageMigrationJobs_JobId` FOREIGN KEY (`JobId`) REFERENCES `StorageMigrationJobs` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_StorageMigrationProviderLocks_StorageProviders_ProviderId` FOREIGN KEY (`ProviderId`) REFERENCES `StorageProviders` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE INDEX `IX_StorageMigrationProviderLocks_JobId` ON `StorageMigrationProviderLocks` (`JobId`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261108122034_AddMigrationProviderLocks', '8.0.25');

COMMIT;

START TRANSACTION;

ALTER TABLE `StorageProviders` ADD `MigrationReadOnly` tinyint(1) NOT NULL DEFAULT FALSE;

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261108123846_AddMigrationSourceDrainState', '8.0.25');

COMMIT;

