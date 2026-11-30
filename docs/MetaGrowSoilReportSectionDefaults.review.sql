BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261130200144_AddSoilReportSectionDefaults'
)
BEGIN
    CREATE TABLE [SoilReportSectionDefaults] (
        [TemplateId] int NOT NULL,
        [PreferenceJson] nvarchar(max) NOT NULL,
        [Version] bigint NOT NULL,
        [UpdatedByUserId] nvarchar(450) NOT NULL,
        [UpdatedUtc] datetime2 NOT NULL,
        CONSTRAINT [PK_SoilReportSectionDefaults] PRIMARY KEY ([TemplateId])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261130200144_AddSoilReportSectionDefaults'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261130200144_AddSoilReportSectionDefaults', N'10.0.14');
END;

COMMIT;
GO

