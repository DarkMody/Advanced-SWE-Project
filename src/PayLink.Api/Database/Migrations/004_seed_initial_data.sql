-- Migration 004: Initial Business Rules Configuration, Catalog Seed, and Demo Users

-- Payment Limits (Section 2.6)
INSERT INTO "PaymentLimits" ("Id", "VerificationLevel", "MinPaymentAmount", "MaxPaymentAmount", "DailyLimitAmount", "Version")
VALUES
    ('11111111-1111-1111-1111-111111111101', 'Basic',    5.00, 10000.00,  5000.00, 1),
    ('11111111-1111-1111-1111-111111111102', 'Verified', 5.00, 10000.00, 30000.00, 1)
ON CONFLICT ("VerificationLevel") DO NOTHING;

-- System Configuration (Section 2.6)
INSERT INTO "SystemConfigurations" ("ConfigKey", "ConfigValue", "Description", "Version", "UpdatedAtUtc")
VALUES
    ('AgentCommissionRate',            '0.40',       'Agent commission as fraction of service fee (40%)', 1, '2026-11-01T00:00:00Z'),
    ('VelocityMaxAttempts',            '5',          'Max payment attempts per account in window before block', 1, '2026-11-01T00:00:00Z'),
    ('VelocityWindowSeconds',          '60',         'Velocity rule sliding window in seconds', 1, '2026-11-01T00:00:00Z'),
    ('VelocityBlockDurationMinutes',   '10',         'Automatic velocity block duration in minutes', 1, '2026-11-01T00:00:00Z'),
    ('BillerTimeoutSeconds',           '10',         'Live biller request timeout in seconds', 1, '2026-11-01T00:00:00Z'),
    ('UnknownRequeryDelaysMinutes',    '1,5,15',     'Re-query schedule in minutes for Unknown payments', 1, '2026-11-01T00:00:00Z'),
    ('NotificationMaxRetries',         '3',          'Maximum retry attempts after initial notification failure', 1, '2026-11-01T00:00:00Z'),
    ('NotificationRetryDelaysSeconds', '30,120,600', 'Delay schedule in seconds for notification retries', 1, '2026-11-01T00:00:00Z')
ON CONFLICT ("ConfigKey") DO NOTHING;

-- Billers (Section 2.4)
INSERT INTO "Billers" ("Id", "Code", "Name", "ProtocolType", "IsActive", "CreatedAtUtc")
VALUES
    ('22222222-2222-2222-2222-222222222201', 'ELECTROCO', 'ElectroCo Electricity', 'REST_JSON',       TRUE,  '2026-11-01T00:00:00Z'),
    ('22222222-2222-2222-2222-222222222202', 'AQUACO',    'AquaCo Water',          'SOAP_XML',        TRUE,  '2026-11-01T00:00:00Z'),
    ('22222222-2222-2222-2222-222222222203', 'TOPUPNET',  'TopUpNet Mobile',       'REST_ASYNC',      TRUE,  '2026-11-01T00:00:00Z'),
    ('22222222-2222-2222-2222-222222222204', 'NETCO',     'NetCo Internet',        'BATCH_CSV',       TRUE,  '2026-11-01T00:00:00Z')
ON CONFLICT ("Code") DO NOTHING;

-- Services
INSERT INTO "Services" ("Id", "BillerId", "Name", "ServiceType", "RequiredFieldsSchema", "MinAmount", "MaxAmount", "IsActive")
VALUES
    ('33333333-3333-3333-3333-333333333301', '22222222-2222-2222-2222-222222222201', 'Electricity Bill Payment', 'Electricity',
     '[{"name":"meter_number","label":"Meter Number","type":"string","pattern":"^[0-9]{6,14}$","required":true}]'::jsonb,
     5.00, 10000.00, TRUE),
    ('33333333-3333-3333-3333-333333333302', '22222222-2222-2222-2222-222222222202', 'Water Bill Payment', 'Water',
     '[{"name":"subscriber_number","label":"Water Subscription Number","type":"string","pattern":"^[A-Za-z0-9]{6,16}$","required":true}]'::jsonb,
     5.00, 10000.00, TRUE),
    ('33333333-3333-3333-3333-333333333303', '22222222-2222-2222-2222-222222222203', 'Mobile Top-Up', 'MobileTopUp',
     '[{"name":"phone_number","label":"Mobile Number","type":"string","pattern":"^01[0125][0-9]{8}$","required":true}]'::jsonb,
     5.00, 10000.00, TRUE),
    ('33333333-3333-3333-3333-333333333304', '22222222-2222-2222-2222-222222222204', 'Home Internet Bill', 'Internet',
     '[{"name":"landlineNumber","label":"Landline Number","type":"string","pattern":"^0[0-9]{8,10}$","required":true}]'::jsonb,
     5.00, 10000.00, TRUE)
