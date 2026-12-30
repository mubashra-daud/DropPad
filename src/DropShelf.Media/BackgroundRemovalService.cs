using DropShelf.Core.Services;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace DropShelf.Media;

/// <summary>
/// Local ONNX background removal engine accelerated via DirectML (NVIDIA/AMD/Intel GPU) with automatic CPU fallback.
/// Never auto-downloads models; always preserves original image resolution when applying predicted soft alpha masks.
/// </summary>
public sealed class BackgroundRemovalService : IDisposable
{
    private readonly StagingManager _staging;
    private readonly BackgroundModelStore _modelStore;
    private readonly object _sessionGate = new();

    private InferenceSession? _cachedSession;
    private BackgroundModelTier? _cachedTier;
    private string _activeProviderLabel = "CPU";

    public BackgroundRemovalService(StagingManager staging, BackgroundModelStore modelStore)
    {
        _staging = staging;
        _modelStore = modelStore;
    }

    public string ActiveProviderLabel => _activeProviderLabel;

    public async Task<OperationOutcome> RemoveBackgroundAsync(
        IReadOnlyList<string> inputPaths,
        BackgroundModelTier tier,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var spec = BackgroundModelStore.GetSpec(tier);
        if (!_modelStore.IsInstalled(tier))
        {
            return new OperationOutcome(
                false,
                false,
                $"{spec.DisplayName} is not installed. Click Download Model first.");
        }

        var valid = inputPaths
            .Where(ImageProcessingService.IsSupportedImageFile)
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (valid.Count == 0)
        {
            return new OperationOutcome(false, false, "No supported images selected for background removal.");
        }

        string jobDir = _staging.CreateJobDirectory("bg-remove");
        var generated = new List<string>();
        var warnings = new List<string>();

        try
        {
            await Task.Run(() =>
            {
                progress?.Report(new OperationProgress(
                    "Removing Background",
                    $"Loading {spec.DisplayName}…",
                    null));

                var session = GetOrCreateSession(tier);

                for (int i = 0; i < valid.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string srcPath = valid[i];
                    string name = Path.GetFileName(srcPath);

                    progress?.Report(new OperationProgress(
                        $"Removing Background ({_activeProviderLabel})",
                        $"{name} ({i + 1}/{valid.Count})",
                        (double)i / valid.Count));

                    var dims = ImageProcessingService.TryIdentifyDimensions(srcPath);
                    if (dims is null)
                    {
                        warnings.Add(ImageProcessingService.FormatDecodeError(srcPath));
                        continue;
                    }

                    if ((long)dims.Value.Width * dims.Value.Height > ImageProcessingService.MaxDecodedPixels)
                    {
                        warnings.Add($"{name}: exceeds 100 MP safety limit ({dims.Value.Width}x{dims.Value.Height})");
                        continue;
                    }

                    using var original = ImageProcessingService.TryLoadRgba32(srcPath);
                    if (original is null)
                    {
                        warnings.Add(ImageProcessingService.FormatDecodeError(srcPath));
                        continue;
                    }

                    original.Mutate(ctx => ctx.AutoOrient());

                    var (mask, maskW, maskH) = RunInference(session, original, spec);
                    cancellationToken.ThrowIfCancellationRequested();

                    ApplySoftMaskToImage(original, mask, maskW, maskH);

                    // Strip identifying EXIF/GPS metadata while preserving ICC profile.
                    original.Metadata.ExifProfile = null;
                    original.Metadata.XmpProfile = null;
                    original.Metadata.IptcProfile = null;

                    string stem = Path.GetFileNameWithoutExtension(srcPath);
                    string outPath = FileRoutingService.ResolveUniqueTargetPath(jobDir, $"{stem}-cutout.png", isDirectory: false);
                    original.Save(outPath, new PngEncoder { CompressionLevel = PngCompressionLevel.BestCompression });
                    generated.Add(outPath);
                }
            }, cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new OperationProgress("Removing Background", "Done", 1.0));

            if (generated.Count == 0)
            {
                TryDeleteDirectory(jobDir);
                string detail = warnings.Count > 0 ? warnings[0] : "No valid images could be processed.";
                return new OperationOutcome(false, false, detail);
            }

            return new OperationOutcome(
                Succeeded: true,
                WasCanceled: false,
                Summary: $"Removed background on {generated.Count} image{(generated.Count == 1 ? "" : "s")} ({_activeProviderLabel})",
                GeneratedStagedPaths: generated);
        }
        catch (OperationCanceledException)
        {
            TryDeleteDirectory(jobDir);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteDirectory(jobDir);
            return new OperationOutcome(false, false, $"Background removal failed: {ex.Message}");
        }
    }

