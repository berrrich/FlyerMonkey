-- Apply inside a caller-owned write transaction with foreign_keys=ON.
-- The version insert rejects repeat application. Roll back on any error.
CREATE TABLE IF NOT EXISTS ReviewerSchemaMigrations (
    MigrationID TEXT PRIMARY KEY,
    AppliedUtc TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
) STRICT;
INSERT INTO ReviewerSchemaMigrations(MigrationID) VALUES ('015_001_ImageLibrary');

CREATE TABLE Images (
    ImageID TEXT PRIMARY KEY,
    SourceCode TEXT NOT NULL CHECK (SourceCode IN ('LegacyReference','FlyerScan','ClassicCrater','CI','KI')),
    SourceNamespace TEXT NOT NULL CHECK (length(SourceNamespace) BETWEEN 1 AND 128),
    SourceAssetKey TEXT NOT NULL CHECK (length(SourceAssetKey) BETWEEN 1 AND 256),
    Sha256 BLOB CHECK (length(Sha256) = 32),
    ByteLength INTEGER CHECK (ByteLength > 0),
    PixelWidth INTEGER,
    PixelHeight INTEGER,
    MediaType TEXT CHECK (length(MediaType) BETWEEN 1 AND 64),
    Lifecycle TEXT NOT NULL CHECK (Lifecycle IN ('Unverified','Available','Missing','Retired')),
    CreatedUtc TEXT NOT NULL,
    Revision INTEGER NOT NULL DEFAULT 0 CHECK (Revision >= 0),
    UNIQUE (SourceNamespace, SourceAssetKey),
    UNIQUE (ImageID, SourceCode),
    CHECK ((PixelWidth IS NULL AND PixelHeight IS NULL) OR
           (PixelWidth IS NOT NULL AND PixelHeight IS NOT NULL AND PixelWidth > 0 AND PixelHeight > 0)),
    CHECK (Lifecycle <> 'Available' OR
           (Sha256 IS NOT NULL AND ByteLength IS NOT NULL AND PixelWidth IS NOT NULL AND MediaType IS NOT NULL)),
    FOREIGN KEY (ImageID) REFERENCES ArtworkOwnership(ImageID) DEFERRABLE INITIALLY DEFERRED
) STRICT;
CREATE INDEX IX_Images_Sha256 ON Images(Sha256) WHERE Sha256 IS NOT NULL;

CREATE TABLE ArtworkOwnership (
    ImageID TEXT PRIMARY KEY,
    SourceCode TEXT NOT NULL,
    Custody TEXT NOT NULL,
    Visibility TEXT NOT NULL,
    CustomerId TEXT,
    AdminUserId TEXT,
    RecordedUtc TEXT NOT NULL,
    FOREIGN KEY (ImageID, SourceCode) REFERENCES Images(ImageID, SourceCode),
    CHECK (
        (Custody = 'Customer' AND Visibility = 'OwnerOnly' AND CustomerId IS NOT NULL AND AdminUserId IS NULL)
        OR (Custody = 'Administrator' AND Visibility = 'StaffOnly' AND CustomerId IS NULL AND AdminUserId IS NOT NULL)
        OR (Custody IN ('Catalogue','Unresolved') AND Visibility = 'StaffOnly' AND CustomerId IS NULL AND AdminUserId IS NULL)
    ),
    CHECK (SourceCode <> 'CI' OR Custody = 'Customer')
) STRICT;
CREATE INDEX IX_ArtworkOwnership_Customer ON ArtworkOwnership(CustomerId);
CREATE INDEX IX_ArtworkOwnership_Admin ON ArtworkOwnership(AdminUserId);

CREATE TABLE ArtworkRightsClaims (
    ClaimID TEXT PRIMARY KEY,
    ImageID TEXT NOT NULL REFERENCES Images(ImageID),
    RightsHolderReference TEXT NOT NULL CHECK (length(RightsHolderReference) > 0),
    EvidenceKey TEXT NOT NULL CHECK (length(EvidenceKey) > 0),
    RecordedUtc TEXT NOT NULL
) STRICT;
CREATE INDEX IX_ArtworkRightsClaims_Image ON ArtworkRightsClaims(ImageID);

CREATE TABLE ArtworkContributors (
    ImageID TEXT NOT NULL REFERENCES Images(ImageID),
    ActorReference TEXT NOT NULL CHECK (length(ActorReference) > 0),
    Contribution TEXT NOT NULL CHECK (Contribution IN ('Creator','Operator')),
    PRIMARY KEY (ImageID, ActorReference, Contribution)
) STRICT;

