-- Recovery for a partially failed 20261028175949_DropSingleProviderColumns migration.
-- Stop the API first. In MySQL Workbench, select the same database used by the API.
-- Restores ONLY missing legacy prerequisites so the corrected EF migration can run again.
-- Existing column values are not updated. Already-dropped data is NOT recovered.
-- No tables or migration-history records are deleted or updated.
-- If this migration is already recorded as applied, every repair operation is skipped.

SET @dms_repair = NOT EXISTS (SELECT 1 FROM `__EFMigrationsHistory` WHERE `MigrationId` = '20261028175949_DropSingleProviderColumns');

SET @dms_sql = IF(@dms_repair AND NOT EXISTS (SELECT 1 FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'Users' AND COLUMN_NAME = 'ExternalStorageFolderId'), 'ALTER TABLE `Users` ADD COLUMN `ExternalStorageFolderId` varchar(512) NULL', 'SELECT 1');
PREPARE dms_repair_stmt FROM @dms_sql;
EXECUTE dms_repair_stmt;
DEALLOCATE PREPARE dms_repair_stmt;

SET @dms_sql = IF(@dms_repair AND NOT EXISTS (SELECT 1 FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'Tenants' AND COLUMN_NAME = 'ExternalStorageFolderId'), 'ALTER TABLE `Tenants` ADD COLUMN `ExternalStorageFolderId` varchar(512) NULL', 'SELECT 1');
PREPARE dms_repair_stmt FROM @dms_sql;
EXECUTE dms_repair_stmt;
DEALLOCATE PREPARE dms_repair_stmt;

SET @dms_sql = IF(@dms_repair AND NOT EXISTS (SELECT 1 FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'Tenants' AND COLUMN_NAME = 'StorageProviderId'), 'ALTER TABLE `Tenants` ADD COLUMN `StorageProviderId` char(36) CHARACTER SET ascii COLLATE ascii_general_ci NULL', 'SELECT 1');
PREPARE dms_repair_stmt FROM @dms_sql;
EXECUTE dms_repair_stmt;
DEALLOCATE PREPARE dms_repair_stmt;

SET @dms_sql = IF(@dms_repair AND NOT EXISTS (SELECT 1 FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'Folders' AND COLUMN_NAME = 'CloudFolderId'), 'ALTER TABLE `Folders` ADD COLUMN `CloudFolderId` varchar(255) NULL', 'SELECT 1');
PREPARE dms_repair_stmt FROM @dms_sql;
EXECUTE dms_repair_stmt;
DEALLOCATE PREPARE dms_repair_stmt;

SET @dms_sql = IF(@dms_repair AND NOT EXISTS (SELECT 1 FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'Departments' AND COLUMN_NAME = 'ExternalStorageFolderId'), 'ALTER TABLE `Departments` ADD COLUMN `ExternalStorageFolderId` varchar(512) NULL', 'SELECT 1');
PREPARE dms_repair_stmt FROM @dms_sql;
EXECUTE dms_repair_stmt;
DEALLOCATE PREPARE dms_repair_stmt;

SET @dms_sql = IF(@dms_repair AND NOT EXISTS (SELECT 1 FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'Folders' AND INDEX_NAME = 'IX_Folders_CloudFolderId'), 'CREATE INDEX `IX_Folders_CloudFolderId` ON `Folders` (`CloudFolderId`)', 'SELECT 1');
PREPARE dms_repair_stmt FROM @dms_sql;
EXECUTE dms_repair_stmt;
DEALLOCATE PREPARE dms_repair_stmt;

SET @dms_sql = IF(@dms_repair AND NOT EXISTS (SELECT 1 FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'Tenants' AND INDEX_NAME = 'IX_Tenants_StorageProviderId'), 'CREATE INDEX `IX_Tenants_StorageProviderId` ON `Tenants` (`StorageProviderId`)', 'SELECT 1');
PREPARE dms_repair_stmt FROM @dms_sql;
EXECUTE dms_repair_stmt;
DEALLOCATE PREPARE dms_repair_stmt;

SET @dms_sql = IF(@dms_repair AND NOT EXISTS (SELECT 1 FROM information_schema.REFERENTIAL_CONSTRAINTS WHERE CONSTRAINT_SCHEMA = DATABASE() AND TABLE_NAME = 'Tenants' AND CONSTRAINT_NAME = 'FK_Tenants_StorageProviders_StorageProviderId'), 'ALTER TABLE `Tenants` ADD CONSTRAINT `FK_Tenants_StorageProviders_StorageProviderId` FOREIGN KEY (`StorageProviderId`) REFERENCES `StorageProviders` (`Id`) ON DELETE SET NULL', 'SELECT 1');
PREPARE dms_repair_stmt FROM @dms_sql;
EXECUTE dms_repair_stmt;
DEALLOCATE PREPARE dms_repair_stmt;

SELECT CASE WHEN @dms_repair THEN 'Prerequisites restored. Rebuild and restart the API to retry the corrected migration.' ELSE 'Migration already applied; nothing changed.' END AS RecoveryStatus;

