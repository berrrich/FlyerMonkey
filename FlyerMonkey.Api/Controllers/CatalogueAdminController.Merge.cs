using System.Security.Claims;
using FlyerMonkey.Api.Services;
using FlyerMonkey.Shared.Model;
using Microsoft.AspNetCore.Mvc;

namespace FlyerMonkey.Api.Controllers;

public sealed partial class CatalogueAdminController
{
    [HttpPost("products/merge")]
    public Task<IActionResult> MergeProducts(CatalogueProductMerge request, CancellationToken token) =>
        WithAdministrator(async () =>
        {
            if (request.SourceId <= 0 || request.DestinationId <= 0 || request.SourceId == request.DestinationId ||
                request.Confirmation is not { Length: 64 } || !request.Confirmation.All(Uri.IsHexDigit))
                return Problem(statusCode: 400, title: "Choose two different products and review their confirmation.");
            if (ProtectedProduct(request.SourceId) || ProtectedProduct(request.DestinationId))
                return Problem(statusCode: 409, title: "Products #200 and #219 are reserved for read-only investigation.");
            if (!configuration.GetValue<bool>("CatalogueMerge:Enabled"))
                return Problem(statusCode: 503, title: "Product merging is disabled.");
            var state = await publication.ReadMergeStateAsync(request.SourceId, request.DestinationId, token);
            if (state.CanonicalId is int existing)
                return existing == request.DestinationId ? NoContent() : Conflict();
            var preview = await ReadPreviewAsync(request.SourceId, request.DestinationId, token);
            if (preview is null) return NotFound();
            if (preview.Confirmation is null || preview.Confirmation != request.Confirmation)
                return Problem(statusCode: 409, title: "The merge is blocked or its details have changed. Review a fresh preview.");

            var fingerprint = DatabaseFingerprint(preview);
            var tenant = Guid.Parse(User.FindFirstValue("tid")!);
            var admin = Guid.Parse(User.FindFirstValue("oid")!);
            var status = await publication.MergeAsync(request, fingerprint, tenant, admin, token);
            return status == 409
                ? Problem(statusCode: 409, title: "The catalogue changed. Review a fresh preview.")
                : StatusCode(status);
        }, token);

    private static bool ProtectedProduct(int id) => id is 200 or 219;

    private async Task<CatalogueDuplicatePreview?> ReadPreviewAsync(int sourceId, int destinationId, CancellationToken token)
    {
        var source = await publication.ReadProductAsync(sourceId, token);
        var destination = await publication.ReadProductAsync(destinationId, token);
        if (source is null || destination is null) return null;

        var inventory = await publication.ReadMergeForeignKeysAsync(token);
        var state = await publication.ReadMergeStateAsync(sourceId, destinationId, token);
        var a = (await InspectDependenciesAsync(source, token)) with { MergedIntoProductId = state.CanonicalId };
        var b = await InspectDependenciesAsync(destination, token);
        var preview = BuildPreview(a, b, inventory.Keys);
        var blockers = new List<string>();
        if (!configuration.GetValue<bool>("CatalogueMerge:Enabled") || !state.Ready)
            blockers.Add("Merge is disabled or its database migration is unavailable.");
        if (ProtectedProduct(sourceId) || ProtectedProduct(destinationId))
            blockers.Add("Products #200 and #219 are reserved for read-only investigation.");
        if (state.CanonicalId.HasValue || state.SourceHasAliases || state.DestinationRetired)
            blockers.Add("The selected direction would reuse a retired product or create a chain of retired IDs.");
        if (!inventory.Complete || inventory.Unclassified)
            blockers.Add("The SQL foreign-key inventory is incomplete or includes unresolved dependencies.");
        if (!Same(source.Name, destination.Name) || new[]
        {
            (source.Brand, destination.Brand), (source.Variant, destination.Variant),
            (source.PackSizeText, destination.PackSizeText), (source.Barcode, destination.Barcode)
        }.Any(pair => !string.IsNullOrWhiteSpace(pair.Item1) && !string.IsNullOrWhiteSpace(pair.Item2) && !Same(pair.Item1, pair.Item2)))
            blockers.Add("Product identity is incompatible. Resolve the conflicting metadata separately.");
        if (!destination.IsPublished && source.Offers.Any(offer => offer.IsPublished))
            blockers.Add("Published offers require a published destination.");
        if (source.ProviderListings.Count > 0)
            blockers.Add("The source has unresolved provider listings.");
        if (source.Categories.Any(c => c.Assigned && !c.Active && !destination.Categories.Any(d => d.Id == c.Id && d.Assigned)))
            blockers.Add("The source has an inactive category absent from the destination.");
        if (CustomerCraterAccess.GenerationEnabled(configuration) && configuration.GetValue<bool>("CustomerCrater:ClassicEnabled"))
            blockers.Add("Pause Classic Crater generation and allow in-flight writes to finish before merging.");
        if (new[] { a, b }.Any(item => item.HasClassicArtwork is null || item.ApprovedArtwork is null ||
                item.SavedOperatorArtwork is null || item.PrivateProductFolders is null))
            blockers.Add("Artwork inventory is unavailable. Verify every relevant storage host before merging.");
        if (a.HasClassicArtwork == true || a.ApprovedArtwork > 0)
            blockers.Add("The source has public artwork tied to its published Product ID. Retain that ID as the destination or resolve public access first.");

        var recommended = new[] { a, b }.OrderByDescending(item => item.HasClassicArtwork == true || item.ApprovedArtwork > 0)
            .ThenByDescending(item => item.PrivateProductFolders ?? 0)
            .ThenByDescending(item => item.SavedOperatorArtwork ?? 0)
            .ThenByDescending(Completeness)
            .ThenByDescending(item => item.Product.IsPublished)
            .ThenBy(item => item.Product.Id).First();
        var result = preview with
        {
            RecommendedProductId = recommended.Product.Id,
            Recommendation = "Prioritizes public artwork, private customer histories, saved artwork and complete metadata, then publication and the lower Product ID.",
            MergeBlockers = blockers
        };
        return blockers.Count == 0
            ? result with { Confirmation = CataloguePublication.MergeFingerprint(new { a, b, inventory.Keys }) }
            : result;
    }

    private static bool Same(string? a, string? b) =>
        string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static int Completeness(CatalogueProductInspection item) => new[]
    {
        item.Product.Brand, item.Product.Variant, item.Product.PackSizeText, item.Product.Barcode,
        item.Product.LegacyCategory, item.Product.ImageReference
    }.Count(value => !string.IsNullOrWhiteSpace(value)) + (item.Product.Categories.Any(c => c.Assigned) ? 1 : 0);

    private static string DatabaseFingerprint(CatalogueDuplicatePreview preview) =>
        CataloguePublication.MergeFingerprint(new
        {
            source = preview.Source.Product,
            destination = preview.Destination.Product,
            Keys = preview.ForeignKeys
        });
}
