-- LOCAL DEVELOPMENT ONLY. Apply migrations and seed roles before running.
-- Run once in a new MySQL Workbench query tab. Do not disable foreign keys.
-- Demo password for both accounts: ShareTest@123
USE clouddms;

-- This must return exactly one Employee role before executing the inserts.
SELECT Id, Name FROM Roles WHERE Name = 'Employee';

SET @employee_role = (SELECT Id FROM Roles WHERE Name = 'Employee');
SET @provider = '70ab0000-0000-4000-8000-000000000001';
SET @tenant = '70ab0000-0000-4000-8000-000000000002';
SET @department = '70ab0000-0000-4000-8000-000000000003';
SET @alice = '70ab0000-0000-4000-8000-000000000004';
SET @bob = '70ab0000-0000-4000-8000-000000000005';
SET @demo_hash = '$2a$11$VXbNzQ1Q7Rep.LY1faJjpO0KZX/wBcuM3BAw5x7tD6xqNiRSzr/.y';
SET @now = UTC_TIMESTAMP(6);

START TRANSACTION;

INSERT INTO StorageProviders
    (Id, Name, Type, ConfigEncrypted, TotalCapacityBytes, UsedCapacityBytes,
     StagingUsedBytes, IsActive, Status, CreatedAt)
VALUES
    (@provider, 'Share Test Local', 0, '', 1073741824, 0, 0, 1, 'Connected', @now);

INSERT INTO Tenants
    (Id, Name, Code, StorageProviderId, StorageQuotaBytes, StorageUsedBytes, IsActive, CreatedAt)
VALUES
    (@tenant, 'Share Test Organization', 'SHARE-TEST', @provider, 1073741824, 0, 1, @now);

INSERT INTO Departments
    (Id, TenantId, Name, Code, IsActive, QuotaBytes, UsedBytes,
     StorageQuotaBytes, StorageUsedBytes, CreatedAt)
VALUES
    (@department, @tenant, 'Share Test Department', 'SHARE-TEST', 1, 1073741824, 0, 0, 0, @now);

INSERT INTO Users
    (Id, TenantId, DepartmentId, Email, PasswordHash, FirstName, LastName,
     IsActive, EmailConfirmed, AuthorizationVersion, ProvisioningState, CreatedAt)
VALUES
    (@alice, @tenant, @department, 'alice.share@example.test', @demo_hash,
     'Alice', 'Share Test', 1, 1, 1, 'Ready', @now),
    (@bob, @tenant, @department, 'bob.share@example.test', @demo_hash,
     'Bob', 'Share Test', 1, 1, 1, 'Ready', @now);

INSERT INTO UserRoles (Id, UserId, RoleId, CreatedAt)
VALUES
    ('70ab0000-0000-4000-8000-000000000006', @alice, @employee_role, @now),
    ('70ab0000-0000-4000-8000-000000000007', @bob, @employee_role, @now);

INSERT INTO UserStorageQuotas (Id, UserId, DepartmentId, QuotaBytes, UsedBytes, CreatedAt)
VALUES
    ('70ab0000-0000-4000-8000-000000000008', @alice, @department, 104857600, 0, @now),
    ('70ab0000-0000-4000-8000-000000000009', @bob, @department, 104857600, 0, @now);

-- Inspect the inserts BEFORE committing. Both accounts must have Employee role.
SELECT u.Email, u.IsActive, u.EmailConfirmed, r.Name AS RoleName, q.QuotaBytes
FROM Users u
JOIN UserRoles ur ON ur.UserId = u.Id
JOIN Roles r ON r.Id = ur.RoleId
JOIN UserStorageQuotas q ON q.UserId = u.Id
WHERE u.Id IN (@alice, @bob);

-- Execute COMMIT separately only after all statements succeeded.
-- If any statement failed, execute ROLLBACK instead.
-- COMMIT;

-- OPTIONAL API-ONLY FIXTURE: run this separately AFTER committing the base data.
-- There is no backing object. Pending deliberately prevents content access.
-- Do not set ScanStatus to Clean to bypass the scanning pipeline.
-- INSERT INTO FileEntries
--     (Id, TenantId, DepartmentId, OwnerId, Name, StorageKey, ContentType,
--      SizeBytes, ScanStatus, IsDeleted, Lifecycle, AuthorizationVersion,
--      DocumentVersion, StorageProviderId, CreatedAt)
-- VALUES
--     ('70ab0000-0000-4000-8000-000000000010',
--      '70ab0000-0000-4000-8000-000000000002',
--      '70ab0000-0000-4000-8000-000000000003',
--      '70ab0000-0000-4000-8000-000000000004',
--      'share-api-fixture.txt', 'test-fixtures/share-api-fixture.txt', 'text/plain',
--      0, 'Pending', 0, 'Active', 1, 1,
--      '70ab0000-0000-4000-8000-000000000001', UTC_TIMESTAMP(6));
