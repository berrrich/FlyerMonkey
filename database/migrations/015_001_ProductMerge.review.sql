-- Review only. Apply after catalogue publication and explicit target approval.
DECLARE @Apply bit = 0;
IF @Apply <> 1
    THROW 50210, 'Review-only merge migration. Execution requires approval.', 1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
CREATE TABLE dbo.ProductMerges (
    SourceProductID int NOT NULL CONSTRAINT PK_ProductMerges PRIMARY KEY,
    CanonicalProductID int NOT NULL,
    MergedUtc datetime2 NOT NULL CONSTRAINT DF_ProductMerges_MergedUtc DEFAULT SYSUTCDATETIME(),
    AdministratorTenant uniqueidentifier NOT NULL,
    AdministratorSubject uniqueidentifier NOT NULL,
    CONSTRAINT CK_ProductMerges_Different CHECK (SourceProductID <> CanonicalProductID),
    CONSTRAINT FK_ProductMerges_Source FOREIGN KEY (SourceProductID) REFERENCES dbo.Products(ID),
    CONSTRAINT FK_ProductMerges_Canonical FOREIGN KEY (CanonicalProductID) REFERENCES dbo.Products(ID)
);
CREATE INDEX IX_ProductMerges_Canonical ON dbo.ProductMerges (CanonicalProductID);
EXEC(N'
CREATE TRIGGER dbo.TR_Products_PreventMergedPublication ON dbo.Products AFTER UPDATE AS
BEGIN
    SET NOCOUNT ON;
    IF UPDATE(IsPublished) AND EXISTS (
        SELECT 1 FROM inserted i JOIN dbo.ProductMerges m ON m.SourceProductID = i.ID WHERE i.IsPublished = 1
    ) THROW 50211, ''A merged source cannot be published.'', 1;
END;');
EXEC(N'
CREATE TRIGGER dbo.TR_Offers_PreventMergedAssociation ON dbo.Offers AFTER INSERT, UPDATE AS
BEGIN
    SET NOCOUNT ON;
    IF UPDATE(ProductID) AND EXISTS (
        SELECT 1 FROM inserted i JOIN dbo.ProductMerges m WITH (HOLDLOCK) ON m.SourceProductID = i.ProductID
    ) THROW 50212, ''An offer cannot be assigned to a merged source.'', 1;
END;');
COMMIT TRANSACTION;
