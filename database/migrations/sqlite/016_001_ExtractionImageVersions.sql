-- Apply after 015 inside a caller-owned transaction with foreign_keys=ON.
INSERT INTO ReviewerSchemaMigrations(MigrationID) VALUES ('016_001_ExtractionImageVersions');

CREATE TABLE ReviewerImageArchiveIdentity (
    Singleton INTEGER PRIMARY KEY CHECK (Singleton = 1),
    ArchiveID TEXT NOT NULL
) STRICT;

CREATE TABLE ExtractionSubjectImageVersions (
    SubjectID TEXT NOT NULL REFERENCES ExtractionImageSubjects(SubjectID),
    ImageID TEXT NOT NULL REFERENCES Images(ImageID),
    ObservedUtc TEXT NOT NULL,
    PRIMARY KEY (SubjectID, ImageID)
) STRICT;
CREATE INDEX IX_ExtractionSubjectImageVersions_Image ON ExtractionSubjectImageVersions(ImageID);

-- Saved rows carry their subject IDs. Ordinals are only a projection of the current order.
CREATE TRIGGER ExtractionRuns_UpdateImageSubjectOrdinals
AFTER UPDATE OF ExtractedJson ON ExtractionRuns
WHEN EXISTS (SELECT 1 FROM ExtractionImageSubjects WHERE ExtractionRunID = NEW.ID)
BEGIN
    UPDATE ExtractionImageSubjects SET CurrentOrdinal = NULL WHERE ExtractionRunID = NEW.ID;
    UPDATE ExtractionImageSubjects
    SET CurrentOrdinal = (
        SELECT card.key FROM json_each(NEW.ExtractedJson) card
        WHERE lower(json_extract(card.value, '$.SubjectID')) = ExtractionImageSubjects.SubjectID
    )
    WHERE ExtractionRunID = NEW.ID;
END;

CREATE TRIGGER Images_KeepVerifiedIdentity
BEFORE UPDATE OF ImageID, SourceCode, SourceNamespace, SourceAssetKey, Sha256, ByteLength ON Images
WHEN OLD.Sha256 IS NOT NULL AND (
    NEW.ImageID IS NOT OLD.ImageID OR NEW.SourceCode IS NOT OLD.SourceCode
    OR NEW.SourceNamespace IS NOT OLD.SourceNamespace OR NEW.SourceAssetKey IS NOT OLD.SourceAssetKey
    OR NEW.Sha256 IS NOT OLD.Sha256 OR NEW.ByteLength IS NOT OLD.ByteLength)
BEGIN
    SELECT RAISE(ABORT, 'Verified images require a new identity for changed content');
END;