CREATE TABLE ImageLocations (
    LocationID TEXT PRIMARY KEY,
    ImageID TEXT NOT NULL REFERENCES Images(ImageID),
    StorageNamespace TEXT NOT NULL CHECK (length(StorageNamespace) BETWEEN 1 AND 128),
    ObjectKey TEXT NOT NULL CHECK (length(ObjectKey) BETWEEN 1 AND 1024),
    ObjectVersion TEXT CHECK (length(ObjectVersion) BETWEEN 1 AND 128),
    LocatorHash BLOB NOT NULL CHECK (length(LocatorHash) = 32),
    VerifiedUtc TEXT,
    RetiredUtc TEXT,
    UNIQUE (ImageID, LocatorHash)
) STRICT;

CREATE TABLE ImageLibraryProducts (
    LocalProductID TEXT PRIMARY KEY,
    AzureProductID INTEGER CHECK (AzureProductID BETWEEN 1 AND 2147483647)
) STRICT;
CREATE UNIQUE INDEX UX_ImageLibraryProducts_Azure ON ImageLibraryProducts(AzureProductID) WHERE AzureProductID IS NOT NULL;

CREATE TABLE ProductImages (
    ProductImageID TEXT PRIMARY KEY,
    ProductKey TEXT NOT NULL REFERENCES ImageLibraryProducts(LocalProductID),
    ImageID TEXT NOT NULL REFERENCES Images(ImageID),
    Role TEXT NOT NULL CHECK (Role IN ('Primary','Alternate','CreativeReference')),
    SortOrder INTEGER NOT NULL DEFAULT 0 CHECK (SortOrder >= 0),
    CreatedUtc TEXT NOT NULL,
    RemovedUtc TEXT,
    Revision INTEGER NOT NULL DEFAULT 0 CHECK (Revision >= 0)
) STRICT;
CREATE UNIQUE INDEX UX_ProductImages_Active ON ProductImages(ProductKey, ImageID, Role) WHERE RemovedUtc IS NULL;
CREATE UNIQUE INDEX UX_ProductImages_Primary ON ProductImages(ProductKey) WHERE RemovedUtc IS NULL AND Role = 'Primary';
CREATE INDEX IX_ProductImages_Image ON ProductImages(ImageID);

CREATE TABLE Classifications (
    Code TEXT PRIMARY KEY CHECK (length(Code) BETWEEN 1 AND 64),
    DisplayName TEXT NOT NULL CHECK (length(DisplayName) BETWEEN 1 AND 128)
) STRICT;
CREATE TABLE ImageClassifications (
    ImageID TEXT NOT NULL REFERENCES Images(ImageID),
    Code TEXT NOT NULL REFERENCES Classifications(Code),
    AssignedUtc TEXT NOT NULL,
    PRIMARY KEY (ImageID, Code)
) STRICT;
CREATE INDEX IX_ImageClassifications_Code ON ImageClassifications(Code);

CREATE TABLE FlyerPages (
    PageID TEXT PRIMARY KEY,
    SourceNamespace TEXT NOT NULL CHECK (length(SourceNamespace) BETWEEN 1 AND 128),
    SourcePageKey TEXT NOT NULL CHECK (length(SourcePageKey) BETWEEN 1 AND 256),
    PageNumber INTEGER CHECK (PageNumber > 0),
    Revision INTEGER NOT NULL DEFAULT 0 CHECK (Revision >= 0),
    UNIQUE (SourceNamespace, SourcePageKey)
) STRICT;
CREATE TABLE FlyerPageImages (
    PageImageID TEXT PRIMARY KEY,
    PageID TEXT NOT NULL REFERENCES FlyerPages(PageID),
    ImageID TEXT NOT NULL REFERENCES Images(ImageID),
    Role TEXT NOT NULL CHECK (Role IN ('FullScan','Illustration','Crop')),
    SortOrder INTEGER NOT NULL DEFAULT 0 CHECK (SortOrder >= 0),
    CreatedUtc TEXT NOT NULL,
    RemovedUtc TEXT,
    Revision INTEGER NOT NULL DEFAULT 0 CHECK (Revision >= 0)
) STRICT;
CREATE UNIQUE INDEX UX_FlyerPageImages_Active ON FlyerPageImages(PageID, ImageID, Role) WHERE RemovedUtc IS NULL;
CREATE INDEX IX_FlyerPageImages_Image ON FlyerPageImages(ImageID);

