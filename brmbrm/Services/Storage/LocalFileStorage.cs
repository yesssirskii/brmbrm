using BrmBrm.Common;
using BrmBrm.Interfaces;

namespace BrmBrm.Services;

/// <summary>
/// Stores uploads on local disk under wwwroot/uploads, served as static files.
/// Fine for development; swap for S3/Azure Blob/Cloudflare R2 in production.
/// </summary>
public class LocalFileStorage(IWebHostEnvironment env) : IFileStorage
{
    public const long MaxImageBytes = 10 * 1024 * 1024;

    private string Root => Path.Combine(env.WebRootPath ?? Path.Combine(env.ContentRootPath, "wwwroot"), "uploads");

    public async Task<string> SaveAsync(string folder, IFormFile file, CancellationToken ct)
    {
        if (file.Length is 0 or > MaxImageBytes)
            throw ApiException.BadRequest("Images must be between 1 byte and 10 MB.", "invalid_file_size");
        var extension = await DetectExtensionAsync(file, ct)
                        ?? throw ApiException.BadRequest("Only JPEG, PNG and WebP images are allowed.", "invalid_file_type");

        var directory = Path.Combine(Root, folder);
        Directory.CreateDirectory(directory);
        var fileName = $"{Guid.CreateVersion7()}{extension}";

        await using (var stream = File.Create(Path.Combine(directory, fileName)))
            await file.CopyToAsync(stream, ct);

        return $"/uploads/{folder.Replace('\\', '/')}/{fileName}";
    }

    /// <summary>
    /// Goes by the file's first bytes, because the type the client sends can be anything. HEIC isn't accepted:
    /// most browsers and the static file server don't know it. The app always sends JPEG.
    /// </summary>
    private static async Task<string?> DetectExtensionAsync(IFormFile file, CancellationToken ct)
    {
        var start = new byte[12];
        await using var stream = file.OpenReadStream();
        var read = await stream.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, ct);
        return ImageExtension(start.AsSpan(0, read));
    }

    public static string? ImageExtension(ReadOnlySpan<byte> start) =>
        start.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? ".jpg"
        : start.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? ".png"
        : start.Length >= 12 && start.StartsWith("RIFF"u8) && start[8..].StartsWith("WEBP"u8) ? ".webp"
        : null;

    public Task DeleteAsync(string publicPath, CancellationToken ct)
    {
        if (!publicPath.StartsWith("/uploads/", StringComparison.Ordinal) || publicPath.Contains(".."))
            return Task.CompletedTask;

        var fullPath = Path.Combine(Root, publicPath["/uploads/".Length..]);
        if (File.Exists(fullPath))
            File.Delete(fullPath);
        return Task.CompletedTask;
    }
}
