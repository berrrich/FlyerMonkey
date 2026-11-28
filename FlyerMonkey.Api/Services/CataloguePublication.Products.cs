using System.Data;
using System.Text.Json;
using FlyerMonkey.Shared.Model;
using Microsoft.Data.SqlClient;

namespace FlyerMonkey.Api.Services;

public sealed partial class CataloguePublication
{
    public async Task<string?> ReadProductImageReferenceAsync(int id, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var command = new SqlCommand("SELECT ImageBlobPath FROM dbo.Products WHERE ID = @id;", connection);
        command.Parameters.Add("@id", SqlDbType.Int).Value = id;
        return await command.ExecuteScalarAsync(token) as string;
    }

    public async Task<CatalogueProductAdmin?> ReadProductAsync(int id, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        return await ReadProductAsync(connection, null, id, token);
    }

    private static async Task<CatalogueProductAdmin?> ReadProductAsync(
        SqlConnection connection, SqlTransaction? transaction, int id, CancellationToken token)
    {
        const string sql = """
            SELECT ID, Name, Brand, Variant, PackSizeText, Barcode, Category, ImageBlobPath, IsPublished
            FROM dbo.Products WHERE ID = @id;
            SELECT c.ID, c.Name, c.IsActive, pc.ProductID, pc.IsPrimary
            FROM dbo.Categories c
            LEFT JOIN dbo.ProductCategories pc ON pc.CategoryID = c.ID AND pc.ProductID = @id
            WHERE c.IsActive = 1 OR pc.ProductID IS NOT NULL
            ORDER BY c.Name, c.ID;
            SELECT o.ID, o.RetailerID, o.RetailerLocationID, r.Name, o.AdvertisedPrice, o.ValidFrom, o.ValidTo, o.IsPublished,
                (SELECT COUNT_BIG(*) FROM dbo.OfferPromotionTypes pt WHERE pt.OfferID = o.ID)
            FROM dbo.Offers o LEFT JOIN dbo.Retailers r ON r.ID = o.RetailerID
            WHERE o.ProductID = @id ORDER BY o.ValidFrom DESC, o.ID;
            SELECT ID, DeliveryProviderID, RetailerID, RetailerLocationID
            FROM dbo.ProviderListings WHERE ProductID = @id ORDER BY ID;
            """;
        await using var command = new SqlCommand(sql, connection, transaction);
        command.Parameters.Add("@id", SqlDbType.Int).Value = id;
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return null;

        var product = new CatalogueProductAdmin(id, reader.GetString(1), Optional<string>(reader, 2),
            Optional<string>(reader, 3), Optional<string>(reader, 4), Optional<string>(reader, 5),
            Optional<string>(reader, 6), Optional<string>(reader, 7), reader.GetBoolean(8), [], [], []);
        await reader.NextResultAsync(token);
        while (await reader.ReadAsync(token))
            product.Categories.Add(new(reader.GetInt32(0), reader.GetString(1), reader.GetBoolean(2),
                !reader.IsDBNull(3), Optional<bool?>(reader, 4) == true));
        await reader.NextResultAsync(token);
        while (await reader.ReadAsync(token))
            product.Offers.Add(new(Convert.ToInt64(reader.GetValue(0)), Optional<int?>(reader, 1),
                Optional<int?>(reader, 2), Optional<string>(reader, 3), Optional<decimal?>(reader, 4),
                Optional<DateTime?>(reader, 5), Optional<DateTime?>(reader, 6), reader.GetBoolean(7), reader.GetInt64(8)));
        await reader.NextResultAsync(token);
        while (await reader.ReadAsync(token))
            product.ProviderListings.Add(new(Convert.ToInt64(reader.GetValue(0)), Optional<int?>(reader, 1),
                Optional<int?>(reader, 2), Optional<int?>(reader, 3)));
        return product;
    }

