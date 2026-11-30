using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FlyerMonkey.ImageLibrary;
using FlyerMonkey.Reviewer.Windows;
using FlyerMonkey.Reviewer.Windows.Models;
using FlyerMonkey.Reviewer.Windows.Services;
using Microsoft.Data.Sqlite;

if (args.Length != 1)
    throw new ArgumentException("Pass the existing Reviewer database as a read-only backup source.");

const string utc = "2026-11-30T00:00:00.0000000Z";
var sourcePath = Path.GetFullPath(args[0]);
var sourceHash = FileHash(sourcePath);
var fixture = Directory.CreateTempSubdirectory("reviewer-image-library-");
var database = Path.Combine(fixture.FullName, "copy.db");
try
{
    using (var source = Open(sourcePath, SqliteOpenMode.ReadOnly))
    using (var copy = Open(database, SqliteOpenMode.ReadWriteCreate))
        source.BackupDatabase(copy);

    using var db = Open(database, SqliteOpenMode.ReadWrite);
    Execute(db, $"INSERT INTO ReviewerFlyerStatus VALUES ('fixture-status', 1, '{utc}')");
    var baseline = LegacySnapshot(db);
    var migration = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "015_001_ImageLibrary.sql"));
    using (var rollback = db.BeginTransaction())
    {
        Execute(db, migration, rollback);
        rollback.Rollback();
    }
    Check(Scalar(db, "SELECT COUNT(*) FROM sqlite_schema WHERE name = 'Images'") is 0L, "DDL rolls back as a unit");
    using (var transaction = db.BeginTransaction())
    {
        Execute(db, migration, transaction);
        transaction.Commit();
    }
    Check(LegacySnapshot(db) == baseline, "original table definitions, extraction rows, JSON, status and SQLite version preserved");
    using (var repeat = db.BeginTransaction())
    {
        Reject(() => Execute(db, migration, repeat), "repeat migration rejected by its version key", extendedCode: 1555);
        repeat.Rollback();
    }
    Check(Scalar(db, "SELECT COUNT(*) FROM ReviewerSchemaMigrations") is 1L, "exactly one migration recorded");

    var archive = Directory.CreateDirectory(Path.Combine(fixture.FullName, "ProductImages"));
    var sidecars = archive.CreateSubdirectory("provenance");
    var privateDirectory = Directory.CreateDirectory(Path.Combine(fixture.FullName, "CustomerCraterArt"));
    var privateImage = Path.Combine(privateDirectory.FullName, "private.jpg");
    var classic = Path.Combine(archive.FullName, "classic.jpg");
    var legacy = Path.Combine(archive.FullName, "legacy.jpg");
    var missing = Path.Combine(archive.FullName, "missing.jpg");
    var corrupt = Path.Combine(archive.FullName, "corrupt.jpg");
    var altered = Path.Combine(archive.FullName, "altered.jpg");
    WriteJpeg(classic);
    WriteJpeg(legacy);
    WriteJpeg(privateImage);
    WriteJpeg(altered);
    File.WriteAllText(corrupt, "invalid JPEG");
    var artwork = Guid.NewGuid().ToString("N");
    var detached = Guid.NewGuid().ToString("N");
    WriteSidecar(artwork, classic, FileHash(classic));
    WriteSidecar(detached, altered, new string('0', 64));
    File.WriteAllText(Path.Combine(sidecars.FullName, "broken.json"), "{");

    var save = new ExtractionSaveService(database);
    var flyer = new FlyerFile { Retailer = "Fixture", FileName = "fixture.pdf" };
    var page = new FlyerPage { FileName = "page.pdf", PageNumber = 1 };
    var product = new ExtractedProduct { ProductName = "Milk", Price = "$2.50", ImageFilePath = classic, ArtworkId = artwork };
    var products = new[]
    {
        product,
        new() { ProductName = "Cream", ImageFilePath = classic },
        new() { ProductName = "Jam", ImageFilePath = legacy },
        new() { ProductName = "Toast", ImageFilePath = missing },
        new() { ProductName = "Crackers", ImageFilePath = corrupt },
        new() { ProductName = "Private fixture", ImageFilePath = privateImage },
        new() { ProductName = "Ambiguous", ImageFilePath = classic, ArtworkId = Guid.NewGuid().ToString("N") }
    };
    await save.SaveAsync(flyer, page, products);
    var run = (long)Scalar(db, "SELECT MAX(ID) FROM ExtractionRuns")!;
    product.Brand = "Edited";
    await save.UpdateSavedExtractionAsync(run, products);
    var fixtureSnapshot = LegacySnapshot(db);
    var copyHash = FileHash(database);
    var fileSnapshot = SnapshotFiles(fixture.FullName);
    var report = BackfillPreview.Read(database, archive.FullName);
    var json = JsonSerializer.Serialize(report);
    Check(json == JsonSerializer.Serialize(BackfillPreview.Read(database, archive.FullName)), "preview produces identical output on rerun");
    Check(report.References.Where(row => row.ExtractionRunID == run).Select(row => row.State).SequenceEqual(
        ["Verified", "Verified", "Verified", "Missing", "UnreadableImage", "UnresolvedPath", "UnresolvedArtworkId"]),
        "preview resolves verified, legacy, missing, corrupt, private and mismatched references");
    Check(report.Assets.Any(asset => asset.SourceAssetKey == artwork && asset.SourceCode == "ClassicCrater" &&
        asset.Sha256 == FileHash(classic) && asset.Width == 2 && asset.Height == 2), "Classic sidecar and image bytes agree");
    Check(report.Assets.Any(asset => asset.SourceAssetKey == detached && asset.State == "SidecarHashUnverified") &&
        report.ArchiveIssues.Any(issue => issue.State == "UnreadableSidecar"), "detached archive and malformed sidecar reported");
    Check(!json.Contains("private.jpg") && !json.Contains("fixture private prompt"), "preview omits private paths and prompts");
    Check(FileHash(database) == copyHash && fixtureSnapshot == LegacySnapshot(db) &&
        SnapshotFiles(fixture.FullName) == fileSnapshot, "preview preserves database bytes, metadata files and image files");

    var commit = new SqlCommitService(database);
    var restored = await commit.LoadProductsAsync(new SavedExtraction { Id = checked((int)run) });
    Check(restored[0].Brand == "Edited" && restored[0].ImageFilePath == classic, "Reviewer Save and Commit load preserve legacy JSON");
    await commit.ClaimAsync(run);
    Check(Scalar(db, $"SELECT Status FROM ExtractionRuns WHERE ID = {run}") is "Committing", "Reviewer Commit claim works");
    await RejectWorkflow(() => save.SaveAsync(flyer, page, products), "Reviewer Save cannot overwrite claimed data");
    await RejectWorkflow(() => commit.ClaimAsync(run), "uncertain Commit cannot be claimed again");
    await commit.MarkCommittedAsync(run);
    Check(Scalar(db, $"SELECT Status FROM ExtractionRuns WHERE ID = {run} AND CommittedUtc IS NOT NULL") is "Committed",
        "Reviewer Commit acknowledgement works locally");
    await RejectWorkflow(() => commit.ClaimAsync(run), "committed extraction cannot be claimed again");

    var imageA = "10000000-0000-4000-8000-000000000001";
    var imageB = "10000000-0000-4000-8000-000000000002";
    var imageCi = "10000000-0000-4000-8000-000000000003";
    var productA = Guid.NewGuid();
    var productB = Guid.NewGuid();
    var customer = Guid.NewGuid();
    var pageID = Guid.NewGuid();
    const string payload = """{"version":1}""";
    using (var transaction = db.BeginTransaction())
    {
        Execute(db, Image(imageA, "ClassicCrater") + Image(imageB, "ClassicCrater") + Image(imageCi, "CI"), transaction);
        Execute(db, $"""
            INSERT INTO ArtworkOwnership VALUES
                ('{imageA}','ClassicCrater','Catalogue','StaffOnly',NULL,NULL,'{utc}'),
                ('{imageB}','ClassicCrater','Unresolved','StaffOnly',NULL,NULL,'{utc}'),
                ('{imageCi}','CI','Customer','OwnerOnly','{customer}',NULL,'{utc}');
            INSERT INTO ImageLibraryProducts VALUES ('{productA}',NULL), ('{productB}',42);
            INSERT INTO ProductImages (ProductImageID,ProductKey,ImageID,Role,CreatedUtc) VALUES
                ('{Guid.NewGuid()}','{productA}','{imageA}','Primary','{utc}'),
                ('{Guid.NewGuid()}','{productA}','{imageB}','Alternate','{utc}'),
                ('{Guid.NewGuid()}','{productB}','{imageA}','Primary','{utc}');
            INSERT INTO Classifications VALUES ('package','Package'), ('artwork','Artwork');
            INSERT INTO ImageClassifications VALUES ('{imageA}','package','{utc}'), ('{imageA}','artwork','{utc}');
            INSERT INTO FlyerPages (PageID,SourceNamespace,SourcePageKey,PageNumber) VALUES ('{pageID}','fixture','page-1',1);
            INSERT INTO FlyerPageImages (PageImageID,PageID,ImageID,Role,CreatedUtc)
                VALUES ('{Guid.NewGuid()}','{pageID}','{imageA}','Illustration','{utc}');
            INSERT INTO ExtractionFlyerPages VALUES ({run},'{pageID}');
            INSERT INTO ExtractionImageSubjects (SubjectID,ExtractionRunID,LocalProductID,CurrentOrdinal,AzureOfferID)
                VALUES ('{Guid.NewGuid()}',{run},'{productA}',0,2147483648);
            INSERT INTO ImageMatchCandidates (CandidateID,LeftImageID,RightImageID,Method,ModelVersion,ScoreBps,State,CreatedUtc)
                VALUES ('{Guid.NewGuid()}','{imageA}','{imageB}','Visual','fixture-v1',9250,'Pending','{utc}');
            INSERT INTO ArtworkContributors VALUES ('{imageCi}','{customer}','Operator');
            INSERT INTO ImageSyncQueue (OperationID,DeviceID,Sequence,ImageID,OperationCode,Payload,PayloadHash,State,CreatedUtc)
                VALUES ('{Guid.NewGuid()}','{Guid.NewGuid()}',1,'{imageA}','CreateImage','{payload}',
                    X'{Convert.ToHexString(SHA256.HashData("""{"version":1}"""u8))}','WaitingForMapping','{utc}');
            """, transaction);
        transaction.Commit();
    }
    Check(Scalar(db, $"SELECT COUNT(*) FROM ProductImages WHERE ProductKey = '{productA}'") is 2L, "one product can use many images");
    Check(Scalar(db, $"SELECT COUNT(*) FROM ProductImages WHERE ImageID = '{imageA}'") is 2L, "one image can serve multiple products");
    Check(Scalar(db, $"SELECT COUNT(*) FROM ImageClassifications WHERE ImageID = '{imageA}'") is 2L, "image supports multiple classifications");
    Check(Scalar(db, $"SELECT ImageID FROM FlyerPageImages JOIN ExtractionFlyerPages USING (PageID) WHERE ExtractionRunID = {run}") as string == imageA,
        "an extraction can resolve an assigned flyer-page image");
    Check(Scalar(db, "SELECT AzureOfferID FROM ExtractionImageSubjects") is 2147483648L, "local subjects can map to Azure bigint offer IDs");
    Check(Scalar(db, "SELECT State FROM ImageMatchCandidates") is "Pending", "duplicate suggestions are stored separately");
    Check(Scalar(db, "SELECT State FROM ImageSyncQueue") is "WaitingForMapping", "offline intent is recorded");
    Check(Scalar(db, "SELECT COUNT(*) FROM ArtworkRightsClaims") is 0L, "operator and customer entitlement create no rights claim");
    Reject(() => Execute(db, $"UPDATE ArtworkOwnership SET Custody='Catalogue', Visibility='StaffOnly', CustomerId=NULL WHERE ImageID='{imageCi}'"),
        "CI cannot be reclassified as staff catalogue custody");
    Reject(() => Execute(db, Image(Guid.NewGuid().ToString(), "ClassicCrater")), "image cannot be committed without custody");
    Reject(() => Execute(db,
        $"INSERT INTO ProductImages (ProductImageID,ProductKey,ImageID,Role,CreatedUtc) VALUES ('{Guid.NewGuid()}','{productA}','{imageB}','Primary','{utc}')"),
        "duplicate primary rejected");
    Check(Scalar(db, "PRAGMA foreign_key_check") is null && Scalar(db, "PRAGMA integrity_check") is "ok", "database and foreign keys pass integrity checks");
    await CheckDurableVersions();
    Check(FileHash(sourcePath) == sourceHash, "source Reviewer database bytes unchanged");

    async Task CheckDurableVersions()
    {
        var migration016 = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "016_001_ExtractionImageVersions.sql"));
        using (var transaction = db.BeginTransaction())
        {
            Execute(db, migration016, transaction);
            transaction.Commit();
        }
        var legacyFlyer = new FlyerFile { Retailer = "Fixture", FileName = "legacy.pdf" };
        var legacyPage = new FlyerPage { FileName = "legacy-page.pdf", PageNumber = 1 };
        await save.SaveAsync(legacyFlyer, legacyPage, new[]
        {
            new ExtractedProduct { ProductName = "Bread", ImageFilePath = legacy },
            new ExtractedProduct { ProductName = "Jam", ImageFilePath = legacy }
        });
        var legacyRun = (long)Scalar(db, "SELECT MAX(ID) FROM ExtractionRuns")!;
        Execute(db, $"""
            UPDATE ExtractionRuns
            SET ExtractedJson = json_set(json_remove(ExtractedJson,'$[0].SubjectID','$[1].SubjectID'),'$[0].OldField','preserve me')
            WHERE ID = {legacyRun};
            """);
        var originalSnapshot = (string)Scalar(db, $"SELECT ExtractedJson FROM ExtractionRuns WHERE ID={legacyRun}")!;
        var read = new ExtractionReadService(database);
        var first = (await read.GetProductsAsync(legacyFlyer.FileName, legacyPage.FileName))!;
        var repeat = (await commit.LoadProductsAsync(new SavedExtraction { Id = legacyRun }));
        Check(first.Select(row => row.SubjectID).SequenceEqual(repeat.Select(row => row.SubjectID))
            && first.Select(row => row.SubjectID).Distinct().Count() == 2
            && (string?)Scalar(db, $"SELECT ExtractedJson FROM ExtractionRuns WHERE ID={legacyRun}") == originalSnapshot,
            "legacy IDs are consistent across both read paths and reads do not update the database");

        var versionRoot = Path.Combine(fixture.FullName, "Versions");
        var archiveID = Guid.NewGuid();
        var archiveBefore = SnapshotFiles(archive.FullName);
        ExtractionImageImport.ImportCopy(database, archive.FullName, archiveID, versionRoot);
        string CurrentImage(Guid subject) => (string)Scalar(db, $"""
            SELECT ImageID FROM ProductImages JOIN ExtractionImageSubjects ON ProductKey=LocalProductID
            WHERE SubjectID='{subject:D}' AND Role='Primary' AND RemovedUtc IS NULL
            """)!;
        var oldImage = CurrentImage(first[0].SubjectID);
        Check(oldImage == CurrentImage(first[1].SubjectID) && SnapshotFiles(archive.FullName) == archiveBefore,
            "legacy rows share a verified image and import leaves archive files unchanged");
        var oldVersion = Directory.GetFiles(Path.Combine(versionRoot, oldImage)).Single();
        var oldHash = FileHash(oldVersion);
        var count = (long)Scalar(db, "SELECT COUNT(*) FROM Images")!;
        var versionSnapshot = SnapshotFiles(versionRoot);
        ExtractionImageImport.ImportCopy(database, archive.FullName, archiveID, versionRoot);
        Check((long)Scalar(db, "SELECT COUNT(*) FROM Images")! == count && SnapshotFiles(versionRoot) == versionSnapshot,
            "repeated imports preserve image IDs and version files");

        var editable = (await read.GetProductsAsync(legacyFlyer.FileName, legacyPage.FileName))!;
        editable[0].ProductName = "Edited bread";
        editable.Reverse();
        await save.UpdateSavedExtractionAsync(legacyRun, editable);
        var after = await commit.LoadProductsAsync(new SavedExtraction { Id = legacyRun });
        Check(after[1].SubjectID == first[0].SubjectID && after[1].ProductName == "Edited bread"
            && after[1].AdditionalExtractionData!["OldField"].GetString() == "preserve me"
            && Scalar(db, $"SELECT CurrentOrdinal FROM ExtractionImageSubjects WHERE SubjectID='{first[0].SubjectID:D}'") is 1L
            && CurrentImage(after[1].SubjectID) == oldImage, "reorder and edit preserve identity, old JSON fields and image links");
        await commit.ClaimAsync(legacyRun);
        await commit.MarkCommittedAsync(legacyRun);
        Check((await commit.LoadProductsAsync(new SavedExtraction { Id = legacyRun }))[1].SubjectID == first[0].SubjectID,
            "Commit preserves extraction subject IDs");

        WriteJpeg(legacy, pixel: 255);
        var changedHash = FileHash(legacy);
        ExtractionImageImport.ImportCopy(database, archive.FullName, archiveID, versionRoot);
        Check(changedHash != oldHash && FileHash(oldVersion) == oldHash && FileHash(legacy) == changedHash
            && (long)Scalar(db, "SELECT COUNT(*) FROM Images")! == count + 1,
            "changed bytes at a legacy path receive a new immutable image version");
        Check(CurrentImage(first[0].SubjectID) == oldImage && CurrentImage(first[1].SubjectID) == oldImage
            && Scalar(db, $"SELECT COUNT(*) FROM ExtractionSubjectImageVersions WHERE SubjectID='{first[0].SubjectID:D}'") is 2L,
            "changed bytes retain shared historical links and record a new observation");
        Reject(() => Execute(db, $"UPDATE Images SET Sha256=zeroblob(32) WHERE ImageID='{oldImage}'"),
            "verified database identity rejects digest replacement");
        Check(Scalar(db, $"SELECT CustomerId FROM ArtworkOwnership WHERE ImageID='{imageCi}'") as string == customer.ToString("D")
            && Scalar(db, $"SELECT Visibility FROM ArtworkOwnership WHERE ImageID='{imageCi}'") is "OwnerOnly"
            && Scalar(db, "SELECT COUNT(*) FROM ArtworkRightsClaims") is 0L, "import preserves customer access and rights records");
        Check(Scalar(db, "PRAGMA foreign_key_check") is null, "versioned import passes foreign-key check");
    }

    void WriteSidecar(string id, string path, string hash) => File.WriteAllText(Path.Combine(sidecars.FullName, id + ".json"),
        JsonSerializer.Serialize(new { ArtworkId = id, FilePath = path, Sha256 = hash, Origin = "One-click Crater It; generator: Fixture", Prompt = "fixture private prompt" }));
}
finally
{
    SqliteConnection.ClearAllPools();
    fixture.Delete(recursive: true);
}

