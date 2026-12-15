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
/// </summary>
public sealed class TesseractOcrService : IOcrService
{
    private const string Languages = "tur+eng";
    private const int Dpi = 250;
    // Page images are large, and a person is waiting for the upload to finish.
    private const int MaxPages = 20;

    private readonly string? _dataPath;
    private readonly ILogger<TesseractOcrService> _logger;
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);

    public TesseractOcrService(IConfiguration configuration, ILogger<TesseractOcrService> logger)
    {
        _logger = logger;
        // "contentRoot" is set by the web host: the project folder under dotnet run.
        _dataPath = FindDataPath(configuration["Ocr:TessdataPath"], configuration["contentRoot"] ?? AppContext.BaseDirectory);
        var enabled = !bool.TryParse(configuration["Ocr:Enabled"], out var flag) || flag;
        IsAvailable = _dataPath is not null && enabled;
        if (!IsAvailable)
        {
            _logger.LogInformation("OCR is off: no tur and eng language files were found. Run scripts/get-tessdata.ps1.");
        }
    }

    public bool IsAvailable { get; private set; }

    public async Task<IReadOnlyDictionary<int, string>> RecognizeAsync(
        byte[] pdf, IReadOnlyList<int> pageNumbers, CancellationToken cancellationToken)
    {
        var results = new Dictionary<int, string>();
        if (!IsAvailable)
        {
            return results;
        }

        // The engine is not shared between threads, so uploads take turns.
        await _oneAtATime.WaitAsync(cancellationToken);
        try
        {
            await Task.Run(() =>
            {
                using var engine = new TesseractEngine(_dataPath!, Languages, EngineMode.Default);
                foreach (var page in pageNumbers.Take(MaxPages))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        #pragma warning disable CA1416 // PDFium and Skia run on every system this app targets
                        using var bitmap = Conversion.ToImage(pdf, page - 1, options: new RenderOptions(Dpi: Dpi));
                        #pragma warning restore CA1416
                        using var image = SKImage.FromBitmap(bitmap);
                        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
                        using var pix = Pix.LoadFromMemory(encoded.ToArray());
                        using var recognized = engine.Process(pix);
                        var text = recognized.GetText().Trim();
                        if (text.Length > 0)
                        {
                            results[page] = text;
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogWarning(ex, "OCR failed on page {Page}.", page);
                    }
                }
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is DllNotFoundException or TypeInitializationException or TesseractException)
        {
            // Missing native libraries or damaged language files: stop trying until the next restart.
            _logger.LogWarning(ex, "OCR cannot start and is switched off.");
            IsAvailable = false;
        }
        finally
        {
            _oneAtATime.Release();
        }

        return results;
    }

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
