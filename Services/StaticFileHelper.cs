#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace AspNetSpaTemplate.Services;

/// <summary>
/// Provides asynchronous file I/O operations for static files.
/// Uses FileStream with asynchronous options and File.ReadAllBytesAsync
/// to avoid blocking the request thread on file operations.
/// </summary>
public static class StaticFileHelper
{
    private const int DefaultBufferSize = 81920;

    /// <summary>
    /// Reads all bytes from a file asynchronously using File.ReadAllBytesAsync.
    /// </summary>
    /// <param name="path">The path to the file to read.</param>
    /// <param name="cancellationToken">Cancellation token for the operation.</param>
    /// <returns>A task that represents the asynchronous read operation. The task result contains the file contents as a byte array.</returns>
    /// <exception cref="FileNotFoundException">Thrown when the file does not exist.</exception>
    /// <exception cref="IOException">Thrown when an I/O error occurs.</exception>
    public static Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return File.ReadAllBytesAsync(path, cancellationToken);
    }

    /// <summary>
    /// Reads all bytes from a file asynchronously using FileStream with asynchronous options.
    /// This method provides more control over the file stream configuration.
    /// </summary>
    /// <param name="path">The path to the file to read.</param>
    /// <param name="bufferSize">The buffer size for the FileStream. Defaults to 81920 bytes.</param>
    /// <param name="cancellationToken">Cancellation token for the operation.</param>
    /// <returns>A task that represents the asynchronous read operation. The task result contains the file contents as a byte array.</returns>
    /// <exception cref="FileNotFoundException">Thrown when the file does not exist.</exception>
    /// <exception cref="IOException">Thrown when an I/O error occurs.</exception>
    public static async Task<byte[]> ReadAllBytesWithStreamAsync(
        string path,
        int bufferSize = DefaultBufferSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        var buffer = new byte[stream.Length];
        var totalRead = 0;
        while (totalRead < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(totalRead), cancellationToken);
            if (read == 0)
                break;
            totalRead += read;
        }

        if (totalRead < buffer.Length)
        {
            Array.Resize(ref buffer, totalRead);
        }

        return buffer;
    }

    /// <summary>
    /// Writes a file's contents to the HTTP response body asynchronously.
    /// Uses the file provider to get file information and streams the content directly to the response.
    /// </summary>
    /// <param name="context">The HTTP context containing the response.</param>
    /// <param name="fileProvider">The file provider to use for retrieving file information.</param>
    /// <param name="subPath">The sub-path of the file within the file provider.</param>
    /// <param name="cancellationToken">Cancellation token for the operation.</param>
    /// <returns>A task that represents the asynchronous write operation.</returns>
    /// <exception cref="FileNotFoundException">Thrown when the file does not exist.</exception>
    public static async Task WriteFileAsync(
        HttpContext context,
        IFileProvider fileProvider,
        string subPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(fileProvider);
        ArgumentException.ThrowIfNullOrEmpty(subPath);

        var fileInfo = fileProvider.GetFileInfo(subPath);
        if (!fileInfo.Exists)
        {
            throw new FileNotFoundException($"File not found: {subPath}", subPath);
        }

        context.Response.ContentLength = fileInfo.Length;

        await using var stream = fileInfo.CreateReadStream();
        await stream.CopyToAsync(context.Response.Body, DefaultBufferSize, cancellationToken);
    }

    /// <summary>
    /// Writes a file's contents to the HTTP response body asynchronously using FileStream directly.
    /// </summary>
    /// <param name="context">The HTTP context containing the response.</param>
    /// <param name="path">The absolute path to the file.</param>
    /// <param name="bufferSize">The buffer size for the FileStream. Defaults to 81920 bytes.</param>
    /// <param name="cancellationToken">Cancellation token for the operation.</param>
    /// <returns>A task that represents the asynchronous write operation.</returns>
    /// <exception cref="FileNotFoundException">Thrown when the file does not exist.</exception>
    /// <exception cref="IOException">Thrown when an I/O error occurs.</exception>
    public static async Task WriteFileFromPathAsync(
        HttpContext context,
        string path,
        int bufferSize = DefaultBufferSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrEmpty(path);

        var fileInfo = new FileInfo(path);
        if (!fileInfo.Exists)
        {
            throw new FileNotFoundException($"File not found: {path}", path);
        }

        context.Response.ContentLength = fileInfo.Length;

        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        await stream.CopyToAsync(context.Response.Body, bufferSize, cancellationToken);
    }

    /// <summary>
    /// Checks if a file exists using the file provider's IFileInfo (non-blocking metadata check).
    /// This avoids a blocking File.Exists call on the request path.
    /// </summary>
    /// <param name="fileProvider">The file provider to use for checking file existence.</param>
    /// <param name="subPath">The sub-path of the file within the file provider.</param>
    /// <returns>True if the file exists; otherwise, false.</returns>
    public static bool FileExists(IFileProvider fileProvider, string subPath)
    {
        ArgumentNullException.ThrowIfNull(fileProvider);
        ArgumentException.ThrowIfNullOrEmpty(subPath);

        var fileInfo = fileProvider.GetFileInfo(subPath);
        return fileInfo.Exists;
    }

    /// <summary>
    /// Gets file information using the file provider's IFileInfo (non-blocking metadata check).
    /// This avoids a blocking File.Exists call on the request path.
    /// </summary>
    /// <param name="fileProvider">The file provider to use for retrieving file information.</param>
    /// <param name="subPath">The sub-path of the file within the file provider.</param>
    /// <returns>The IFileInfo for the file, or a NotFoundFileInfo if the file does not exist.</returns>
    public static IFileInfo GetFileInfo(IFileProvider fileProvider, string subPath)
    {
        ArgumentNullException.ThrowIfNull(fileProvider);
        ArgumentException.ThrowIfNullOrEmpty(subPath);

        return fileProvider.GetFileInfo(subPath);
    }

    /// <summary>
    /// Copies a stream to the HTTP response body asynchronously with a configurable buffer size.
    /// </summary>
    /// <param name="source">The source stream to copy from.</param>
    /// <param name="response">The HTTP response to write to.</param>
    /// <param name="bufferSize">The buffer size for the copy operation. Defaults to 81920 bytes.</param>
    /// <param name="cancellationToken">Cancellation token for the operation.</param>
    /// <returns>A task that represents the asynchronous copy operation.</returns>
    public static async Task CopyToResponseAsync(
        Stream source,
        HttpResponse response,
        int bufferSize = DefaultBufferSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(response);

        await source.CopyToAsync(response.Body, bufferSize, cancellationToken);
    }
}