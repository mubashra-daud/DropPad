using System.Security.Cryptography;
using DropPad.Core.Services;

namespace DropPad.Media;

public enum BackgroundModelTier
{
    Fast,
    Quality
}

public sealed record BackgroundModelSpec(
    BackgroundModelTier Tier,
    string Id,
    string DisplayName,
    string Description,
    string FileName,
    string DownloadUrl,
    long ExpectedBytes,
    string ExpectedSha256,
    int InputSize,
    float[] Mean,
    float[] Std,
    bool ApplySigmoidToOutput);

/// <summary>
/// Manages explicit, user-initiated downloads of pinned, SHA-256-verified ONNX background removal models.
/// Models are never bundled with the application and never downloaded automatically during processing.
/// </summary>
public sealed class BackgroundModelStore
{
    public static readonly BackgroundModelSpec FastSpec = new(
        Tier: BackgroundModelTier.Fast,
        Id: "rmbg-1.4-quantized",
        DisplayName: "Fast (RMBG-1.4 • Non-Commercial)",
        Description: "Lightweight ~42 MB local model for quick everyday cutouts (bria-rmbg-1.4 non-commercial license).",
        FileName: "rmbg-1.4-quantized.onnx",
        DownloadUrl: "https://huggingface.co/briaai/RMBG-1.4/resolve/main/onnx/model_quantized.onnx",
        ExpectedBytes: 44_403_226L,
        ExpectedSha256: "a6648479275dfd0ede0f3a8abc20aa5c437b394681b05e5af6d268250aaf40f3",
        InputSize: 1024,
        Mean: [0.5f, 0.5f, 0.5f],
        Std: [1.0f, 1.0f, 1.0f],
        ApplySigmoidToOutput: false);

    public static readonly BackgroundModelSpec QualitySpec = new(
        Tier: BackgroundModelTier.Quality,
        Id: "birefnet-fp16",
        DisplayName: "Quality (BiRefNet FP16 • MIT)",
        Description: "High-accuracy ~467 MB local 1024×1024 segmentation model for fine edges & hair (MIT license).",
        FileName: "birefnet-fp16.onnx",
        DownloadUrl: "https://huggingface.co/onnx-community/BiRefNet-ONNX/resolve/main/onnx/model_fp16.onnx",
        ExpectedBytes: 489_666_272L,
        ExpectedSha256: "3654c741eb80bd926ada8fed1713b506ccf8d30eb1f6487e87eb9f234f33df09",
        InputSize: 1024,
        Mean: [0.485f, 0.456f, 0.406f],
        Std: [0.229f, 0.224f, 0.225f],
        ApplySigmoidToOutput: true);

    private static readonly HttpClient SharedHttp = new()
    {
        Timeout = TimeSpan.FromMinutes(30)
    };

    public string ModelsDirectory { get; }

    public BackgroundModelStore(string? modelsDirectory = null)
    {
        ModelsDirectory = modelsDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DropPad",
            "Models");
    }

    public static BackgroundModelSpec GetSpec(BackgroundModelTier tier) =>
        tier == BackgroundModelTier.Quality ? QualitySpec : FastSpec;

    public string GetModelPath(BackgroundModelTier tier) =>
        Path.Combine(ModelsDirectory, GetSpec(tier).FileName);

    public bool IsInstalled(BackgroundModelTier tier)
    {
        var spec = GetSpec(tier);
        var path = GetModelPath(tier);
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            return new FileInfo(path).Length == spec.ExpectedBytes;
        }
        catch
        {
            return false;
        }
    }

    public bool VerifyInstalledChecksum(BackgroundModelTier tier)
    {
        var spec = GetSpec(tier);
        var path = GetModelPath(tier);
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            if (new FileInfo(path).Length != spec.ExpectedBytes)
            {
                return false;
            }

            string actual = CompressionToolLocator.ComputeSha256Hex(path);
            return actual.Equals(spec.ExpectedSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public async Task<OperationOutcome> DownloadModelAsync(
        BackgroundModelTier tier,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var spec = GetSpec(tier);
        Directory.CreateDirectory(ModelsDirectory);

        string targetPath = GetModelPath(tier);
        string tempPath = targetPath + $".{Guid.NewGuid():N}.part";

        try
        {
            progress?.Report(new OperationProgress(
                $"Downloading {spec.DisplayName}",
                "Connecting to Hugging Face…",
                null));

            using var request = new HttpRequestMessage(HttpMethod.Get, spec.DownloadUrl);
            request.Headers.UserAgent.ParseAdd("DropPad-Windows/1.0");

            using var response = await SharedHttp.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);

            response.EnsureSuccessStatusCode();

            long totalBytes = response.Content.Headers.ContentLength ?? spec.ExpectedBytes;
            long downloaded = 0;

            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var remoteStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var localStream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, useAsync: true))
            {
                var buffer = new byte[128 * 1024];
                long lastReportTick = 0;
                int bytesRead;

                while ((bytesRead = await remoteStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await localStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                    hasher.AppendData(buffer, 0, bytesRead);
                    downloaded += bytesRead;

                    long now = Environment.TickCount64;
                    if (now - lastReportTick >= 150)
                    {
                        lastReportTick = now;
                        double frac = totalBytes > 0 ? Math.Clamp((double)downloaded / totalBytes, 0, 1) : 0;
                        progress?.Report(new OperationProgress(
                            $"Downloading {spec.DisplayName}",
                            $"{ByteSizeFormatter.Format(downloaded)} / {ByteSizeFormatter.Format(totalBytes)}",
                            frac));
                    }
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            progress?.Report(new OperationProgress($"Verifying {spec.DisplayName}", "Checking SHA-256…", 1.0));

            if (downloaded != spec.ExpectedBytes)
            {
                TryDeleteFile(tempPath);
                return new OperationOutcome(
                    false,
                    false,
                    $"Download rejected: expected {ByteSizeFormatter.Format(spec.ExpectedBytes)}, received {ByteSizeFormatter.Format(downloaded)}.");
            }

            string actualSha256 = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
            if (!actualSha256.Equals(spec.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                TryDeleteFile(tempPath);
                return new OperationOutcome(false, false, "Download rejected: SHA-256 checksum mismatch.");
            }

            File.Move(tempPath, targetPath, overwrite: true);
            CleanupAbandonedPartFiles();

            return new OperationOutcome(true, false, $"Installed {spec.DisplayName} ({ByteSizeFormatter.Format(downloaded)})");
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(tempPath);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteFile(tempPath);
            return new OperationOutcome(false, false, $"Model download failed: {ex.Message}");
        }
    }

    public bool RemoveModel(BackgroundModelTier tier)
    {
        bool removed = false;
        string path = GetModelPath(tier);
        if (File.Exists(path))
        {
            TryDeleteFile(path);
            removed = !File.Exists(path);
        }

        CleanupAbandonedPartFiles();
        return removed;
    }

    public void CleanupAbandonedPartFiles()
    {
        if (!Directory.Exists(ModelsDirectory))
        {
            return;
        }

        foreach (var part in Directory.EnumerateFiles(ModelsDirectory, "*.part"))
        {
            TryDeleteFile(part);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }
}