    public void UnloadSessionIfMatching(BackgroundModelTier tier)
    {
        lock (_sessionGate)
        {
            if (_cachedTier == tier)
            {
                _cachedSession?.Dispose();
                _cachedSession = null;
                _cachedTier = null;
            }
        }
    }

    /// <summary>
    /// Resizes a predicted [0..1] soft alpha mask back to the full original image dimensions
    /// and composites it cleanly into the image's alpha channel.
    /// </summary>
    public static void ApplySoftMaskToImage(Image<Rgba32> original, float[] normalizedMask, int maskWidth, int maskHeight)
    {
        using var maskImg = new Image<L8>(maskWidth, maskHeight);
        maskImg.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < maskHeight; y++)
            {
                var row = accessor.GetRowSpan(y);
                int offset = y * maskWidth;
                for (int x = 0; x < maskWidth; x++)
                {
                    float v = Math.Clamp(normalizedMask[offset + x], 0f, 1f);
                    row[x] = new L8((byte)Math.Round(v * 255f));
                }
            }
        });

        if (maskWidth != original.Width || maskHeight != original.Height)
        {
            maskImg.Mutate(ctx => ctx.Resize(original.Width, original.Height, KnownResamplers.Lanczos3));
        }

        original.ProcessPixelRows(maskImg, (imgAcc, maskAcc) =>
        {
            for (int y = 0; y < imgAcc.Height; y++)
            {
                var imgRow = imgAcc.GetRowSpan(y);
                var maskRow = maskAcc.GetRowSpan(y);
                for (int x = 0; x < imgRow.Length; x++)
                {
                    var px = imgRow[x];
                    byte alpha = (byte)((px.A * maskRow[x].PackedValue) / 255);
                    imgRow[x] = new Rgba32(px.R, px.G, px.B, alpha);
                }
            }
        });
    }

    private InferenceSession GetOrCreateSession(BackgroundModelTier tier)
    {
        lock (_sessionGate)
        {
            if (_cachedSession is not null && _cachedTier == tier)
            {
                return _cachedSession;
            }

            _cachedSession?.Dispose();
            _cachedSession = null;
            _cachedTier = null;

            string modelPath = _modelStore.GetModelPath(tier);

            // Attempt DirectML GPU execution first; fall back cleanly to CPU if GPU EP fails.
            try
            {
                var dmlOptions = new SessionOptions
                {
                    GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                    EnableMemoryPattern = false,
                    ExecutionMode = ExecutionMode.ORT_SEQUENTIAL
                };
                dmlOptions.AppendExecutionProvider_DML(0);
                _cachedSession = new InferenceSession(modelPath, dmlOptions);
                _cachedTier = tier;
                _activeProviderLabel = "DirectML GPU";
                return _cachedSession;
            }
            catch
            {
                var cpuOptions = new SessionOptions
                {
                    GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
                };
                _cachedSession = new InferenceSession(modelPath, cpuOptions);
                _cachedTier = tier;
                _activeProviderLabel = "CPU";
                return _cachedSession;
            }
        }
    }

    private static (float[] Mask, int Width, int Height) RunInference(
        InferenceSession session,
        Image<Rgba32> original,
        BackgroundModelSpec spec)
    {
        int size = spec.InputSize;
        using var resized = original.Clone(ctx => ctx.Resize(size, size, KnownResamplers.Lanczos3));

        var inputMeta = session.InputMetadata.First();
        string inputName = inputMeta.Key;
        bool expectsFloat16 = inputMeta.Value.ElementDataType == TensorElementType.Float16;

        NamedOnnxValue inputValue = expectsFloat16
            ? BuildFloat16Input(inputName, resized, spec)
            : BuildFloat32Input(inputName, resized, spec);

        using var results = session.Run([inputValue]);
        var output = results.Last();

        float[] raw;
        int outH = size;
        int outW = size;

        if (output.Value is Tensor<Float16> fp16Tensor)
        {
            var dims = fp16Tensor.Dimensions;
            if (dims.Length >= 2)
            {
                outH = dims[^2];
                outW = dims[^1];
            }

            raw = new float[outW * outH];
            int i = 0;
            foreach (var v in fp16Tensor)
            {
                if (i >= raw.Length) break;
                raw[i++] = (float)v;
            }
        }
        else
        {
            var fp32Tensor = output.AsTensor<float>();
            var dims = fp32Tensor.Dimensions;
            if (dims.Length >= 2)
            {
                outH = dims[^2];
                outW = dims[^1];
            }

            raw = new float[outW * outH];
            int i = 0;
            foreach (var v in fp32Tensor)
            {
                if (i >= raw.Length) break;
                raw[i++] = v;
            }
        }

        if (spec.ApplySigmoidToOutput)
        {
            for (int i = 0; i < raw.Length; i++)
            {
                raw[i] = 1f / (1f + MathF.Exp(-raw[i]));
            }
        }
        else
        {
            float min = float.MaxValue;
            float max = float.MinValue;
            for (int i = 0; i < raw.Length; i++)
            {
                if (raw[i] < min) min = raw[i];
                if (raw[i] > max) max = raw[i];
            }

            float range = max - min;
            if (range > 1e-6f)
            {
                for (int i = 0; i < raw.Length; i++)
                {
                    raw[i] = (raw[i] - min) / range;
                }
            }
        }

        return (raw, outW, outH);
    }

    private static NamedOnnxValue BuildFloat32Input(string name, Image<Rgba32> img, BackgroundModelSpec spec)
    {
        int size = spec.InputSize;
        var data = new float[3 * size * size];
        int channelStride = size * size;

        img.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < size; y++)
            {
                var row = accessor.GetRowSpan(y);
                int rowOffset = y * size;
                for (int x = 0; x < size; x++)
                {
                    var px = row[x];
                    int idx = rowOffset + x;
                    data[idx] = (px.R / 255f - spec.Mean[0]) / spec.Std[0];
                    data[channelStride + idx] = (px.G / 255f - spec.Mean[1]) / spec.Std[1];
                    data[2 * channelStride + idx] = (px.B / 255f - spec.Mean[2]) / spec.Std[2];
                }
            }
        });

        var tensor = new DenseTensor<float>(data, [1, 3, size, size]);
        return NamedOnnxValue.CreateFromTensor(name, tensor);
    }

    private static NamedOnnxValue BuildFloat16Input(string name, Image<Rgba32> img, BackgroundModelSpec spec)
    {
        int size = spec.InputSize;
        var data = new Float16[3 * size * size];
        int channelStride = size * size;

        img.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < size; y++)
            {
                var row = accessor.GetRowSpan(y);
                int rowOffset = y * size;
                for (int x = 0; x < size; x++)
                {
                    var px = row[x];
                    int idx = rowOffset + x;
                    data[idx] = (Float16)((px.R / 255f - spec.Mean[0]) / spec.Std[0]);
                    data[channelStride + idx] = (Float16)((px.G / 255f - spec.Mean[1]) / spec.Std[1]);
                    data[2 * channelStride + idx] = (Float16)((px.B / 255f - spec.Mean[2]) / spec.Std[2]);
                }
            }
        });

        var tensor = new DenseTensor<Float16>(data, [1, 3, size, size]);
        return NamedOnnxValue.CreateFromTensor(name, tensor);
    }

    private static void TryDeleteDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        lock (_sessionGate)
        {
            _cachedSession?.Dispose();
            _cachedSession = null;
            _cachedTier = null;
        }
    }
}
