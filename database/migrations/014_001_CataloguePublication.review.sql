-- Review only. Enable after approval and explicit target database selection.
DECLARE @Apply bit = 0;
IF @Apply <> 1
    THROW 50200, 'Review-only migration. Execution requires approval.', 1;

SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;

    ALTER TABLE dbo.Products ADD IsPublished bit NOT NULL
        CONSTRAINT DF_Products_IsPublished DEFAULT (1);
    ALTER TABLE dbo.Offers ADD IsPublished bit NOT NULL
        CONSTRAINT DF_Offers_IsPublished DEFAULT (1);

    -- A published offer must reference the published version of its product key.
    -- A NULL marker skips the composite FK for unpublished offers. The original
    -- ProductID FK continues to protect their product association.
    EXEC sys.sp_executesql N'
        ALTER TABLE dbo.Products ADD CONSTRAINT UQ_Products_Publication UNIQUE (ID, IsPublished);
        ALTER TABLE dbo.Offers ADD RequiredProductPublication bit NULL
            CONSTRAINT DF_Offers_RequiredProductPublication DEFAULT (1) WITH VALUES;
    ';
    EXEC sys.sp_executesql N'
        ALTER TABLE dbo.Offers WITH CHECK ADD CONSTRAINT CK_Offers_Publication
            CHECK ((IsPublished = 1 AND RequiredProductPublication IS NOT NULL
                    AND RequiredProductPublication = 1)
                OR (IsPublished = 0 AND RequiredProductPublication IS NULL));
        CREATE INDEX IX_Offers_ProductPublication
            ON dbo.Offers (ProductID, RequiredProductPublication);
        ALTER TABLE dbo.Offers WITH CHECK ADD CONSTRAINT FK_Offers_PublishedProduct
            FOREIGN KEY (ProductID, RequiredProductPublication)
            REFERENCES dbo.Products (ID, IsPublished);
    ';

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
