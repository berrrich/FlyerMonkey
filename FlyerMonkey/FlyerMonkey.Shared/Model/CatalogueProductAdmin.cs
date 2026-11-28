using System.ComponentModel.DataAnnotations;

namespace FlyerMonkey.Shared.Model;

public sealed record CatalogueProductEdit(
    [Required, StringLength(250)] string Name,
    [StringLength(100)] string? Brand,
    [StringLength(150)] string? Variant,
    [StringLength(100)] string? PackSizeText,
    int[] CategoryIds, int? PrimaryCategoryId);

public sealed record CatalogueProductCategory(int Id, string Name, bool Active, bool Assigned, bool Primary);
public sealed record CatalogueProductOffer(long Id, int? RetailerId, int? LocationId, string? Retailer,
    decimal? Price, DateTime? ValidFrom, DateTime? ValidTo, bool IsPublished, long PromotionLinks);
public sealed record CatalogueProviderListing(long Id, int? ProviderId, int? RetailerId, int? LocationId);
public sealed record CatalogueProductAdmin(int Id, string Name, string? Brand, string? Variant,
    string? PackSizeText, string? Barcode, string? LegacyCategory, string? ImageReference, bool IsPublished,
    List<CatalogueProductCategory> Categories, List<CatalogueProductOffer> Offers, List<CatalogueProviderListing> ProviderListings);
public sealed record CatalogueProductInspection(CatalogueProductAdmin Product, bool? HasClassicArtwork,
    int? SavedOperatorArtwork = null, int? PrivateProductFolders = null, int? ApprovedArtwork = null,
    int? MergedIntoProductId = null);
public sealed record CatalogueDuplicatePreview(CatalogueProductInspection Source, CatalogueProductInspection Destination,
    List<string> Conflicts, List<string> ProposedActions, List<string> ForeignKeys,
    int? RecommendedProductId = null, string? Recommendation = null, List<string>? MergeBlockers = null,
    string? Confirmation = null);
public sealed record CatalogueProductMerge(int SourceId, int DestinationId, string Confirmation);
