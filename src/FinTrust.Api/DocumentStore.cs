using Amazon;
using Amazon.S3;
using Amazon.S3.Model;

namespace FinTrust.Api;

/// <summary>
/// Stores KYC documents locally by default, or in S3 when configured.
/// The same storage key is used by upload and authenticated view endpoints.
/// </summary>
public sealed class DocumentStore : IDisposable
{
    private readonly IAmazonS3? _s3;
    private readonly string? _bucket;
    private readonly string _root;
    private bool _disposed;

    public DocumentStore(IConfiguration config, IWebHostEnvironment env)
    {
        _root = Path.GetFullPath(Path.Combine(env.ContentRootPath, "uploads"));

        // Support both the Storage settings and the AWS settings already
        // present in this project. S3 is opt-in when using AWS settings.
        var storageBucket = config["Storage:Bucket"];
        var useAwsS3 = bool.TryParse(config["AWS:UseS3"], out var enabled) && enabled;
        _bucket = !string.IsNullOrWhiteSpace(storageBucket)
            ? storageBucket
            : useAwsS3 ? config["AWS:S3Bucket"] : null;

        if (!string.IsNullOrWhiteSpace(_bucket))
        {
            var region = config["Storage:Region"] ?? config["AWS:Region"];
            _s3 = string.IsNullOrWhiteSpace(region)
                ? new AmazonS3Client()
                : new AmazonS3Client(RegionEndpoint.GetBySystemName(region));
        }
        else if (useAwsS3)
        {
            throw new InvalidOperationException(
                "AWS:UseS3 is true, but AWS:S3Bucket is empty. Configure a bucket or disable S3.");
        }
    }

    public async Task Save(string key, Stream stream, string? contentType)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var safeKey = ValidateKey(key);

        // Upload endpoint enforces a 5 MB limit; buffering also allows S3 to
        // know the complete content length and keeps the request stream owned
        // by ASP.NET Core.
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        buffer.Position = 0;

        if (_s3 is not null)
        {
            await _s3.PutObjectAsync(new PutObjectRequest
            {
                BucketName = _bucket!,
                Key = safeKey,
                InputStream = buffer,
                ContentType = string.IsNullOrWhiteSpace(contentType)
                    ? GuessType(safeKey)
                    : contentType
            });
            return;
        }

        var path = LocalPath(safeKey);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var output = new FileStream(
            path, FileMode.Create, FileAccess.Write, FileShare.None,
            bufferSize: 81920, useAsync: true);
        await buffer.CopyToAsync(output);
    }

    public async Task<(Stream Stream, string ContentType)> Open(string key)
    {
        var safeKey = ValidateKey(key);

        if (_s3 is not null)
        {
            using var response = await _s3.GetObjectAsync(_bucket!, safeKey);
            var contentType = response.Headers.ContentType;
            var output = new MemoryStream();
            await response.ResponseStream.CopyToAsync(output);
            output.Position = 0;
            return (output, string.IsNullOrWhiteSpace(contentType)
                ? GuessType(safeKey)
                : contentType);
        }

        var path = LocalPath(safeKey);
        var memory = new MemoryStream();
        await using (var input = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 81920, useAsync: true))
        {
            await input.CopyToAsync(memory);
        }

        memory.Position = 0;
        return (memory, GuessType(safeKey));
    }

    private string LocalPath(string key)
    {
        var rootWithSeparator = _root.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(
            _root, key.Replace('/', Path.DirectorySeparatorChar)));
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!fullPath.StartsWith(rootWithSeparator, comparison))
            throw new InvalidOperationException("Invalid storage key.");

        return fullPath;
    }

    private static string ValidateKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || Path.IsPathRooted(key) ||
            key.Contains('\\') || key.Split('/').Any(part =>
                string.IsNullOrWhiteSpace(part) || part is "." or ".."))
        {
            throw new InvalidOperationException("Invalid storage key.");
        }

        return key;
    }

    private static string GuessType(string key) =>
        Path.GetExtension(key).ToLowerInvariant() switch
        {
            ".pdf" => "application/pdf",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            _ => "application/octet-stream"
        };

    public void Dispose()
    {
        if (_disposed) return;
        _s3?.Dispose();
        _disposed = true;
    }
}
