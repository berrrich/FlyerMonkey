using System.Net;
using System.Net.Http.Json;
using FlyerMonkey.Api.Services;
using FlyerMonkey.Shared.Model;
using Microsoft.Data.SqlClient;

internal static class ProductMergeChecks
{
    public static async Task RunAsync(Func<string, Task<object?>> sql, HttpClient http, string admin, string reader,
        Guid owner, CustomerCraterStore artwork, string classicRoot, Action<bool, string> check)
    {
        const string path = "api/catalogue-admin/products";
        var migration = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "015_001_ProductMerge.review.sql"));
        try { await sql(migration); throw new InvalidOperationException("Merge migration guard failed"); }
        catch (SqlException ex) when (ex.Number == 50210) { }
        check(await sql("SELECT OBJECT_ID('dbo.ProductMerges');") is null or DBNull, "Merge migration requires deliberate activation");
        await sql(migration.Replace("DECLARE @Apply bit = 0;", "DECLARE @Apply bit = 1;"));
        await sql("""
            INSERT dbo.Products(ID, Name, Brand, ImageBlobPath, IsPublished) VALUES
                (40,'Merge pear','Brand','product-images/source.jpg',1),
                (41,'Merge pear','Brand','product-images/keep.jpg',1),
                (42,'Merge pear','Other',NULL,1),
                (43,'Merge pear','Brand',NULL,0),
                (44,'Merge pear','Brand',NULL,1),
                (200,'Merge pear','Brand',NULL,1),(219,'Merge pear','Brand',NULL,1);
            INSERT dbo.ProductCategories VALUES (40,1,1),(40,2,0),(41,1,1);
            INSERT dbo.Offers(ID, ProductID, RetailerID, AdvertisedPrice, ValidFrom, ValidTo, IsPublished, RequiredProductPublication)
                VALUES (400,40,1,2.90,'2001-01-01','2001-01-04',1,1),
                       (401,40,1,3.50,'2001-02-01','2001-02-04',0,NULL),
                       (410,41,1,4.00,'2001-03-01','2001-03-04',1,1);
            INSERT dbo.OfferPromotionTypes VALUES (400,2);
            """);
        var record = new CustomerAttemptRecord(owner, 40, "Completed", DateTimeOffset.UtcNow);
        byte[] jpeg = [0xff, 0xd8, 0xff, 0xd9];
        artwork.Reserve(record);
        artwork.SaveImage(record, jpeg);
        await File.WriteAllBytesAsync(Path.Combine(classicRoot, "41.jpg"), jpeg);
        await File.WriteAllBytesAsync(Path.Combine(classicRoot, "44.jpg"), jpeg);

        async Task<HttpResponseMessage> Request(string relative, string? token, CatalogueProductMerge? merge = null)
        {
            using var request = new HttpRequestMessage(merge is null ? HttpMethod.Get : HttpMethod.Post, relative);
            if (token is not null) request.Headers.Authorization = new("Bearer", token);
            if (merge is not null) request.Content = JsonContent.Create(merge);
            return await http.SendAsync(request);
        }
        async Task<CatalogueDuplicatePreview> Preview(int source = 40, int destination = 41)
        {
            using var response = await Request($"{path}/duplicate-preview?sourceId={source}&destinationId={destination}", admin);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<CatalogueDuplicatePreview>())!;
        }
        async Task Merge(CatalogueProductMerge request, HttpStatusCode expected, string detail, string? token)
        {
            using var response = await Request(path + "/merge", token, request);
            check(response.StatusCode == expected, $"{detail} ({(int)response.StatusCode}, expected {(int)expected})");
        }
        var placeholder = new CatalogueProductMerge(40, 41, new string('0', 64));
        await Merge(placeholder, HttpStatusCode.Unauthorized, "Anonymous merge denied", null);
        await Merge(placeholder, HttpStatusCode.Forbidden, "Reader merge denied", reader);
        await Merge(placeholder with { DestinationId = 40 }, HttpStatusCode.BadRequest, "Self-merge denied", admin);
        await Merge(placeholder with { SourceId = 200, DestinationId = 219 }, HttpStatusCode.Conflict, "Live investigation IDs are protected", admin);
        check((await Preview()).MergeBlockers!.Any(item => item.Contains("foreign-key")), "Unknown inbound references block merging");
        await sql("ALTER TABLE dbo.ArtworkFixture DROP CONSTRAINT FK_ArtworkFixture_Product;");
        check((await Preview()).ForeignKeys.Any(key => key.Contains("Unclassified reference column")),
            "Unclassified product-keyed columns block merging even without a foreign key");
        await sql("EXEC sys.sp_rename N'dbo.ArtworkFixture.ProductID', N'FixtureReference', N'COLUMN';");
        check((await Preview(40, 42)).MergeBlockers!.Any(item => item.Contains("identity")) &&
            (await Preview(40, 43)).MergeBlockers!.Any(item => item.Contains("published destination")) &&
            (await Preview(44, 41)).MergeBlockers!.Any(item => item.Contains("public artwork")), "Identity, publication and source artwork can each block merge");

        var preview = await Preview();
        check(preview.RecommendedProductId == 41 && preview.Source.PrivateProductFolders == 1 &&
            preview.Source.Product.Offers.Count == 2 && preview.Confirmation is not null,
            "Preview recommends a canonical product and reports private artwork only by count");
        var confirmed = placeholder with { Confirmation = preview.Confirmation! };
        await sql("UPDATE dbo.Offers SET AdvertisedPrice=2.95 WHERE ID=400;");
        await Merge(confirmed, HttpStatusCode.Conflict, "Stale confirmation rejected after offer changed", admin);
        await sql("UPDATE dbo.Offers SET AdvertisedPrice=2.90 WHERE ID=400;");
        confirmed = confirmed with { Confirmation = (await Preview()).Confirmation! };

        await sql("""
            CREATE TRIGGER dbo.TR_MergeFixture_Fail ON dbo.ProductMerges AFTER INSERT AS
            THROW 51000, 'Synthetic failure after offers and categories changed.', 1;
            """);
        await Merge(confirmed, HttpStatusCode.ServiceUnavailable, "Late SQL failure rejects the merge", admin);
        check((int)(await sql("SELECT COUNT(*) FROM dbo.Offers WHERE ProductID=40;"))! == 2 &&
            (int)(await sql("SELECT COUNT(*) FROM dbo.ProductCategories WHERE ProductID=41;"))! == 1 &&
            (bool)(await sql("SELECT IsPublished FROM dbo.Products WHERE ID=40;"))! &&
            (int)(await sql("SELECT COUNT(*) FROM dbo.ProductMerges;"))! == 0, "Late failure rolls back offers, categories, publication and audit row");
        await sql("DROP TRIGGER dbo.TR_MergeFixture_Fail;");

        using var before = await Request("api/customers/crater/40/image", admin);
        check(before.IsSuccessStatusCode && (await before.Content.ReadAsByteArrayAsync()).SequenceEqual(jpeg),
            "Owner can read source artwork before merge");
        await Merge(confirmed, HttpStatusCode.NoContent, "Administrator confirms the merge", admin);
        await Merge(confirmed, HttpStatusCode.NoContent, "Replayed confirmation is idempotent", admin);
        await Merge(confirmed with { DestinationId = 44 }, HttpStatusCode.Conflict, "Retired source cannot be redirected", admin);
        check((int)(await sql("""
            SELECT COUNT(*) FROM dbo.Offers WHERE ProductID=41 AND RetailerID=1 AND (
                (ID=400 AND AdvertisedPrice=2.90 AND ValidFrom='2001-01-01' AND ValidTo='2001-01-04' AND IsPublished=1) OR
                (ID=401 AND AdvertisedPrice=3.50 AND ValidFrom='2001-02-01' AND ValidTo='2001-02-04' AND IsPublished=0) OR
                (ID=410 AND AdvertisedPrice=4.00 AND ValidFrom='2001-03-01' AND ValidTo='2001-03-04' AND IsPublished=1));
            """))! == 3 &&
            (int)(await sql("SELECT COUNT(*) FROM dbo.OfferPromotionTypes WHERE OfferID=400 AND PromotionTypeID=2;"))! == 1,
            "Offer histories, publication and promotion links survive");
        check((int)(await sql("SELECT COUNT(*) FROM dbo.ProductCategories WHERE (ProductID=41 AND CategoryID=1 AND IsPrimary=1) OR (ProductID=41 AND CategoryID=2 AND IsPrimary=0) OR ProductID=40;"))! == 4 &&
            (int)(await sql("SELECT COUNT(*) FROM dbo.ProductMerges WHERE SourceProductID=40 AND CanonicalProductID=41;"))! == 1 &&
            (string?)await sql("SELECT ImageBlobPath FROM dbo.Products WHERE ID=40;") == "product-images/source.jpg" &&
            (string?)await sql("SELECT ImageBlobPath FROM dbo.Products WHERE ID=41;") == "product-images/keep.jpg" &&
            (await File.ReadAllBytesAsync(Path.Combine(classicRoot, "41.jpg"))).SequenceEqual(jpeg),
            "Merge retains canonical imagery, source reference, category history and exactly one audit row");

        using var source = await Request("api/products/40", null);
        using var canonical = await Request("api/products/41", null);
        using var publicOffer = await Request("api/offers/400", null);
        using var hiddenOffer = await Request("api/offers/401", null);
        using var inspection = await Request(path + "/40", admin);
        check(source.StatusCode == HttpStatusCode.NotFound && canonical.IsSuccessStatusCode && publicOffer.IsSuccessStatusCode &&
            hiddenOffer.StatusCode == HttpStatusCode.NotFound &&
            (await inspection.Content.ReadFromJsonAsync<CatalogueProductInspection>())?.MergedIntoProductId == 41,
            "Public routes hide the retired source and unpublished offer while Admin links the canonical ID");
        using var after = await Request("api/customers/crater/40/image", admin);
        using var other = await Request("api/customers/crater/40/image", reader);
        using var destination = await Request("api/customers/crater/41/image", admin);
        check(after.IsSuccessStatusCode && (await after.Content.ReadAsByteArrayAsync()).SequenceEqual(jpeg) &&
            other.StatusCode == HttpStatusCode.Forbidden && destination.StatusCode == HttpStatusCode.NotFound &&
            artwork.AttemptsUsed(owner) == 1, "Owner access, ownership boundaries and attempt accounting survive by original ID");
        try { await sql("UPDATE dbo.Products SET IsPublished=1 WHERE ID=40;"); throw new InvalidOperationException("Retired source published"); }
        catch (SqlException ex) when (ex.Number == 50211) { check(true, "Database rejects republishing retired source"); }
        try { await sql("UPDATE dbo.Offers SET ProductID=40 WHERE ID=401;"); throw new InvalidOperationException("Offer assigned to retired source"); }
        catch (SqlException ex) when (ex.Number == 50212) { check(true, "Database rejects assigning even unpublished offers to retired source"); }
    }
}
