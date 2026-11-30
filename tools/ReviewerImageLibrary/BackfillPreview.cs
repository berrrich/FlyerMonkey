using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Imaging;
using Microsoft.Data.Sqlite;

namespace FlyerMonkey.ImageLibrary;

public sealed record PreviewAsset(string SourceNamespace, string SourceAssetKey, string SourceCode,
    string ObjectKey, string State, string? Sha256, long? ByteLength, int? Width, int? Height);

public sealed record PreviewReference(long ExtractionRunID, int? Ordinal, string? RowFingerprint,
    string? SourceNamespace, string? SourceAssetKey, string State);

public sealed record PreviewIssue(string Evidence, string State);

public sealed record PreviewReport(IReadOnlyList<PreviewAsset> Assets, IReadOnlyList<PreviewReference> References,
    IReadOnlyList<PreviewIssue> ArchiveIssues);

public static class BackfillPreview
{
    private const string ArchiveNamespace = "ReviewerClassicArchive";
    private const string LegacyNamespace = "ReviewerLegacyProductImages";

    public static PreviewReport Read(string database, string archiveDirectory)
    {
        var root = new DirectoryInfo(Path.GetFullPath(archiveDirectory));
        if (root.FullName.StartsWith(@"\\", StringComparison.Ordinal)
            || !root.Name.Equals("ProductImages", StringComparison.OrdinalIgnoreCase) || !root.Exists)
            throw new ArgumentException("Expected the Reviewer's ProductImages directory.");
        for (DirectoryInfo? directory = root; directory is not null; directory = directory.Parent)
        {
            if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint)
                || directory.Name.Equals("CustomerCraterArt", StringComparison.OrdinalIgnoreCase)
                || directory.Name.Equals("CraterArt", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The Reviewer archive must use a local catalogue directory.");
        }

        var assets = new Dictionary<(string, string), PreviewAsset>();
        var archivePaths = new Dictionary<string, List<PreviewAsset>>(StringComparer.OrdinalIgnoreCase);
        var archiveIssues = new List<PreviewIssue>();
        var provenance = new DirectoryInfo(Path.Combine(root.FullName, "provenance"));
        if (provenance.Exists && provenance.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new ArgumentException("Provenance must not traverse a reparse point.");
        if (provenance.Exists)
        {
            foreach (var sidecar in provenance.EnumerateFiles("*.json").OrderBy(file => file.Name, StringComparer.Ordinal))
            {
                var evidence = Digest(sidecar.Name);
                if (sidecar.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    archiveIssues.Add(new(evidence, "BlockedSidecar"));
                    continue;
                }
                try
                {
                    using var metadata = JsonDocument.Parse(File.ReadAllBytes(sidecar.FullName));
                    var record = metadata.RootElement;
                    var file = Resolve(root, Property(record, "FilePath"));
                    if (file is null || !Guid.TryParseExact(Property(record, "ArtworkId"), "N", out var id)
                        || id == Guid.Empty || !id.ToString("N").Equals(Path.GetFileNameWithoutExtension(sidecar.Name), StringComparison.OrdinalIgnoreCase))
                    {
                        archiveIssues.Add(new(evidence, "InvalidSidecar"));
                        continue;
                    }

                    var origin = Property(record, "Origin");
                    var action = origin?.Split(';', 2)[0];
                    var classic = action is "Classic generation" or "One-click Crater It" or "Edit Image proposal";
                    var asset = Inspect(file, ArchiveNamespace, id.ToString("N"), classic ? "ClassicCrater" : "LegacyReference");
                    var recordedHash = Property(record, "Sha256");
                    if (asset.State == "Verified" && !string.Equals(asset.Sha256, recordedHash, StringComparison.OrdinalIgnoreCase))
                        asset = asset with { State = "SidecarHashUnverified" };
                    if (!assets.TryAdd((asset.SourceNamespace, asset.SourceAssetKey), asset))
                    {
                        archiveIssues.Add(new(evidence, "DuplicateArtworkId"));
                        continue;
                    }
                    if (!archivePaths.TryGetValue(file.FullName, out var entries))
                        archivePaths.Add(file.FullName, entries = []);
                    entries.Add(asset);
                }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
                {
                    archiveIssues.Add(new(evidence, "UnreadableSidecar"));
                }
            }
        }

        var references = new List<PreviewReference>();
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(database),
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT ID, ExtractedJson FROM ExtractionRuns ORDER BY ID";
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            var run = rows.GetInt64(0);
            try
            {
                using var extracted = JsonDocument.Parse(rows.GetString(1));
                if (extracted.RootElement.ValueKind != JsonValueKind.Array)
                {
                    references.Add(new(run, null, null, null, null, "InvalidExtraction"));
                    continue;
                }
                var ordinal = 0;
                foreach (var item in extracted.RootElement.EnumerateArray())
                {
                    var index = ordinal++;
                    var fingerprint = Digest(item.GetRawText());
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        references.Add(new(run, index, fingerprint, null, null, "InvalidProduct"));
                        continue;
                    }
                    var imagePath = Property(item, "ImageFilePath");
                    var artworkId = Property(item, "ArtworkId");
                    if (string.IsNullOrWhiteSpace(imagePath) && string.IsNullOrWhiteSpace(artworkId))
                        continue;
                    var file = Resolve(root, imagePath);
                    if (file is null)
                    {
                        references.Add(new(run, index, fingerprint, null, null, "UnresolvedPath"));
                        continue;
                    }

                    archivePaths.TryGetValue(file.FullName, out var matches);
                    PreviewAsset? asset;
                    if (!string.IsNullOrWhiteSpace(artworkId))
                    {
                        asset = Guid.TryParseExact(artworkId, "N", out var id)
                            ? matches?.SingleOrDefault(match => match.SourceAssetKey == id.ToString("N"))
                            : null;
                        if (asset is null)
                        {
                            references.Add(new(run, index, fingerprint, null, null, "UnresolvedArtworkId"));
                            continue;
                        }
                    }
                    else if (matches is { Count: > 1 })
                    {
                        references.Add(new(run, index, fingerprint, null, null, "AmbiguousArtwork"));
                        continue;
                    }
                    else if (matches is { Count: 1 })
                    {
                        asset = matches[0];
                    }
                    else
                    {
                        var key = Digest(file.Name.ToUpperInvariant());
                        if (!assets.TryGetValue((LegacyNamespace, key), out asset))
                        {
                            asset = Inspect(file, LegacyNamespace, key, "LegacyReference");
                            assets.Add((LegacyNamespace, key), asset);
                        }
                    }
                    references.Add(new(run, index, fingerprint, asset.SourceNamespace, asset.SourceAssetKey, asset.State));
                }
            }
            catch (JsonException)
            {
                references.Add(new(run, null, null, null, null, "InvalidExtraction"));
            }
        }
        return new(assets.Values.OrderBy(asset => asset.SourceNamespace, StringComparer.Ordinal)
            .ThenBy(asset => asset.SourceAssetKey, StringComparer.Ordinal).ToArray(), references, archiveIssues);
    }

    private static FileInfo? Resolve(DirectoryInfo root, string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
            return null;

        try
        {
            // Only direct JPEG children of the Reviewer archive are in scope.
            // Reject relative subpaths, UNC paths, URLs and alternate data streams.
            if (reference.StartsWith(@"\\", StringComparison.Ordinal) || reference.IndexOf(':', 2) >= 0)
                return null;
            if (!Path.IsPathFullyQualified(reference) && Path.GetFileName(reference) != reference)
                return null;
            var file = new FileInfo(Path.GetFullPath(reference, root.FullName));
            if (!string.Equals(file.DirectoryName, root.FullName, StringComparison.OrdinalIgnoreCase)
                || !(file.Extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                    || file.Extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)))
                return null;
            return file;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    private static PreviewAsset Inspect(FileInfo file, string sourceNamespace, string key, string sourceCode)
    {
        var asset = new PreviewAsset(sourceNamespace, key, sourceCode, file.Name, "Missing", null, null, null, null);
        try
        {
            if (File.GetAttributes(file.FullName).HasFlag(FileAttributes.ReparsePoint))
                return asset with { State = "BlockedImage" };
            using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
            var hash = Convert.ToHexString(SHA256.HashData(stream));
            stream.Position = 0;
            var jpeg = new JpegBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = jpeg.Frames[0];
            return asset with
            {
                State = "Verified", Sha256 = hash, ByteLength = stream.Length,
                Width = frame.PixelWidth, Height = frame.PixelHeight
            };
        }
        catch (FileNotFoundException)
        {
            return asset;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or NotSupportedException)
        {
            return asset with { State = "UnreadableImage" };
        }
    }

    private static string? Property(JsonElement record, string key)
    {
        if (record.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in record.EnumerateObject())
            {
                if (property.Name.Equals(key, StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
                    return property.Value.GetString();
            }
        }
        return null;
    }

    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