CREATE TABLE ExtractionImageSubjects (
    SubjectID TEXT PRIMARY KEY,
    ExtractionRunID INTEGER NOT NULL REFERENCES ExtractionRuns(ID),
    LocalProductID TEXT NOT NULL REFERENCES ImageLibraryProducts(LocalProductID),
    CurrentOrdinal INTEGER CHECK (CurrentOrdinal >= 0),
    LegacyRowFingerprint BLOB CHECK (length(LegacyRowFingerprint) = 32),
    AzureOfferID INTEGER CHECK (AzureOfferID > 0)
) STRICT;
CREATE UNIQUE INDEX UX_ExtractionImageSubjects_Ordinal ON ExtractionImageSubjects(ExtractionRunID, CurrentOrdinal)
    WHERE CurrentOrdinal IS NOT NULL;
CREATE INDEX IX_ExtractionImageSubjects_Product ON ExtractionImageSubjects(LocalProductID);

CREATE TABLE ExtractionFlyerPages (
    ExtractionRunID INTEGER PRIMARY KEY REFERENCES ExtractionRuns(ID),
    PageID TEXT NOT NULL REFERENCES FlyerPages(PageID)
) STRICT;
CREATE INDEX IX_ExtractionFlyerPages_Page ON ExtractionFlyerPages(PageID);

CREATE TABLE ImageMatchCandidates (
    CandidateID TEXT PRIMARY KEY,
    LeftImageID TEXT NOT NULL REFERENCES Images(ImageID),
    RightImageID TEXT NOT NULL REFERENCES Images(ImageID),
    Method TEXT NOT NULL CHECK (length(Method) BETWEEN 1 AND 32),
    ModelVersion TEXT NOT NULL CHECK (length(ModelVersion) BETWEEN 1 AND 128),
    ScoreBps INTEGER CHECK (ScoreBps BETWEEN 0 AND 10000),
    State TEXT NOT NULL CHECK (State IN ('Pending','Accepted','Rejected','Superseded')),
    CreatedUtc TEXT NOT NULL,
    DecidedUtc TEXT,
    DecidedByUserId TEXT,
    CHECK (LeftImageID < RightImageID),
    UNIQUE (LeftImageID, RightImageID, Method, ModelVersion)
) STRICT;
CREATE INDEX IX_ImageMatchCandidates_Left ON ImageMatchCandidates(LeftImageID, State);
CREATE INDEX IX_ImageMatchCandidates_Right ON ImageMatchCandidates(RightImageID, State);

CREATE TABLE ImageSyncQueue (
    OperationID TEXT PRIMARY KEY,
    DeviceID TEXT NOT NULL,
    Sequence INTEGER NOT NULL CHECK (Sequence >= 0),
    ImageID TEXT NOT NULL REFERENCES Images(ImageID),
    OperationCode TEXT NOT NULL CHECK (length(OperationCode) BETWEEN 1 AND 32),
    Payload TEXT NOT NULL CHECK (json_valid(Payload)),
    PayloadHash BLOB NOT NULL CHECK (length(PayloadHash) = 32),
    ExpectedRevision INTEGER CHECK (ExpectedRevision >= 0),
    DependsOnOperationID TEXT REFERENCES ImageSyncQueue(OperationID),
    State TEXT NOT NULL CHECK (State IN ('WaitingForMapping','Pending','InFlight','Retry','Conflict','Applied','Blocked')),
    Attempts INTEGER NOT NULL DEFAULT 0 CHECK (Attempts >= 0),
    CreatedUtc TEXT NOT NULL,
    NextAttemptUtc TEXT,
    LeaseExpiresUtc TEXT,
    RemoteRevision INTEGER CHECK (RemoteRevision >= 0),
    ErrorCode TEXT CHECK (length(ErrorCode) BETWEEN 1 AND 64),
    CHECK (DependsOnOperationID IS NULL OR DependsOnOperationID <> OperationID),
    UNIQUE (DeviceID, Sequence)
) STRICT;
CREATE INDEX IX_ImageSyncQueue_Ready ON ImageSyncQueue(State, NextAttemptUtc, Sequence);
CREATE INDEX IX_ImageSyncQueue_Image ON ImageSyncQueue(ImageID);
CREATE INDEX IX_ImageSyncQueue_Dependency ON ImageSyncQueue(DependsOnOperationID);
