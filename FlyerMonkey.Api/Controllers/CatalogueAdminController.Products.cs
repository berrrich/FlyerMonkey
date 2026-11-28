using System.Text.Json;
using FlyerMonkey.Api.Models;
using FlyerMonkey.Api.Services;
using FlyerMonkey.Shared.Model;
using Microsoft.AspNetCore.Mvc;

namespace FlyerMonkey.Api.Controllers;

public sealed partial class CatalogueAdminController
{
    [HttpGet("products/{id:int}")]
    public Task<IActionResult> Product(int id, CancellationToken token) =>
        WithAdministrator(async () =>
        {
            var product = await publication.ReadProductAsync(id, token);
            if (product is null) return NotFound();
            var state = await publication.ReadMergeStateAsync(id, id, token);
            return Ok(Inspect(product) with { MergedIntoProductId = state.CanonicalId });
        }, token);

    [HttpGet("products/{id:int}/image")]
    public Task<IActionResult> ProductImage(int id, CancellationToken token) =>
        WithAdministrator(async () =>
        {
            var reference = await publication.ReadProductImageReferenceAsync(id, token);
            if (string.IsNullOrWhiteSpace(reference)) return NotFound();
            try
            {
                var images = HttpContext.RequestServices.GetRequiredService<ProductImageService>();
                var image = await images.GetImageAsync(reference, token);
                return image is null ? NotFound() : File(image, "image/jpeg");
            }
            catch (Azure.RequestFailedException) { return StatusCode(503); }
            catch (InvalidOperationException) { return StatusCode(503); }
        }, token);

    [HttpPut("products/{id:int}/details")]
    public Task<IActionResult> EditProduct(int id, CatalogueProductEdit edit, CancellationToken token) =>
        WithAdministrator(async () =>
        {
            if (id <= 0 || string.IsNullOrWhiteSpace(edit.Name) || edit.CategoryIds is null ||
                edit.CategoryIds.Length > 500 || edit.CategoryIds.Any(category => category <= 0) ||
                edit.CategoryIds.Distinct().Count() != edit.CategoryIds.Length ||
                (edit.PrimaryCategoryId is int primary && !edit.CategoryIds.Contains(primary)))
                return Problem(statusCode: 400, title: "Enter a product name and valid category assignments. The primary category must also be selected.");

            var status = await publication.EditProductAsync(id, edit, token);
            return status == 400
                ? Problem(statusCode: 400, title: "Select existing categories. An inactive category can only be retained if already assigned.")
                : StatusCode(status);
        }, token);

    [HttpGet("products/duplicate-preview")]
    public Task<IActionResult> DuplicatePreview(int sourceId, int destinationId, CancellationToken token) =>
        WithAdministrator(async () =>
        {
            if (sourceId <= 0 || destinationId <= 0 || sourceId == destinationId)
                return Problem(statusCode: 400, title: "Choose two different product IDs.");
            var preview = await ReadPreviewAsync(sourceId, destinationId, token);
            return preview is null ? NotFound() : Ok(preview);
        }, token);

