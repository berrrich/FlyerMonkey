using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlyerMonkey.Reviewer.Windows.Models;

namespace FlyerMonkey.Reviewer.Windows.Services;

public static class ExtractionIdentity
{
    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };

    public static List<ExtractedProduct> Read(long runId, string json) =>
        JsonSerializer.Deserialize<List<ExtractedProduct>>(AddMissing(runId, json), ReadOptions) ?? [];

    public static void Validate(List<ExtractedProduct> products)
    {
        if (products.Any(product => product.SubjectID == Guid.Empty)
            || products.Select(product => product.SubjectID).Distinct().Count() != products.Count)
            throw new InvalidOperationException("Extraction rows must have distinct, nonempty subject IDs.");
    }

    // Keep unknown fields and existing values when upgrading the stored snapshot.
    public static string AddMissing(long runId, string json)
    {
        if (JsonNode.Parse(json) is not JsonArray rows)
            throw new JsonException("Expected an extraction array.");
        var changed = false;
        var ids = new HashSet<Guid>();
        for (var ordinal = 0; ordinal < rows.Count; ordinal++)
        {
            if (rows[ordinal] is not JsonObject row)
                throw new JsonException("Expected an extraction row.");
            var key = row.Select(field => field.Key).SingleOrDefault(name =>
                name.Equals(nameof(ExtractedProduct.SubjectID), StringComparison.OrdinalIgnoreCase));
            Guid id;
            if (key is null)
            {
                id = LegacyId(runId, ordinal, row.ToJsonString());
                row.Add(nameof(ExtractedProduct.SubjectID), id);
                changed = true;
            }
            else if (!Guid.TryParseExact(row[key]?.ToString(), "D", out id) || id == Guid.Empty)
            {
                throw new JsonException("Invalid extraction subject ID.");
            }
            if (!ids.Add(id))
                throw new JsonException("Duplicate extraction subject ID.");
        }
        return changed ? rows.ToJsonString() : json;
    }

    private static Guid LegacyId(long runId, int ordinal, string row)
    {
        var key = string.Create(CultureInfo.InvariantCulture, $"FlyerMonkey/ExtractionSubject/v1/{runId}/{ordinal}/{row}");
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        hash[6] = (byte)((hash[6] & 0x0f) | 0x80); // RFC 9562 application-defined UUID
        hash[8] = (byte)((hash[8] & 0x3f) | 0x80);
        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }
}