    private static T? Optional<T>(SqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? default : (T)reader.GetValue(ordinal);

    public async Task<(List<string> Keys, bool Complete, bool Unclassified)> ReadMergeForeignKeysAsync(CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        return await ReadMergeForeignKeysAsync(connection, null, token);
    }

    private static async Task<(List<string> Keys, bool Complete, bool Unclassified)> ReadMergeForeignKeysAsync(
        SqlConnection connection, SqlTransaction? transaction, CancellationToken token)
    {
        const string sql = """
            SELECT HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'VIEW DEFINITION');
            SELECT f.name, OBJECT_SCHEMA_NAME(f.parent_object_id), OBJECT_NAME(f.parent_object_id),
                COL_NAME(fc.parent_object_id, fc.parent_column_id), OBJECT_NAME(f.referenced_object_id),
                COL_NAME(fc.referenced_object_id, fc.referenced_column_id),
                f.delete_referential_action_desc, f.update_referential_action_desc, f.is_disabled, f.is_not_trusted
            FROM sys.foreign_keys f JOIN sys.foreign_key_columns fc ON f.object_id = fc.constraint_object_id
            WHERE f.referenced_object_id IN (OBJECT_ID('dbo.Products'), OBJECT_ID('dbo.Offers'))
            ORDER BY f.name, fc.constraint_column_id;
            SELECT SCHEMA_NAME(t.schema_id), t.name, c.name
            FROM sys.tables t JOIN sys.columns c ON c.object_id = t.object_id
            WHERE c.name IN ('ProductID', 'OfferID', 'SourceProductID', 'CanonicalProductID')
            ORDER BY SCHEMA_NAME(t.schema_id), t.name, c.name;
            """;
        await using var command = new SqlCommand(sql, connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(token);
        var complete = await reader.ReadAsync(token) && !reader.IsDBNull(0) && reader.GetInt32(0) == 1;
        var unclassified = false;
        var keys = new List<string>();
        await reader.NextResultAsync(token);
        while (await reader.ReadAsync(token))
        {
            var (schema, table, column, parent, target) =
                (reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5));
            var expected = (table, column, parent, target) is
                ("Offers", "ProductID", "Products", "ID") or
                ("Offers", "RequiredProductPublication", "Products", "IsPublished") or
                ("ProductCategories", "ProductID", "Products", "ID") or
                ("ProviderListings", "ProductID", "Products", "ID") or
                ("OfferPromotionTypes", "OfferID", "Offers", "ID") or
                ("ProductMerges", "SourceProductID" or "CanonicalProductID", "Products", "ID");
            var healthy = !reader.GetBoolean(8) && !reader.GetBoolean(9);
            unclassified |= schema != "dbo" || !expected || !healthy ||
                reader.GetString(6) != "NO_ACTION" || reader.GetString(7) != "NO_ACTION";
            keys.Add($"{reader.GetString(0)} · {schema}.{table}.{column} → dbo.{parent}.{target} " +
                $"(delete {reader.GetString(6)}, update {reader.GetString(7)}{(healthy ? "" : ", disabled or untrusted")})");
        }
        await reader.NextResultAsync(token);
        while (await reader.ReadAsync(token))
        {
            var (schema, table, column) = (reader.GetString(0), reader.GetString(1), reader.GetString(2));
            if (schema == "dbo" && (table, column) is
                ("Offers" or "ProductCategories" or "ProviderListings", "ProductID") or
                ("OfferPromotionTypes", "OfferID") or ("ProductMerges", "SourceProductID" or "CanonicalProductID"))
                continue;
            unclassified = true;
            keys.Add($"Unclassified reference column {schema}.{table}.{column}");
        }
        return (keys, complete, unclassified);
    }

    // Status codes are returned before the caller commits, so any rejected edit rolls back.
    public async Task<int> EditProductAsync(int id, CatalogueProductEdit edit, CancellationToken token)
    {
        const string sql = """
            SET NOCOUNT ON;
            IF NOT EXISTS (SELECT 1 FROM dbo.Products WITH (UPDLOCK, HOLDLOCK) WHERE ID = @id)
            BEGIN SELECT 404; RETURN; END;
            IF OBJECT_ID('dbo.ProductMerges','U') IS NOT NULL
            BEGIN
                DECLARE @retired bit;
                EXEC sys.sp_executesql N'SELECT @retired = CASE WHEN EXISTS
                    (SELECT 1 FROM dbo.ProductMerges WHERE SourceProductID = @id) THEN 1 ELSE 0 END;',
                    N'@id int, @retired bit OUTPUT', @id, @retired OUTPUT;
                IF @retired = 1 BEGIN SELECT 409; RETURN; END;
            END;

            DECLARE @Selected TABLE (ID int PRIMARY KEY);
            INSERT INTO @Selected SELECT CONVERT(int, value) FROM OPENJSON(@categories);

            IF EXISTS (
                SELECT 1 FROM @Selected s
                LEFT JOIN dbo.Categories c ON c.ID = s.ID
                LEFT JOIN dbo.ProductCategories pc ON pc.ProductID = @id AND pc.CategoryID = s.ID
                WHERE c.ID IS NULL OR (c.IsActive = 0 AND pc.ProductID IS NULL)
            )
            BEGIN SELECT 400; RETURN; END;

            UPDATE dbo.Products
            SET Name = @name, Brand = @brand, Variant = @variant, PackSizeText = @pack,
                Category = CASE
                    WHEN @primary IS NULL AND NOT EXISTS
                         (SELECT 1 FROM dbo.ProductCategories WHERE ProductID = @id AND IsPrimary = 1) THEN Category
                    WHEN EXISTS (SELECT 1 FROM dbo.ProductCategories
                                 WHERE ProductID = @id AND CategoryID = @primary AND IsPrimary = 1) THEN Category
                    ELSE (SELECT Name FROM dbo.Categories WHERE ID = @primary)
                END,
                UpdatedUtc = SYSUTCDATETIME()
            WHERE ID = @id;

            DELETE pc FROM dbo.ProductCategories pc
            WHERE pc.ProductID = @id AND NOT EXISTS (SELECT 1 FROM @Selected s WHERE s.ID = pc.CategoryID);

            UPDATE dbo.ProductCategories SET IsPrimary = 0
            WHERE ProductID = @id AND IsPrimary = 1 AND (@primary IS NULL OR CategoryID <> @primary);
            UPDATE dbo.ProductCategories SET IsPrimary = 1
            WHERE ProductID = @id AND CategoryID = @primary AND IsPrimary = 0;

            INSERT INTO dbo.ProductCategories (ProductID, CategoryID, IsPrimary)
            SELECT @id, s.ID, CASE WHEN s.ID = @primary THEN 1 ELSE 0 END FROM @Selected s
            WHERE NOT EXISTS (SELECT 1 FROM dbo.ProductCategories pc WHERE pc.ProductID = @id AND pc.CategoryID = s.ID);
            SELECT 204;
            """;
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, token);
        await using var command = new SqlCommand(sql, connection, transaction);
        command.Parameters.Add("@id", SqlDbType.Int).Value = id;
        command.Parameters.Add("@name", SqlDbType.NVarChar, 250).Value = edit.Name.Trim();
        command.Parameters.Add("@brand", SqlDbType.NVarChar, 100).Value = Clean(edit.Brand);
        command.Parameters.Add("@variant", SqlDbType.NVarChar, 150).Value = Clean(edit.Variant);
        command.Parameters.Add("@pack", SqlDbType.NVarChar, 100).Value = Clean(edit.PackSizeText);
        command.Parameters.Add("@categories", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(edit.CategoryIds);
        command.Parameters.Add("@primary", SqlDbType.Int).Value = (object?)edit.PrimaryCategoryId ?? DBNull.Value;
        var status = (int)(await command.ExecuteScalarAsync(token))!;
        if (status == 204) await transaction.CommitAsync(token);
        return status;
    }

    private static object Clean(string? value) => string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();
}
