using FlyerMonkey.Shared.Model;

namespace FlyerMonkey.Web.Services;

public sealed record CatalogueAdminList(string Slug, string Title, string Kind, bool IsPublished)
{
    internal static IReadOnlyList<CatalogueAdminList> All { get; } =
    [
        new("published-products", "Published Products", "products", true),
        new("unpublished-products", "Unpublished Products", "products", false),
        new("published-offers", "Published Offers", "offers", true),
        new("unpublished-offers", "Unpublished Offers", "offers", false)
    ];

    internal static List<CataloguePublicationRow> Records(CataloguePublicationSnapshot snapshot, string kind) =>
        kind == "offers" ? snapshot.Offers : snapshot.Products;

    internal string Href(string adminRoot) => $"{adminRoot}/{Slug}";

    internal string DetailHref(string adminRoot, long id) => $"{adminRoot}/{Kind}/{id}";
}
