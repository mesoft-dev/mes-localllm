using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using MesLocalLlm.Core.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using PDFtoImage;
using SkiaSharp;
using Tesseract;

namespace MesLocalLlm.Infrastructure.Services;

/// <summary>
/// Draws each scanned page with PDFium and reads it with Tesseract. It needs the language files
/// (see scripts/get-tessdata.ps1); without them the service reports itself unavailable instead of failing.
/// It never throws to the caller except for cancellation: OCR is an extra, and an upload must not fail over it.
/// </summary>
public class TesseractOcrService : IOcrService, IDisposable
{
    private const string Languages = "tur+eng";
    private const int Dpi = 250;
    // Page images are large, and a person is waiting for the upload to finish.
    private const int MaxPages = 20;
    private const int MaxEnginePoolSize = 8;

    private readonly string? _dataPath;
    private readonly ILogger<TesseractOcrService> _logger;
    private readonly int _enginePoolSize;
    private readonly SemaphoreSlim _poolSlots;
    private readonly ConcurrentBag<IDisposable> _idleEngines = new();
    private volatile bool _available;
    private int _disposed;

    public TesseractOcrService(IConfiguration configuration, ILogger<TesseractOcrService> logger)
    {
        _logger = logger;
        // "contentRoot" is set by the web host: the project folder under dotnet run.
        _dataPath = FindDataPath(configuration["Ocr:TessdataPath"], configuration["contentRoot"] ?? AppContext.BaseDirectory);
        var enabled = !bool.TryParse(configuration["Ocr:Enabled"], out var flag) || flag;
        _enginePoolSize = ResolvePoolSize(configuration["Ocr:EnginePoolSize"] ?? configuration["Ocr:MaxConcurrency"]);
        _poolSlots = new SemaphoreSlim(_enginePoolSize, _enginePoolSize);
        _available = _dataPath is not null && enabled;
        if (!_available)
        {
            _logger.LogInformation("OCR is off: no tur and eng language files were found. Run scripts/get-tessdata.ps1.");
        }
    }

    /// <summary>For tests, which replace the native parts.</summary>
    protected TesseractOcrService(string dataPath, ILogger<TesseractOcrService> logger)
        : this(dataPath, logger, DefaultPoolSize())
    {
    }

    /// <summary>For tests that exercise specific engine pool sizes.</summary>
    protected TesseractOcrService(string dataPath, ILogger<TesseractOcrService> logger, int enginePoolSize)
    {
        _logger = logger;
        _dataPath = dataPath;
        _enginePoolSize = Math.Clamp(enginePoolSize, 1, MaxEnginePoolSize);
        _poolSlots = new SemaphoreSlim(_enginePoolSize, _enginePoolSize);
        _available = true;
    }

    public bool IsAvailable => _available;

    internal int EnginePoolSize => _enginePoolSize;