ON CONFLICT ("Id") DO NOTHING;

-- Fee Rules (Section 2.6)
INSERT INTO "FeeRules" ("Id", "ServiceId", "CalculationType", "FixedAmount", "PercentageRate", "MinFeeAmount", "TierThreshold", "TierLowFee", "TierHighFee", "Version", "EffectiveFromUtc", "EffectiveToUtc", "UpdatedAtUtc")
VALUES
    ('44444444-4444-4444-4444-444444444401', '33333333-3333-3333-3333-333333333301', 'Fixed',             2.50, NULL,   NULL, NULL,   NULL, NULL, 1, '2026-11-01T00:00:00Z', NULL, '2026-11-01T00:00:00Z'),
    ('44444444-4444-4444-4444-444444444402', '33333333-3333-3333-3333-333333333302', 'Fixed',             2.50, NULL,   NULL, NULL,   NULL, NULL, 1, '2026-11-01T00:00:00Z', NULL, '2026-11-01T00:00:00Z'),
    ('44444444-4444-4444-4444-444444444403', '33333333-3333-3333-3333-333333333303', 'PercentageWithMin', NULL, 0.0150, 1.00, NULL,   NULL, NULL, 1, '2026-11-01T00:00:00Z', NULL, '2026-11-01T00:00:00Z'),
    ('44444444-4444-4444-4444-444444444404', '33333333-3333-3333-3333-333333333304', 'Tiered',            NULL, NULL,   NULL, 200.00, 2.00, 4.00, 1, '2026-11-01T00:00:00Z', NULL, '2026-11-01T00:00:00Z')
ON CONFLICT ("ServiceId", "Version") DO NOTHING;

-- Demo Users, Accounts & Wallets for local testing & evaluation
INSERT INTO "Users" ("Id", "Role", "FullName", "PhoneNumber", "PasswordHash", "TerminalCode", "IsActive", "CreatedAtUtc")
VALUES
    ('aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa1', 'Admin',    'System Admin',     '01000000001', 'DEMO_HASH_ADMIN',    NULL,       TRUE, '2026-11-01T00:00:00Z'),
    ('aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa2', 'Support',  'Support Agent',    '01000000002', 'DEMO_HASH_SUPPORT',  NULL,       TRUE, '2026-11-01T00:00:00Z'),
    ('aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa3', 'Agent',    'Shop Terminal 01', '01000000003', 'DEMO_HASH_AGENT',    'TERM-001', TRUE, '2026-11-01T00:00:00Z'),
    ('aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa4', 'Customer', 'Sara Demo',        '01000000004', 'DEMO_HASH_CUSTOMER', NULL,       TRUE, '2026-11-01T00:00:00Z')
ON CONFLICT ("PhoneNumber") DO NOTHING;

INSERT INTO "Accounts" ("Id", "UserId", "Status", "VerificationLevel", "CreatedAtUtc", "UpdatedAtUtc")
VALUES
    ('bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbb3', 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa3', 'Active', 'Verified', '2026-11-01T00:00:00Z', '2026-11-01T00:00:00Z'),
    ('bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbb4', 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa4', 'Active', 'Basic',    '2026-11-01T00:00:00Z', '2026-11-01T00:00:00Z')
ON CONFLICT ("UserId") DO NOTHING;

INSERT INTO "Wallets" ("Id", "AccountId", "Currency", "CreatedAtUtc")
VALUES
    ('cccccccc-cccc-cccc-cccc-ccccccccccc3', 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbb3', 'EGP', '2026-11-01T00:00:00Z'),
    ('cccccccc-cccc-cccc-cccc-ccccccccccc4', 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbb4', 'EGP', '2026-11-01T00:00:00Z')
ON CONFLICT ("AccountId") DO NOTHING;