string Image(string id, string source) => $"""
    INSERT INTO Images (ImageID,SourceCode,SourceNamespace,SourceAssetKey,Lifecycle,CreatedUtc)
        VALUES ('{id}','{source}','fixture','{id}','Unverified','{utc}');
    """;

static SqliteConnection Open(string path, SqliteOpenMode mode)
{
    var connection = new SqliteConnection(new SqliteConnectionStringBuilder
    {
        DataSource = path, Mode = mode, ForeignKeys = true, Pooling = false
    }.ToString());
    connection.Open();
    return connection;
}

static string LegacySnapshot(SqliteConnection db)
{
    using var command = db.CreateCommand();
    command.CommandText = """
        SELECT sql FROM sqlite_schema WHERE name IN ('ExtractionRuns','ReviewerFlyerStatus','sqlite_sequence') ORDER BY name;
        SELECT * FROM ExtractionRuns ORDER BY ID;
        SELECT * FROM ReviewerFlyerStatus ORDER BY FlyerIdentity;
        SELECT name,seq FROM sqlite_sequence ORDER BY name;
        PRAGMA user_version;
        """;
    using var rows = command.ExecuteReader();
    var snapshot = new List<object[]>();
    do
    {
        while (rows.Read())
        {
            var values = new object[rows.FieldCount];
            rows.GetValues(values);
            snapshot.Add(values.Select(value => value is DBNull ? null! : value).ToArray());
        }
    } while (rows.NextResult());
    return JsonSerializer.Serialize(snapshot);
}

