using MesLocalLlm.Infrastructure.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace MesLocalLlm.Tests;

/// <summary>OCR must never fail an upload: it reads what it can and switches itself off when it cannot run.</summary>
public sealed class TesseractOcrServiceTests
{
    private static readonly byte[] AnyPdf = [0x25, 0x50, 0x44, 0x46];

    [Fact]
    public async Task ReadsEveryRequestedPage()
    {
        var ocr = new FakeOcr(page => $"text of page {page}");

        var read = await ocr.RecognizeAsync(AnyPdf, [1, 3], CancellationToken.None);

        Assert.Equal("text of page 1", read[1]);
        Assert.Equal("text of page 3", read[3]);
        Assert.True(ocr.IsAvailable);
    }

    [Fact]
    public async Task SkipsADamagedPageAndReadsTheRest()
    {
        var ocr = new FakeOcr(page => page == 2 ? throw new InvalidOperationException("bad image") : $"page {page}");

        var read = await ocr.RecognizeAsync(AnyPdf, [1, 2, 3], CancellationToken.None);

        Assert.Equal(new[] { 1, 3 }, read.Keys.Order());
        Assert.True(ocr.IsAvailable);
    }

    public static TheoryData<Exception> MissingNativeCode() => new()
    {
        new DllNotFoundException("pdfium"),
        new BadImageFormatException("x86 library in an x64 process"),
        new EntryPointNotFoundException("FPDF_InitLibrary"),
        new TypeInitializationException("SkiaSharp.SKImage", new DllNotFoundException("libSkiaSharp"))
    };

    [Theory]
    [MemberData(nameof(MissingNativeCode))]
    public async Task MissingPageLibrariesSwitchOcrOffAfterTheFirstPage(Exception failure)
    {
        var ocr = new FakeOcr(_ => throw failure);

        var read = await ocr.RecognizeAsync(AnyPdf, [1, 2, 3], CancellationToken.None);

        Assert.Empty(read);
        Assert.Equal(1, ocr.PagesTried);
        Assert.False(ocr.IsAvailable);

        // Later uploads do not try again.
        await ocr.RecognizeAsync(AnyPdf, [1], CancellationToken.None);
        Assert.Equal(1, ocr.PagesTried);
    }

    [Fact]
    public async Task KeepsPagesReadBeforeALibraryFails()
    {
        var ocr = new FakeOcr(page => page == 1 ? "first page" : throw new DllNotFoundException("leptonica"));

        var read = await ocr.RecognizeAsync(AnyPdf, [1, 2], CancellationToken.None);

        Assert.Equal("first page", read[1]);
        Assert.False(ocr.IsAvailable);
    }

    [Theory]
    [InlineData(typeof(BadImageFormatException))]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(IOException))]
    public async Task AnEngineThatCannotStartDoesNotFailTheUpload(Type failureType)
    {
        var failure = (Exception)Activator.CreateInstance(failureType, "engine")!;
        var ocr = new FakeOcr(_ => "never read", engineFailure: failure);

        var read = await ocr.RecognizeAsync(AnyPdf, [1], CancellationToken.None);

        Assert.Empty(read);
        Assert.False(ocr.IsAvailable);
    }

    [Fact]
    public async Task CancellationStillReachesTheCaller()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var ocr = new FakeOcr(page => $"page {page}");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ocr.RecognizeAsync(AnyPdf, [1], cancelled.Token));
        Assert.True(ocr.IsAvailable);
    }

    private sealed class FakeOcr(Func<int, string> readPage, Exception? engineFailure = null)
        : TesseractOcrService("unused-tessdata", NullLogger<TesseractOcrService>.Instance)
    {
        public int PagesTried { get; private set; }

        protected override IDisposable OpenEngine(string dataPath) =>
            engineFailure is null ? new MemoryStream() : throw engineFailure;

        protected override string ReadPage(IDisposable engine, byte[] pdf, int page)
        {
            PagesTried++;
            return readPage(page);
        }
    }
}
