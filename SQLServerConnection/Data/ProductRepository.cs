using FlyerMonkey.Shared.Model;
using Microsoft.Data.SqlClient;
using System.Data;

namespace SQLServerConnection.Data;

public sealed class ProductRepository : IProductRepository
{
    private readonly string _connectionString;
    public async Task<int> AddProductAsync(
        Product product, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionWithRetryAsync(cancellationToken);
        return await AddProductAsync(product, connection, null, cancellationToken);
    }

    public async Task<int> AddProductAsync(
        Product product, SqlConnection connection, SqlTransaction? transaction,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
INSERT INTO Products
(
    Name,
    Brand,
    Variant,
    PackSizeText,
    Barcode,
    Category,
    ImageBlobPath
)
OUTPUT INSERTED.ID
VALUES
(
    @Name,
    @Brand,
    @Variant,
    @PackSizeText,
    @Barcode,
    @Category,
    @ImageBlobPath
);
""";

await using var command =
            new SqlCommand(sql, connection, transaction)
            {
                CommandType = CommandType.Text
            };

        command.Parameters.AddWithValue(
            "@Name",
            product.Name);

        command.Parameters.AddWithValue(
            "@Brand",
            (object?)product.Brand ?? DBNull.Value);

        command.Parameters.AddWithValue(
            "@Variant",
            (object?)product.Variant ?? DBNull.Value);

        command.Parameters.AddWithValue(
            "@PackSizeText",
            (object?)product.PackSizeText ?? DBNull.Value);

        command.Parameters.AddWithValue(
            "@Barcode",
            (object?)product.Barcode ?? DBNull.Value);

        command.Parameters.AddWithValue(
            "@Category",
            (object?)product.Category ?? DBNull.Value);

        command.Parameters.AddWithValue(
    "@ImageBlobPath",
    (object?)product.ImageBlobPath ?? DBNull.Value);
        var result =
            await command.ExecuteScalarAsync(cancellationToken);

        return Convert.ToInt32(result);
    }

    public async Task SaveProductCategoriesAsync(
        int productId, string? primaryCategory, IEnumerable<string>? categories, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(primaryCategory) && !(categories?.Any(c => !string.IsNullOrWhiteSpace(c)) ?? false))
            return;
        await using var connection = await OpenConnectionWithRetryAsync(cancellationToken);
        await SaveProductCategoriesAsync(productId, primaryCategory, categories, connection, null, cancellationToken);
    }

    public async Task SaveProductCategoriesAsync(
        int productId, string? primaryCategory, IEnumerable<string>? categories, SqlConnection connection, SqlTransaction? transaction,
        CancellationToken cancellationToken = default)
    {
        var categoryNames = (categories ?? Enumerable.Empty<string>())
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!string.IsNullOrWhiteSpace(primaryCategory))
        {
            primaryCategory = primaryCategory.Trim();

            if (!categoryNames.Contains(
                primaryCategory,
                StringComparer.OrdinalIgnoreCase))
            {
                categoryNames.Insert(0, primaryCategory);
            }
        }

        if (categoryNames.Count == 0)
            return;

        const string sql = """
        INSERT INTO dbo.ProductCategories
            (ProductID, CategoryID, IsPrimary)
        SELECT
            @ProductID,
            c.ID,
            CASE
            WHEN LOWER(c.Name) = LOWER(@PrimaryCategory) THEN 1
            ELSE 0
        END
        FROM dbo.Categories c
        WHERE c.Name = @CategoryName
          AND c.IsActive = 1
          AND NOT EXISTS
          (
              SELECT 1
              FROM dbo.ProductCategories pc
              WHERE pc.ProductID = @ProductID
                AND pc.CategoryID = c.ID
          );
        """;

foreach (var categoryName in categoryNames)
        {
            await using var command =
                new SqlCommand(sql, connection, transaction);

            command.Parameters.AddWithValue(
                "@ProductID", productId);

            command.Parameters.AddWithValue(
                "@PrimaryCategory",
                (object?)primaryCategory ?? DBNull.Value);

            command.Parameters.AddWithValue(
                "@CategoryName", categoryName);

            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private readonly bool _publishedOnly;

    public ProductRepository(string connectionString, bool publishedOnly = false)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException(
                "A database connection string is required.",
                nameof(connectionString));
        }

        _connectionString = connectionString;
        _publishedOnly = publishedOnly;
    }

    private async Task<SqlConnection> OpenConnectionWithRetryAsync(
        CancellationToken cancellationToken)
    {
        const int maxAttempts = 3;
        SqlException? lastException = null;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            var connection = new SqlConnection(_connectionString);

            try
            {
                await connection.OpenAsync();
                return connection;
            }
            catch (SqlException ex)
            {
                lastException = ex;
                await connection.DisposeAsync();

                if (attempt == maxAttempts)
                {
                    break;
                }

                var delay = TimeSpan.FromSeconds(Math.Pow(2, attempt));

                Console.WriteLine(
                    $"SQL connection attempt {attempt} failed. " +
                    $"Retrying in {delay.TotalSeconds:0} seconds.");

                await Task.Delay(delay, cancellationToken);
            }
        }

        throw new InvalidOperationException(
            $"Unable to connect to SQL Server after {maxAttempts} attempts.",
            lastException);
    }

    public async Task<List<Product>> GetProductsAsync(
        CancellationToken cancellationToken = default)
    {
        var products = new List<Product>();

        var sql = $$"""
    SELECT
        ID,
        Name,
        Brand,
        Variant,
        PackSizeText,
        Barcode,
        Category,
        ImageBlobPath
    FROM dbo.Products
    {{(_publishedOnly ? "WHERE IsPublished = 1" : "")}}
    ORDER BY Name
    """;

        await using var connection =
            await OpenConnectionWithRetryAsync(cancellationToken);

        await using var command =
            new SqlCommand(sql, connection)
            {
                CommandType = CommandType.Text
            };

        await using var reader =
            await command.ExecuteReaderAsync(cancellationToken);

        while (await reader.ReadAsync(cancellationToken))
        {
            products.Add(new Product
            {
                ID = reader["ID"] == DBNull.Value
        ? 0
        : Convert.ToInt32(reader["ID"]),

                Name = reader["Name"] == DBNull.Value
        ? string.Empty
        : reader["Name"]?.ToString() ?? string.Empty,

                Brand = reader["Brand"] == DBNull.Value
        ? null
        : reader["Brand"]?.ToString(),

                Variant = reader["Variant"] == DBNull.Value
        ? null
        : reader["Variant"]?.ToString(),

                PackSizeText = reader["PackSizeText"] == DBNull.Value
        ? null
        : reader["PackSizeText"]?.ToString(),

                Barcode = reader["Barcode"] == DBNull.Value
        ? null
        : reader["Barcode"]?.ToString(),

                Category = reader["Category"] == DBNull.Value
        ? null
        : reader["Category"]?.ToString(),

                ImageBlobPath = reader["ImageBlobPath"] == DBNull.Value
        ? null
        : reader["ImageBlobPath"]?.ToString()
            });
        }

        await reader.CloseAsync();

        // Load multiple categories for each product.
        const string categorySql = """
SELECT
pc.ProductID,
c.Name AS CategoryName,
pc.IsPrimary
FROM dbo.ProductCategories pc
INNER JOIN dbo.Categories c
    ON c.ID = pc.CategoryID
ORDER BY
    pc.ProductID,
    pc.IsPrimary DESC,
    c.Name;
""";

        await using var categoryCommand =
            new SqlCommand(categorySql, connection);

        await using var categoryReader =
            await categoryCommand.ExecuteReaderAsync(cancellationToken);

        var productLookup = products.ToDictionary(p => p.ID);

        while (await categoryReader.ReadAsync(cancellationToken))
        {
            int productId =
                Convert.ToInt32(categoryReader["ProductID"]);

            string categoryName =
                categoryReader["CategoryName"]?.ToString()
                ?? string.Empty;

            if (productLookup.TryGetValue(productId, out var product)
                && !string.IsNullOrWhiteSpace(categoryName))
            {
                product.Categories.Add(categoryName);

                if (Convert.ToBoolean(categoryReader["IsPrimary"]))
                {
                    product.PrimaryCategory = categoryName;
                }

            }
        }

        return products;
    }
}