static void Execute(SqliteConnection db, string sql, SqliteTransaction? transaction = null)
{
    using var command = db.CreateCommand();
    command.Transaction = transaction;
    command.CommandText = sql;
    command.ExecuteNonQuery();
}

static object? Scalar(SqliteConnection db, string sql)
{
    using var command = db.CreateCommand();
    command.CommandText = sql;
    return command.ExecuteScalar();
}

static string FileHash(string file)
{
    using var read = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    return Convert.ToHexString(SHA256.HashData(read));
}

static string SnapshotFiles(string directory) => JsonSerializer.Serialize(Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
    .OrderBy(name => name, StringComparer.Ordinal).Select(name => new { name, hash = FileHash(name) }).ToArray());

static void WriteJpeg(string path, byte pixel = 0)
{
    var bitmap = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgr24, null, Enumerable.Repeat(pixel, 12).ToArray(), 6);
    var encoder = new JpegBitmapEncoder();
    encoder.Frames.Add(BitmapFrame.Create(bitmap));
    using var output = File.Create(path);
    encoder.Save(output);
}

static void Check(bool condition, string label)
{
    if (!condition)
        throw new InvalidOperationException(label);
    Console.WriteLine("PASS " + label);
}

static void Reject(Action action, string label, int? extendedCode = null)
{
    try { action(); }
    catch (SqliteException ex) when (ex.SqliteErrorCode == 19 && (extendedCode is null || ex.SqliteExtendedErrorCode == extendedCode))
    {
        Console.WriteLine("PASS " + label);
        return;
    }
    throw new InvalidOperationException(label);
}

static async Task RejectWorkflow(Func<Task> action, string label)
{
    try { await action(); }
    catch (InvalidOperationException)
    {
        Console.WriteLine("PASS " + label);
        return;
    }
    throw new InvalidOperationException(label);
}
