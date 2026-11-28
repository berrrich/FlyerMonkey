using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using FlyerMonkey.Shared.Model;
using Microsoft.Data.SqlClient;

namespace FlyerMonkey.Api.Services;

public sealed partial class CataloguePublication
{
    internal static string MergeFingerprint(object value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    public async Task<(bool Ready, int? CanonicalId, bool SourceHasAliases, bool DestinationRetired)> ReadMergeStateAsync(
        int sourceId, int destinationId, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        return await ReadMergeStateAsync(connection, null, sourceId, destinationId, token);
    }

    private static async Task<(bool Ready, int? CanonicalId, bool SourceHasAliases, bool DestinationRetired)> ReadMergeStateAsync(
        SqlConnection connection, SqlTransaction? transaction, int sourceId, int destinationId, CancellationToken token)
    {
        const string sql = """
            IF OBJECT_ID('dbo.ProductMerges','U') IS NULL
                OR NOT EXISTS (SELECT 1 FROM sys.triggers WHERE object_id = OBJECT_ID('dbo.TR_Products_PreventMergedPublication') AND is_disabled = 0)
                OR NOT EXISTS (SELECT 1 FROM sys.triggers WHERE object_id = OBJECT_ID('dbo.TR_Offers_PreventMergedAssociation') AND is_disabled = 0)
            BEGIN SELECT CONVERT(bit,0), CONVERT(int,NULL), CONVERT(bit,0), CONVERT(bit,0); RETURN; END;
            EXEC sys.sp_executesql N'
                SELECT CONVERT(bit,1),
                  (SELECT CanonicalProductID FROM dbo.ProductMerges WHERE SourceProductID = @source),
                  CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.ProductMerges WHERE CanonicalProductID = @source) THEN 1 ELSE 0 END),
                  CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.ProductMerges WHERE SourceProductID = @destination) THEN 1 ELSE 0 END);',
                  N'@source int, @destination int', @source, @destination;
            """;
        await using var command = MergeCommand(sql, connection, transaction, sourceId, destinationId);
        await using var reader = await command.ExecuteReaderAsync(token);
        await reader.ReadAsync(token);
        return (reader.GetBoolean(0), Optional<int?>(reader, 1), reader.GetBoolean(2), reader.GetBoolean(3));
    }

    public async Task<int> MergeAsync(CatalogueProductMerge request, string databaseFingerprint,
        Guid tenant, Guid admin, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, token);
        if (!await IsAdministratorAsync(connection, transaction, tenant, admin, token)) return 403;
        var sourceId = request.SourceId;
        var destinationId = request.DestinationId;
        const string lockSql = """
            DECLARE @first int = CASE WHEN @source < @destination THEN @source ELSE @destination END;
            DECLARE @second int = CASE WHEN @source < @destination THEN @destination ELSE @source END;
            DECLARE @locked int;
            SELECT @locked = ID FROM dbo.Products WITH (UPDLOCK, HOLDLOCK) WHERE ID = @first;
            SELECT @locked = ID FROM dbo.Products WITH (UPDLOCK, HOLDLOCK) WHERE ID = @second;
            """;
        await using (var command = MergeCommand(lockSql, connection, transaction, sourceId, destinationId))
            await command.ExecuteNonQueryAsync(token);

        var state = await ReadMergeStateAsync(connection, transaction, sourceId, destinationId, token);
        if (!state.Ready) return 503;
        if (state.CanonicalId is int existing) return existing == destinationId ? 204 : 409;
        if (state.SourceHasAliases || state.DestinationRetired) return 409;

        var source = await ReadProductAsync(connection, transaction, sourceId, token);
        var destination = await ReadProductAsync(connection, transaction, destinationId, token);
        if (source is null || destination is null) return 404;
        var keys = await ReadMergeForeignKeysAsync(connection, transaction, token);
        if (!keys.Complete || keys.Unclassified || MergeFingerprint(new { source, destination, keys.Keys }) != databaseFingerprint)
            return 409;
        if (source.ProviderListings.Count > 0 || !destination.IsPublished && source.Offers.Any(offer => offer.IsPublished))
            return 409;

        const string sql = """
            SET NOCOUNT ON;
            SELECT o.* INTO #ExpectedOffers FROM dbo.Offers o WHERE o.ProductID IN (@source, @destination);
            UPDATE #ExpectedOffers SET ProductID = @destination WHERE ProductID = @source;
            UPDATE dbo.Offers SET ProductID = @destination WHERE ProductID = @source;
            IF @@ROWCOUNT <> @offers THROW 50213, 'Unexpected offer reassignment count.', 1;

            INSERT dbo.ProductCategories (ProductID, CategoryID, IsPrimary)
            SELECT @destination, s.CategoryID, 0 FROM dbo.ProductCategories s
            WHERE s.ProductID = @source AND NOT EXISTS
                (SELECT 1 FROM dbo.ProductCategories d WHERE d.ProductID = @destination AND d.CategoryID = s.CategoryID);

            UPDATE dbo.Products SET IsPublished = 0, UpdatedUtc = SYSUTCDATETIME() WHERE ID = @source;
            IF @@ROWCOUNT <> 1 THROW 50214, 'Source retirement failed.', 1;
            INSERT dbo.ProductMerges (SourceProductID, CanonicalProductID, AdministratorTenant, AdministratorSubject)
                VALUES (@source, @destination, @tenant, @admin);
            IF EXISTS (SELECT * FROM #ExpectedOffers EXCEPT SELECT o.* FROM dbo.Offers o WHERE o.ProductID = @destination)
                OR EXISTS (SELECT o.* FROM dbo.Offers o WHERE o.ProductID IN (@source, @destination) EXCEPT SELECT * FROM #ExpectedOffers)
                THROW 50215, 'Offer history or publication changed unexpectedly.', 1;
            """;
        await using var merge = MergeCommand(sql, connection, transaction, sourceId, destinationId);
        merge.Parameters.Add("@offers", SqlDbType.Int).Value = source.Offers.Count;
        merge.Parameters.Add("@tenant", SqlDbType.UniqueIdentifier).Value = tenant;
        merge.Parameters.Add("@admin", SqlDbType.UniqueIdentifier).Value = admin;
        await merge.ExecuteNonQueryAsync(token);
        await transaction.CommitAsync(token);
        return 204;
    }

    private static SqlCommand MergeCommand(string sql, SqlConnection connection, SqlTransaction? transaction,
        int sourceId, int destinationId)
    {
        var command = new SqlCommand(sql, connection, transaction);
        command.Parameters.Add("@source", SqlDbType.Int).Value = sourceId;
        command.Parameters.Add("@destination", SqlDbType.Int).Value = destinationId;
        return command;
    }
}
