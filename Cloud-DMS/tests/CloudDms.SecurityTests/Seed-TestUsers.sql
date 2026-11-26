-- =========================================================================
-- SCRIPT KHỞI TẠO DỮ LIỆU TÀI KHOẢN MẪU CHO TEST BẢO MẬT CLOUD-DMS
-- =========================================================================

USE CloudDms;

-- 1. Tạo Tenant mẫu (Acme Corporation)
INSERT INTO Tenants (Id, Name, Domain, IsActive, CreatedAt)
VALUES ('11111111-1111-1111-1111-111111111111', 'Acme Corporation', 'acme.com', 1, UTC_TIMESTAMP())
ON DUPLICATE KEY UPDATE Name = VALUES(Name);

-- 2. Tạo Department mẫu (IT Department)
INSERT INTO Departments (Id, TenantId, Name, Code, IsActive, CreatedAt)
VALUES ('22222222-2222-2222-2222-222222222222', '11111111-1111-1111-1111-111111111111', 'IT Department', 'IT_DEPT', 1, UTC_TIMESTAMP())
ON DUPLICATE KEY UPDATE Name = VALUES(Name);

-- 3. Tạo Các Roles cơ bản nếu chưa có
INSERT INTO Roles (Id, Name, Description, CreatedAt)
VALUES 
    ('aaaaaaaa-1111-1111-1111-111111111111', 'SystemAdmin', 'Toàn quyền quản trị hệ thống', UTC_TIMESTAMP()),
    ('bbbbbbbb-2222-2222-2222-222222222222', 'TenantAdmin', 'Quản trị viên Tenant', UTC_TIMESTAMP()),
    ('cccccccc-3333-3333-3333-333333333333', 'DepartmentAdmin', 'Trưởng phòng ban', UTC_TIMESTAMP()),
    ('dddddddd-4444-4444-4444-444444444444', 'User', 'Nhân viên thông thường', UTC_TIMESTAMP())
ON DUPLICATE KEY UPDATE Name = VALUES(Name);

-- 4. Tạo 4 Users mẫu
-- Mật khẩu tương ứng:
-- admin@clouddms.com  => Admin@123
-- tenant@acme.com     => Tenant@123
-- deptadmin@acme.com  => DeptAdmin@123
-- user@acme.com       => User@123
INSERT INTO Users (Id, TenantId, DepartmentId, Email, PasswordHash, FirstName, LastName, IsActive, EmailConfirmed, AuthorizationVersion, ProvisioningState, CreatedAt)
VALUES 
    ('10000000-0000-0000-0000-000000000001', NULL, NULL, 'admin@clouddms.com', '$2b$12$gKuz0.Vz2ujXcJ8PWxEkqe7jXfWuLL8ufisbOQhDY8e5jXVY2T/ua', 'System', 'Admin', 1, 1, 1, 0, UTC_TIMESTAMP()),
    ('20000000-0000-0000-0000-000000000002', '11111111-1111-1111-1111-111111111111', NULL, 'tenant@acme.com', '$2b$12$0RbN2iqlsra7pEuHkPdldu4oFvhZ/hPyuELalNS1CuhNST.daTyUu', 'Acme', 'Admin', 1, 1, 1, 0, UTC_TIMESTAMP()),
    ('30000000-0000-0000-0000-000000000003', '11111111-1111-1111-1111-111111111111', '22222222-2222-2222-2222-222222222222', 'deptadmin@acme.com', '$2b$12$YN7dVs/Pm3eWsQu0BnfL1.GsUluRM5hF5cn8b9iCSLSLIZUT5HW1K', 'Dept', 'Leader', 1, 1, 1, 0, UTC_TIMESTAMP()),
    ('40000000-0000-0000-0000-000000000004', '11111111-1111-1111-1111-111111111111', '22222222-2222-2222-2222-222222222222', 'user@acme.com', '$2b$12$l/nwMQFHD2kQHK2W2hzqeexwiCBPLRHcJbLCXGdaCK4Z8CR.xzuJK', 'Regular', 'Staff', 1, 1, 1, 0, UTC_TIMESTAMP())
ON DUPLICATE KEY UPDATE Email = VALUES(Email), PasswordHash = VALUES(PasswordHash);

-- 5. Gán Role cho từng User
INSERT INTO UserRoles (UserId, RoleId)
VALUES 
    ('10000000-0000-0000-0000-000000000001', 'aaaaaaaa-1111-1111-1111-111111111111'),
    ('20000000-0000-0000-0000-000000000002', 'bbbbbbbb-2222-2222-2222-222222222222'),
    ('30000000-0000-0000-0000-000000000003', 'cccccccc-3333-3333-3333-333333333333'),
    ('40000000-0000-0000-0000-000000000004', 'dddddddd-4444-4444-4444-444444444444')
ON DUPLICATE KEY UPDATE RoleId = VALUES(RoleId);