    private CatalogueProductInspection Inspect(CatalogueProductAdmin product)
    {
        bool? classic = null;
        try { classic = HttpContext.RequestServices.GetService<ClassicCraterArtwork>()?.InspectExists(product.Id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        return new(product, classic);
    }

    private async Task<CatalogueProductInspection> InspectDependenciesAsync(CatalogueProductAdmin product, CancellationToken token)
    {
        var inspection = Inspect(product);
        var services = HttpContext.RequestServices;
        var environment = services.GetRequiredService<IWebHostEnvironment>();
        int? saved = null, privateFolders = null, approved = null;
        try { saved = (await services.GetRequiredService<ICraterArtworkStore>().ListAsync(product.Id, token)).Count; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Azure.RequestFailedException or InvalidOperationException) { }
        try
        {
            var root = CustomerCraterStore.Root(environment);
            if (Directory.Exists(root))
                privateFolders = Directory.EnumerateDirectories(root)
                    .Where(folder => Guid.TryParseExact(Path.GetFileName(folder), "N", out _))
                    .Count(folder => HasPrivateProductFolder(folder, product.Id));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        try
        {
            var path = Path.Combine(environment.ContentRootPath, "approved-artwork.json");
            var manifest = JsonSerializer.Deserialize<ApprovedArtworkManifest>(await System.IO.File.ReadAllTextAsync(path, token));
            if (manifest is not null)
            {
                manifest.Validate();
                approved = manifest.Entries.Count(entry => entry.ProductID == product.Id);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { }
        return inspection with { SavedOperatorArtwork = saved, PrivateProductFolders = privateFolders, ApprovedArtwork = approved };
    }

    private static bool HasPrivateProductFolder(string folder, int productId)
    {
        var path = Path.Combine(folder, productId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        try { return (System.IO.File.GetAttributes(path) & FileAttributes.Directory) != 0; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static CatalogueDuplicatePreview BuildPreview(CatalogueProductInspection source, CatalogueProductInspection destination, List<string> foreignKeys)
    {
        var a = source.Product;
        var b = destination.Product;
        var conflicts = new List<string>();
        var proposals = new List<string>();
        foreach (var field in new (string Label, string? Source, string? Destination)[]
        {
            ("Name", a.Name, b.Name), ("Brand", a.Brand, b.Brand), ("Variant", a.Variant, b.Variant),
            ("Pack size", a.PackSizeText, b.PackSizeText), ("Barcode", a.Barcode, b.Barcode),
            ("Legacy category", a.LegacyCategory, b.LegacyCategory), ("Product image reference", a.ImageReference, b.ImageReference)
        })
            if (!string.Equals(field.Source?.Trim(), field.Destination?.Trim(), StringComparison.OrdinalIgnoreCase))
                conflicts.Add(field.Label + " differs. Confirm which value to retain.");

        if (a.IsPublished != b.IsPublished) conflicts.Add("Product publication statuses differ.");
        if (!b.IsPublished && a.Offers.Any(offer => offer.IsPublished))
            conflicts.Add("Published source offers require a published destination. Reassignment would violate the publication constraint.");
        foreach (var offer in a.Offers)
        {
            proposals.Add($"Offer #{offer.Id}: product #{a.Id} to #{b.Id}, retaining its ID, publication status and {offer.PromotionLinks} promotion links.");
            foreach (var other in b.Offers.Where(other => offer.RetailerId == other.RetailerId &&
                (offer.LocationId is null || other.LocationId is null || offer.LocationId == other.LocationId) &&
                !(offer.ValidFrom > other.ValidTo || other.ValidFrom > offer.ValidTo)))
                conflicts.Add($"Offers #{offer.Id} and #{other.Id} may overlap. Review retailer scope, dates and promotion terms.");
        }

        var sourceCategories = a.Categories.Where(c => c.Assigned).ToArray();
        var destinationCategories = b.Categories.Where(c => c.Assigned).ToDictionary(c => c.Id);
        if (!sourceCategories.Select(c => c.Id).ToHashSet().SetEquals(destinationCategories.Keys))
            conflicts.Add("Category links differ. Review the proposed union of assignments.");
        if (!sourceCategories.Where(c => c.Primary).Select(c => c.Id).ToHashSet()
            .SetEquals(destinationCategories.Values.Where(c => c.Primary).Select(c => c.Id)))
            conflicts.Add("Primary category assignments differ. Choose a primary category before merging.");
        foreach (var category in sourceCategories)
        {
            var exists = destinationCategories.ContainsKey(category.Id);
            proposals.Add(exists ? $"Category #{category.Id} ({category.Name}): retain the existing destination link."
                : $"Category #{category.Id} ({category.Name}): add a secondary destination link and retain the source link.");
            if (!exists && !category.Active) conflicts.Add($"Source category #{category.Id} is inactive.");
        }
        foreach (var listing in a.ProviderListings)
        {
            proposals.Add($"Provider listing #{listing.Id}: resolve the reference before merging.");
            foreach (var other in b.ProviderListings.Where(other => other.ProviderId == listing.ProviderId &&
                other.RetailerId == listing.RetailerId &&
                (other.LocationId is null || listing.LocationId is null || other.LocationId == listing.LocationId)))
                conflicts.Add($"Provider listings #{listing.Id} and #{other.Id} may collide. Review their location scope and unique keys.");
        }
        if (source.HasClassicArtwork is not false || destination.HasClassicArtwork is not false || source.SavedOperatorArtwork is not 0 ||
            destination.SavedOperatorArtwork is not 0 || source.ApprovedArtwork is not 0 || destination.ApprovedArtwork is not 0)
            conflicts.Add("Artwork requires separate review of both product IDs, including any unavailable inventory.");
        if (source.PrivateProductFolders is not 0 || destination.PrivateProductFolders is not 0)
            conflicts.Add("Private customer artwork requires a separate owner-scoped review. The preview shows aggregate folder counts only.");
        proposals.Add("Retire the source from the public catalogue and retain its product ID, image reference, artwork and customer history.");
        return new(source, destination, conflicts, proposals, foreignKeys);
    }
}
