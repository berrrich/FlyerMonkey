namespace FlyerMonkey.Shared.Model;

public sealed record CataloguePublicationRow(long Id, string Name, bool IsPublished, int? ProductId, string? Retailer, DateTime? ValidTo);
public sealed record CataloguePublicationSnapshot(List<CataloguePublicationRow> Products, List<CataloguePublicationRow> Offers);
public sealed record CataloguePublicationChange(
    [property: System.Text.Json.Serialization.JsonRequired] bool IsPublished);
