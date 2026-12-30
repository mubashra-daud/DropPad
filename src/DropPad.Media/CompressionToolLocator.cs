using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace DropPad.Media;

public sealed record CompressionToolManifest(Dictionary<string, string> Sha256ByFileName);

/// <summary>
/// Locates optional bundled lossless helper binaries (oxipng.exe, jpegtran.exe, qpdf.exe)
/// and verifies their SHA-256 checksums against manifest.json when present before execution.
/// </summary>
public sealed class CompressionToolLocator
{
    public string ToolsDirectory { get; }

    public CompressionToolLocator(string? toolsDirectory = null)
    {
        ToolsDirectory = toolsDirectory ?? Path.Combine(AppContext.BaseDirectory, "Tools", "CompressionTools");
    }

    public string? TryResolveVerifiedTool(string executableFileName)
    {
        if (!Directory.Exists(ToolsDirectory))
        {
            return null;
        }

        string candidate = Path.Combine(ToolsDirectory, executableFileName);
        if (!File.Exists(candidate))
        {
            return null;
        }

        string manifestPath = Path.Combine(ToolsDirectory, "manifest.json");
        // Fail closed: never execute an external helper binary unless manifest.json exists and its SHA-256 matches.
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        try
        {
            var manifest = JsonSerializer.Deserialize<CompressionToolManifest>(File.ReadAllText(manifestPath));
            if (manifest?.Sha256ByFileName is null
                || !manifest.Sha256ByFileName.TryGetValue(executableFileName, out var expectedHash)
                || string.IsNullOrWhiteSpace(expectedHash))
            {
                return null;
            }

            string actualHash = ComputeSha256Hex(candidate);
            if (!actualHash.Equals(expectedHash.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }
        catch
        {
            return null;
        }

        return candidate;
    }

    public static string ComputeSha256Hex(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static async Task<(bool Succeeded, string StdErr)> RunExternalToolAsync(
        string exePath,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };

        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = Process.Start(psi);
        if (process is null)
        {
            return (false, "Failed to start compression helper.");
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linkedCts.CancelAfter(timeout);

        try
        {
            var stderrTask = process.StandardError.ReadToEndAsync(linkedCts.Token);
            var stdoutTask = process.StandardOutput.ReadToEndAsync(linkedCts.Token);
            await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
            string stderr = await stderrTask.ConfigureAwait(false);
            _ = await stdoutTask.ConfigureAwait(false);
            return (process.ExitCode == 0, stderr.Trim());
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
            }

            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            return (false, "Timed out before completing lossless optimization.");
        }
    }
}
