using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FlyerMonkey.Reviewer.Windows.Services;
using Microsoft.Data.Sqlite;

namespace FlyerMonkey.ImageLibrary;

public static class ExtractionImageImport
{
    // Called by the disposable rehearsal only. The preview CLI remains read-only.
    public static void ImportCopy(string database, string archiveDirectory, Guid archiveId, string versionDirectory)
    {
        if (archiveId == Guid.Empty)
            throw new ArgumentException("A stable archive ID is required.", nameof(archiveId));
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(database),
            Mode = SqliteOpenMode.ReadWrite,
            ForeignKeys = true,
            Pooling = false
        }.ToString());
        db.Open();
        using var transaction = db.BeginTransaction(deferred: false);
        var utc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        var registered = (string?)Run("SELECT ArchiveID FROM ReviewerImageArchiveIdentity WHERE Singleton = 1");
        if (registered is not null && registered != archiveId.ToString("D"))
            throw new InvalidOperationException("The database is registered to a different archive.");
        Run("INSERT INTO ReviewerImageArchiveIdentity VALUES (1, $id) ON CONFLICT(Singleton) DO NOTHING", ("$id", archiveId.ToString("D")));

        var preview = BackfillPreview.Read(database, archiveDirectory);
        var verified = preview.Assets.Where(asset => asset.State == "Verified")
            .ToDictionary(asset => (asset.SourceNamespace, asset.SourceAssetKey));
        var references = preview.References.Where(reference => reference.State == "Verified")
            .ToDictionary(reference => (reference.ExtractionRunID, reference.Ordinal));
        var materialized = new Dictionary<(string, string), string>();
        var output = Path.GetFullPath(versionDirectory);
        var archiveRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(archiveDirectory));
        if (output.Equals(archiveRoot, StringComparison.OrdinalIgnoreCase)
            || output.StartsWith(archiveRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Use a separate version store.");

        var snapshots = new List<(long Id, string Json)>();
        using (var select = db.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = "SELECT ID, ExtractedJson FROM ExtractionRuns ORDER BY ID";
            using var reader = select.ExecuteReader();
            while (reader.Read())
                snapshots.Add((reader.GetInt64(0), reader.GetString(1)));
        }

        foreach (var (run, json) in snapshots)
        {
            var upgraded = ExtractionIdentity.AddMissing(run, json);
            if (upgraded != json)
                Run("UPDATE ExtractionRuns SET ExtractedJson = $json WHERE ID = $run", ("$json", upgraded), ("$run", run));
            using var extraction = JsonDocument.Parse(upgraded);
            using var original = JsonDocument.Parse(json);
            Run("UPDATE ExtractionImageSubjects SET CurrentOrdinal = NULL WHERE ExtractionRunID = $run", ("$run", run));
            var ordinal = 0;
            foreach (var row in extraction.RootElement.EnumerateArray())
            {
                var subject = row.EnumerateObject().Single(property =>
                    property.Name.Equals("SubjectID", StringComparison.OrdinalIgnoreCase)).Value.GetGuid().ToString("D");
                var owner = Run("SELECT ExtractionRunID FROM ExtractionImageSubjects WHERE SubjectID = $subject", ("$subject", subject));
                if (owner is long otherRun && otherRun != run)
                    throw new InvalidOperationException("An extraction subject occurs in more than one run.");
                var product = (string?)Run("SELECT LocalProductID FROM ExtractionImageSubjects WHERE SubjectID = $subject", ("$subject", subject));
                var raw = original.RootElement[ordinal].GetRawText();
                var fingerprint = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
                var newSubject = product is null;
                if (newSubject)
                {
                    product = subject;
                    Run("INSERT INTO ImageLibraryProducts(LocalProductID) VALUES ($product)", ("$product", product));
                    Run("""
                        INSERT INTO ExtractionImageSubjects(SubjectID,ExtractionRunID,LocalProductID,LegacyRowFingerprint)
                        VALUES ($subject,$run,$product,$hash)
                        """, ("$subject", subject), ("$run", run), ("$product", product), ("$hash", fingerprint));
                }
                Run("UPDATE ExtractionImageSubjects SET CurrentOrdinal = $ordinal WHERE SubjectID = $subject",
                    ("$ordinal", ordinal), ("$subject", subject));
                if (references.TryGetValue((run, ordinal++), out var reference))
                {
                    if (reference.RowFingerprint != Convert.ToHexString(fingerprint))
                        throw new InvalidOperationException("An extraction changed during preview.");
                    var key = (reference.SourceNamespace!, reference.SourceAssetKey!);
                    if (!materialized.TryGetValue(key, out var image))
                    {
                        image = Materialize(verified[key]);
                        materialized.Add(key, image);
                    }
                    // A later observation may reflect drift at a legacy path. Keep the first
                    // binding and record the new version for review without redirecting history.
                    var prior = Run("SELECT 1 FROM ExtractionSubjectImageVersions WHERE SubjectID = $subject LIMIT 1", ("$subject", subject));
                    Run("""
                        INSERT INTO ExtractionSubjectImageVersions VALUES ($subject,$image,$utc)
                        ON CONFLICT(SubjectID,ImageID) DO NOTHING
                        """, ("$subject", subject), ("$image", image), ("$utc", utc));
                    if (prior is null && Run("SELECT 1 FROM ProductImages WHERE ProductKey=$product AND Role='Primary' AND RemovedUtc IS NULL",
                        ("$product", product!)) is null)
                        Run("""
                            INSERT INTO ProductImages(ProductImageID,ProductKey,ImageID,Role,CreatedUtc)
                            VALUES ($id,$product,$image,'Primary',$utc)
                            """, ("$id", Guid.NewGuid().ToString("D")), ("$product", product!), ("$image", image), ("$utc", utc));
                }
            }
        }
        foreach (var asset in verified.Values)
        {
            if (!materialized.ContainsKey((asset.SourceNamespace, asset.SourceAssetKey)))
                Materialize(asset);
        }
        transaction.Commit();

        string Materialize(PreviewAsset asset)
        {
            var path = Path.Combine(archiveRoot, asset.ObjectKey);
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("The archive file is a reparse point.");
            var bytes = File.ReadAllBytes(path);
            var hash = SHA256.HashData(bytes);
            var digest = Convert.ToHexString(hash).ToLowerInvariant();
            if (!digest.Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase) || bytes.LongLength != asset.ByteLength)
                throw new IOException("An archive file changed after preview.");
            var sourceNamespace = $"{asset.SourceNamespace}/{archiveId:D}";
            var version = $"{asset.SourceAssetKey.ToLowerInvariant()}:{digest}";
            var existing = (string?)Run("SELECT ImageID FROM Images WHERE SourceNamespace=$ns AND SourceAssetKey=$key",
                ("$ns", sourceNamespace), ("$key", version));
            if (existing is not null && Run("""
                SELECT 1 FROM Images i JOIN ArtworkOwnership a USING(ImageID)
                WHERE i.ImageID=$id AND i.Sha256=$hash AND i.ByteLength=$length AND i.SourceCode=$source
                  AND a.Custody='Catalogue' AND a.Visibility='StaffOnly'
                """, ("$id", existing), ("$hash", hash), ("$length", bytes.LongLength), ("$source", asset.SourceCode)) is null)
                throw new InvalidOperationException("Stored image evidence does not match the verified archive asset.");
            // A retry after a file write but before SQL commit addresses the same file.
            var identity = SHA256.HashData(Encoding.UTF8.GetBytes($"{sourceNamespace}/{version}"));
            identity[6] = (byte)((identity[6] & 0x0f) | 0x80);
            identity[8] = (byte)((identity[8] & 0x3f) | 0x80);
            var id = existing ?? new Guid(identity.AsSpan(0, 16), bigEndian: true).ToString("D");
            var storageNamespace = $"ReviewerVersions/{archiveId:D}";
            var key = $"{id}/{digest}.jpg";
            ImmutableImageFile.Store(output, key, bytes);
            if (existing is null)
            {
                Run("""
                    INSERT INTO Images(ImageID,SourceCode,SourceNamespace,SourceAssetKey,Sha256,ByteLength,PixelWidth,PixelHeight,MediaType,Lifecycle,CreatedUtc)
                    VALUES ($id,$source,$ns,$key,$hash,$length,$width,$height,'image/jpeg','Available',$utc)
                    """, ("$id", id), ("$source", asset.SourceCode), ("$ns", sourceNamespace), ("$key", version),
                    ("$hash", hash), ("$length", bytes.LongLength), ("$width", asset.Width!.Value),
                    ("$height", asset.Height!.Value), ("$utc", utc));
                Run("INSERT INTO ArtworkOwnership VALUES ($id,$source,'Catalogue','StaffOnly',NULL,NULL,$utc)",
                    ("$id", id), ("$source", asset.SourceCode), ("$utc", utc));
            }
            AddLocation(storageNamespace, key, digest);
            // Retain the legacy locator verbatim as a historical observation. It is mutable,
            // so only the separately materialized version location is eligible for delivery.
            AddLocation($"ReviewerLegacyPaths/{archiveId:D}", path, null);
            return id;

            void AddLocation(string scope, string objectKey, string? objectVersion)
            {
                var locatorHash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { scope, objectKey, objectVersion }));
                var already = Run("""
                    SELECT 1 FROM ImageLocations WHERE ImageID=$id AND LocatorHash=$hash
                    AND StorageNamespace=$scope AND ObjectKey=$key AND ObjectVersion IS $version
                    """, ("$id", id), ("$hash", locatorHash), ("$scope", scope), ("$key", objectKey),
                    ("$version", (object?)objectVersion ?? DBNull.Value));
                if (already is not null)
                    return;
                Run("""
                    INSERT INTO ImageLocations(LocationID,ImageID,StorageNamespace,ObjectKey,ObjectVersion,LocatorHash,VerifiedUtc)
                    VALUES ($location,$id,$scope,$key,$version,$hash,$verified)
                    """, ("$location", Guid.NewGuid().ToString("D")), ("$id", id), ("$scope", scope), ("$key", objectKey),
                    ("$version", (object?)objectVersion ?? DBNull.Value), ("$hash", locatorHash),
                    ("$verified", objectVersion is null ? DBNull.Value : utc));
            }
        }

        object? Run(string sql, params (string Name, object Value)[] parameters)
        {
            using var command = db.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            foreach (var (name, value) in parameters)
                command.Parameters.AddWithValue(name, value);
            return command.ExecuteScalar();
        }
    }
}