    public async Task<IReadOnlyDictionary<int, string>> RecognizeAsync(
        byte[] pdf, IReadOnlyList<int> pageNumbers, CancellationToken cancellationToken)
    {
        var results = new Dictionary<int, string>();
        if (!_available || Volatile.Read(ref _disposed) != 0 || pageNumbers.Count == 0)
        {
            return results;
        }

        // Each TesseractEngine is single-threaded; borrow an exclusive slot from the bounded pool.
        await _poolSlots.WaitAsync(cancellationToken);
        try
        {
            if (!_available || Volatile.Read(ref _disposed) != 0)
            {
                return results;
            }

            await Task.Run(() =>
            {
                IDisposable? engine = null;
                var engineHealthy = true;
                try
                {
                    if (!_idleEngines.TryTake(out engine))
                    {
                        engine = OpenEngine(_dataPath!);
                    }

                    foreach (var page in pageNumbers.Take(MaxPages))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try
                        {
                            var text = ReadPage(engine, pdf, page).Trim();
                            if (text.Length > 0)
                            {
                                results[page] = text;
                            }
                        }
                        catch (Exception ex) when (!IsMissingNativeCode(ex) && ex is not OperationCanceledException)
                        {
                            // One damaged page: skip it and read the rest.
                            _logger.LogWarning(ex, "OCR failed on page {Page}.", page);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception)
                {
                    engineHealthy = false;
                    throw;
                }
                finally
                {
                    if (engine is not null)
                    {
                        if (engineHealthy && _available && Volatile.Read(ref _disposed) == 0)
                        {
                            _idleEngines.Add(engine);
                            if (Volatile.Read(ref _disposed) != 0 || !_available)
                            {
                                DrainIdleEngines();
                            }
                        }
                        else
                        {
                            SafeDispose(engine);
                        }
                    }
                }
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The engine could not start, or a native library (Tesseract, Leptonica, PDFium, Skia) is
            // missing or built for another processor. That will not get better until a restart, so stop
            // trying instead of failing every page of every upload. Pages read so far are kept.
            _logger.LogWarning(ex, "OCR cannot run and is switched off until the next restart.");
            _available = false;
            DrainIdleEngines();
        }
        finally
        {
            try
            {
                _poolSlots.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        return results;
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (disposing)
        {
            _available = false;
            DrainIdleEngines();
            _poolSlots.Dispose();
        }
    }

    /// <summary>Starts the Tesseract engine. Replaced in tests.</summary>
    protected virtual IDisposable OpenEngine(string dataPath) => new TesseractEngine(dataPath, Languages, EngineMode.Default);

    /// <summary>Draws one page (numbered from 1) and reads its text. Replaced in tests.</summary>
    protected virtual string ReadPage(IDisposable engine, byte[] pdf, int page)
    {
#pragma warning disable CA1416 // PDFium and Skia run on every system this app targets
        using var bitmap = Conversion.ToImage(pdf, page - 1, options: new RenderOptions(Dpi: Dpi));
#pragma warning restore CA1416
        using var pix = CreatePixFromBitmap(bitmap, Dpi);
        using var recognized = ((TesseractEngine)engine).Process(pix);
        return recognized.GetText();
    }

    /// <summary>
    /// Transfers rendered SKBitmap pixels directly into a 32-bit RGBA Leptonica Pix
    /// without intermediate PNG compression or decompression.
    /// </summary>
    internal static Pix CreatePixFromBitmap(SKBitmap bitmap, int dpi = Dpi)
    {
        var source = bitmap;
        SKBitmap? converted = null;
        if (bitmap.ColorType is not (SKColorType.Bgra8888 or SKColorType.Rgba8888))
        {
            converted = bitmap.Copy(SKColorType.Rgba8888)
                ?? throw new InvalidOperationException($"Could not convert bitmap from {bitmap.ColorType} to Rgba8888.");
            source = converted;
        }

        try
        {
            var width = source.Width;
            var height = source.Height;
            var pix = Pix.Create(width, height, 32);
            try
            {
                pix.XRes = dpi;
                pix.YRes = dpi;

                var pixData = pix.GetData();
                var pixels = source.GetPixelSpan();
                var srcRowBytes = source.RowBytes;
                var destRowBytes = pixData.WordsPerLine * sizeof(int);
                var rowBuffer = ArrayPool<int>.Shared.Rent(width);
                try
                {
                    var colorType = source.ColorType;
                    for (var y = 0; y < height; y++)
                    {
                        var srcRow = pixels.Slice(y * srcRowBytes, width * 4);
                        PackRowToLeptonicaRgba(srcRow, colorType, rowBuffer.AsSpan(0, width));
                        Marshal.Copy(rowBuffer, 0, IntPtr.Add(pixData.Data, y * destRowBytes), width);
                    }
                }
                finally
                {
                    ArrayPool<int>.Shared.Return(rowBuffer);
                }

                return pix;
            }
            catch
            {
                pix.Dispose();
                throw;
            }
        }
        finally
        {
            converted?.Dispose();
        }
    }

    internal static void PackRowToLeptonicaRgba(ReadOnlySpan<byte> sourceRow, SKColorType colorType, Span<int> destWords)
    {
        var width = destWords.Length;
        if (colorType == SKColorType.Bgra8888)
        {
            for (var x = 0; x < width; x++)
            {
                var offset = x * 4;
                uint r = sourceRow[offset + 2];
                uint g = sourceRow[offset + 1];
                uint b = sourceRow[offset];
                uint a = sourceRow[offset + 3];
                destWords[x] = unchecked((int)((r << 24) | (g << 16) | (b << 8) | a));
            }
        }
        else if (colorType == SKColorType.Rgba8888)
        {
            for (var x = 0; x < width; x++)
            {
                var offset = x * 4;
                uint r = sourceRow[offset];
                uint g = sourceRow[offset + 1];
                uint b = sourceRow[offset + 2];
                uint a = sourceRow[offset + 3];
                destWords[x] = unchecked((int)((r << 24) | (g << 16) | (b << 8) | a));
            }
        }
        else
        {
            throw new NotSupportedException($"Unsupported bitmap color type: {colorType}");
        }
    }

    private void DrainIdleEngines()
    {
        while (_idleEngines.TryTake(out var engine))
        {
            SafeDispose(engine);
        }
    }

    private static void SafeDispose(IDisposable disposable)
    {
        try
        {
            disposable.Dispose();
        }
        catch
        {
        }
    }

    private static int DefaultPoolSize() => Math.Clamp(Environment.ProcessorCount, 1, 4);

    internal static int ResolvePoolSize(string? configured) =>
        int.TryParse(configured, out var parsed) && parsed > 0
            ? Math.Clamp(parsed, 1, MaxEnginePoolSize)
            : DefaultPoolSize();

    /// <summary>A native library that cannot be loaded fails the same way on every page.</summary>
    private static bool IsMissingNativeCode(Exception ex) =>
        ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or TypeInitializationException
        || (ex.InnerException is not null && IsMissingNativeCode(ex.InnerException));

    private static string? FindDataPath(string? configured, string contentRoot)
    {
        var candidates = new List<string?> { configured, Environment.GetEnvironmentVariable("TESSDATA_PREFIX") };
        // dotnet run starts in the project folder; the files live at the repository root.
        for (var dir = new DirectoryInfo(contentRoot); dir is not null; dir = dir.Parent)
        {
            candidates.Add(Path.Combine(dir.FullName, "tessdata"));
        }

        return candidates
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .FirstOrDefault(p => File.Exists(Path.Combine(p!, "tur.traineddata")) && File.Exists(Path.Combine(p!, "eng.traineddata")));
    }
}
