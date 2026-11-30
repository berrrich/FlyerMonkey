using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using System.IO;
using System.Security.Cryptography;
using Azure;

namespace FlyerMonkey.Reviewer.Windows.Services;

public class ProductImageUploadService
{
    private const string ContainerName = "product-images";

    private readonly BlobServiceClient _blobServiceClient;

    public ProductImageUploadService(string connectionString)
        : this(new BlobServiceClient(connectionString)) { }

    public ProductImageUploadService(BlobServiceClient blobServiceClient)
    {
        _blobServiceClient = blobServiceClient;
    }

    public async Task<string> UploadAsync(
        string localFilePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(localFilePath))
        {
            throw new ArgumentException(
                "Image file path is required.",
                nameof(localFilePath));
        }

        if (!File.Exists(localFilePath))
        {
            throw new FileNotFoundException(
                "Product image file was not found.",
                localFilePath);
        }

        var containerClient =
            _blobServiceClient.GetBlobContainerClient(ContainerName);

        await using var input = File.Open(localFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            var hash = await SHA256.HashDataAsync(input, cancellationToken);
            var digest = Convert.ToHexString(hash).ToLowerInvariant();
            input.Position = 0;
            var blobName = $"versions/sha256/{digest}.jpg";
            var blobClient = containerClient.GetBlobClient(blobName);
            try
            {
                await blobClient.UploadAsync(input, new BlobUploadOptions
                {
                    Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All },
                    HttpHeaders = new BlobHttpHeaders { ContentType = "image/jpeg" }
                }, cancellationToken);
            }
            catch (RequestFailedException ex) when (
                (ex.Status == 409 && ex.ErrorCode == "BlobAlreadyExists")
                || (ex.Status == 412 && ex.ErrorCode == "ConditionNotMet"))
            {
                var existing = await blobClient.DownloadStreamingAsync(cancellationToken: cancellationToken);
                await using var bytes = existing.Value.Content;
                var existingHash = await SHA256.HashDataAsync(bytes, cancellationToken);
                if (existing.Value.Details.ContentLength != input.Length || !hash.AsSpan().SequenceEqual(existingHash))
                    throw new InvalidOperationException("Existing catalogue blob does not match its version key.");
            }
            return $"{ContainerName}/{blobName}";
        }
        catch (RequestFailedException ex)
        {
            // Never expose raw Azure messages, URLs or credentials.
            var code = ex.ErrorCode is { Length: > 0 and <= 80 } value &&
                value.All(char.IsAsciiLetterOrDigit) ? value : "unavailable";
            throw new InvalidOperationException(
                $"Azure Blob upload to product-images failed: HTTP {(ex.Status > 0 ? ex.Status.ToString() : "unavailable")}; Azure error code {code}.");
        }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException("Azure Blob upload to product-images timed out or was canceled; HTTP status unavailable.");
        }
    }
}
