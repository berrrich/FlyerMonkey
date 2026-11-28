using System.Data;
using FlyerMonkey.Shared.Model;
using Microsoft.Data.SqlClient;

namespace FlyerMonkey.Api.Services;

public sealed partial class CataloguePublication(string connectionString)
{
    public const string Policy = "Catalogue.Bearer";

    public async Task<bool> IsAdministratorAsync(Guid tenant, Guid subject, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        return await IsAdministratorAsync(connection, null, tenant, subject, token);
    }

    private static async Task<bool> IsAdministratorAsync(SqlConnection connection, SqlTransaction? transaction,
        Guid tenant, Guid subject, CancellationToken token)
    {
        const string sql = """
            SELECT TOP (1) 1
            FROM dbo.Users u
            JOIN dbo.UserRoles ur ON ur.UserId = u.UserId
            JOIN dbo.Roles r ON r.RoleId = ur.RoleId
            WHERE u.ExternalTenantId = @tenant AND u.ExternalUserId = @subject
                AND u.Status = N'Active' AND r.Name = N'Administrator';
            """;
        await using var command = new SqlCommand(sql, connection, transaction);
        command.Parameters.Add("@tenant", SqlDbType.UniqueIdentifier).Value = tenant;
        command.Parameters.Add("@subject", SqlDbType.UniqueIdentifier).Value = subject;
        return await command.ExecuteScalarAsync(token) is not null;
    }

    public async Task<CataloguePublicationSnapshot> ReadAsync(CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        const string sql = """
            SELECT ID, Name, IsPublished FROM dbo.Products ORDER BY Name, ID;
            SELECT o.ID, p.Name, o.IsPublished, o.ProductID, r.Name, o.ValidTo
            FROM dbo.Offers o
            JOIN dbo.Products p ON p.ID = o.ProductID
            LEFT JOIN dbo.Retailers r ON r.ID = o.RetailerID
            ORDER BY p.Name, o.ValidTo DESC, o.ID;
            """;
        await using var command = new SqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(token);
        var products = new List<CataloguePublicationRow>();
        var offers = new List<CataloguePublicationRow>();
        while (await reader.ReadAsync(token))
            products.Add(new(reader.GetInt32(0), reader.GetString(1), reader.GetBoolean(2), null, null, null));
        await reader.NextResultAsync(token);
        while (await reader.ReadAsync(token))
            offers.Add(new(Convert.ToInt64(reader.GetValue(0)), reader.GetString(1), reader.GetBoolean(2),
                reader.GetInt32(3), reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetDateTime(5)));
        return new(products, offers);
    }

    public async Task<bool> SetAsync(bool offer, long id, bool published, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        var sql = offer
            ? """
              UPDATE dbo.Offers SET IsPublished = @published,
                  RequiredProductPublication = CASE WHEN @published = 1 THEN CONVERT(bit, 1) END
              WHERE ID = @id;
              SELECT @@ROWCOUNT;
              """
            : """
              UPDATE dbo.Products SET IsPublished = @published WHERE ID = @id;
              SELECT @@ROWCOUNT;
              """;
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@published", SqlDbType.Bit).Value = published;
        command.Parameters.Add("@id", offer ? SqlDbType.BigInt : SqlDbType.Int).Value = id;
        return (int)(await command.ExecuteScalarAsync(token))! == 1;
    }
}
