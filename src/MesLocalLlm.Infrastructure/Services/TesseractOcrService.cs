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
public class TesseractOcrService : IOcrService
{
    private const string Languages = "tur+eng";
    private const int Dpi = 250;
    // Page images are large, and a person is waiting for the upload to finish.
    private const int MaxPages = 20;

    private readonly string? _dataPath;
    private readonly ILogger<TesseractOcrService> _logger;
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private volatile bool _available;

    public TesseractOcrService(IConfiguration configuration, ILogger<TesseractOcrService> logger)
    {
        _logger = logger;
        // "contentRoot" is set by the web host: the project folder under dotnet run.
        _dataPath = FindDataPath(configuration["Ocr:TessdataPath"], configuration["contentRoot"] ?? AppContext.BaseDirectory);
        var enabled = !bool.TryParse(configuration["Ocr:Enabled"], out var flag) || flag;
        _available = _dataPath is not null && enabled;
        if (!_available)
        {
            _logger.LogInformation("OCR is off: no tur and eng language files were found. Run scripts/get-tessdata.ps1.");
        }
    }

    /// <summary>For tests, which replace the native parts.</summary>
    protected TesseractOcrService(string dataPath, ILogger<TesseractOcrService> logger)
    {
        _logger = logger;
        _dataPath = dataPath;
        _available = true;
    }

    public bool IsAvailable => _available;

    public async Task<IReadOnlyDictionary<int, string>> RecognizeAsync(
        byte[] pdf, IReadOnlyList<int> pageNumbers, CancellationToken cancellationToken)
    {
        var results = new Dictionary<int, string>();
        if (!_available)
        {
            return results;
        }

        // The engine is not shared between threads, so uploads take turns.
        await _oneAtATime.WaitAsync(cancellationToken);
        try
        {
            await Task.Run(() =>
            {
                using var engine = OpenEngine(_dataPath!);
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
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The engine could not start, or a native library (Tesseract, Leptonica, PDFium, Skia) is
            // missing or built for another processor. That will not get better until a restart, so stop
            // trying instead of failing every page of every upload. Pages read so far are kept.
            _logger.LogWarning(ex, "OCR cannot run and is switched off until the next restart.");
            _available = false;
        }
        finally
        {
            _oneAtATime.Release();
        }

        return results;
    }

    /// <summary>Starts the Tesseract engine. Replaced in tests.</summary>
    protected virtual IDisposable OpenEngine(string dataPath) => new TesseractEngine(dataPath, Languages, EngineMode.Default);

    /// <summary>Draws one page (numbered from 1) and reads its text. Replaced in tests.</summary>
    protected virtual string ReadPage(IDisposable engine, byte[] pdf, int page)
    {
#pragma warning disable CA1416 // PDFium and Skia run on every system this app targets
        using var bitmap = Conversion.ToImage(pdf, page - 1, options: new RenderOptions(Dpi: Dpi));
#pragma warning restore CA1416
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        using var pix = Pix.LoadFromMemory(encoded.ToArray());
        using var recognized = ((TesseractEngine)engine).Process(pix);
        return recognized.GetText();
    }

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
