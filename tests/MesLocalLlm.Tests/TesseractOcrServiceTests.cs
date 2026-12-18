using MesLocalLlm.Infrastructure.Services;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using Tesseract;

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

    [Fact]
    public async Task ConcurrentRecognizeCalls_RunInParallelWithExclusiveEngines()
    {
        using var bothEntered = new CountdownEvent(2);
        using var releaseBoth = new ManualResetEventSlim(false);

        using var ocr = new PooledFakeOcr(
            poolSize: 2,
            readPage: (engine, page) =>
            {
                bothEntered.Signal();
                Assert.True(bothEntered.Wait(TimeSpan.FromSeconds(5)), "Second OCR call was blocked by global serialization.");
                releaseBoth.Set();
                return $"engine-{engine.Id}-page-{page}";
            });

        var call1 = ocr.RecognizeAsync(AnyPdf, [1], CancellationToken.None);
        var call2 = ocr.RecognizeAsync(AnyPdf, [2], CancellationToken.None);

        var results = await Task.WhenAll(call1, call2);

        Assert.Equal(2, ocr.EnginesCreated);
        Assert.Equal(2, ocr.PeakConcurrentCalls);
        Assert.False(ocr.SawSharedEngineViolation);
        Assert.NotEqual(results[0][1], results[1][2]);
    }

    [Fact]
    public async Task SequentialRecognizeCalls_ReuseWarmPooledEngine_AndDisposeCleanly()
    {
        var ocr = new PooledFakeOcr(poolSize: 2, readPage: (engine, page) => $"e{engine.Id}:p{page}");

        var r1 = await ocr.RecognizeAsync(AnyPdf, [1], CancellationToken.None);
        var r2 = await ocr.RecognizeAsync(AnyPdf, [2], CancellationToken.None);
        var r3 = await ocr.RecognizeAsync(AnyPdf, [3], CancellationToken.None);

        Assert.Equal("e1:p1", r1[1]);
        Assert.Equal("e1:p2", r2[2]);
        Assert.Equal("e1:p3", r3[3]);
        Assert.Equal(1, ocr.EnginesCreated);
        Assert.Equal(0, ocr.EnginesDisposed);

        ocr.Dispose();

        Assert.Equal(1, ocr.EnginesDisposed);
        Assert.False(ocr.IsAvailable);
    }

    [Fact]
    public async Task PoolLimit_CapsConcurrentExecutionAndEngineCount()
    {
        using var ocr = new PooledFakeOcr(
            poolSize: 2,
            readPage: (engine, page) =>
            {
                Thread.Sleep(50);
                return $"p{page}";
            });

        var tasks = Enumerable.Range(1, 6)
            .Select(i => ocr.RecognizeAsync(AnyPdf, [i], CancellationToken.None))
            .ToArray();

        await Task.WhenAll(tasks);

        Assert.InRange(ocr.PeakConcurrentCalls, 1, 2);
        Assert.InRange(ocr.EnginesCreated, 1, 2);
        Assert.False(ocr.SawSharedEngineViolation);
    }

    [Theory]
    [InlineData(SKColorType.Bgra8888)]
    [InlineData(SKColorType.Rgba8888)]
    public void PackRowToLeptonicaRgba_MatchesPixDataEncodeAsRgba(SKColorType colorType)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(3, 1, colorType, SKAlphaType.Opaque));
        bitmap.SetPixel(0, 0, new SKColor(0x12, 0x34, 0x56, 0xFF));
        bitmap.SetPixel(1, 0, new SKColor(0xAB, 0xCD, 0xEF, 0xFF));
        bitmap.SetPixel(2, 0, new SKColor(0x00, 0x80, 0xFF, 0xFF));

        var packed = new int[3];
        TesseractOcrService.PackRowToLeptonicaRgba(bitmap.GetPixelSpan().Slice(0, 12), colorType, packed);

        Assert.Equal(PixData.EncodeAsRGBA(0x12, 0x34, 0x56, 0xFF), unchecked((uint)packed[0]));
        Assert.Equal(PixData.EncodeAsRGBA(0xAB, 0xCD, 0xEF, 0xFF), unchecked((uint)packed[1]));
        Assert.Equal(PixData.EncodeAsRGBA(0x00, 0x80, 0xFF, 0xFF), unchecked((uint)packed[2]));
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("3", 3)]
    [InlineData("64", 8)]
    public void ResolvePoolSize_RespectsConfigurationWithinSafeBounds(string configured, int expected)
    {
        Assert.Equal(expected, TesseractOcrService.ResolvePoolSize(configured));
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

    private sealed class TrackedEngine(int id, Action onDispose) : IDisposable
    {
        private int _inUse;
        public int Id { get; } = id;

        public bool TryEnter() => Interlocked.CompareExchange(ref _inUse, 1, 0) == 0;
        public void Exit() => Interlocked.Exchange(ref _inUse, 0);
        public void Dispose() => onDispose();
    }

    private sealed class PooledFakeOcr(int poolSize, Func<TrackedEngine, int, string> readPage)
        : TesseractOcrService("unused-tessdata", NullLogger<TesseractOcrService>.Instance, poolSize)
    {
        private int _enginesCreated;
        private int _enginesDisposed;
        private int _activeCalls;
        private int _peakConcurrentCalls;
        private int _sharedEngineViolation;

        public int EnginesCreated => Volatile.Read(ref _enginesCreated);
        public int EnginesDisposed => Volatile.Read(ref _enginesDisposed);
        public int PeakConcurrentCalls => Volatile.Read(ref _peakConcurrentCalls);
        public bool SawSharedEngineViolation => Volatile.Read(ref _sharedEngineViolation) != 0;

        protected override IDisposable OpenEngine(string dataPath)
        {
            var id = Interlocked.Increment(ref _enginesCreated);
            return new TrackedEngine(id, () => Interlocked.Increment(ref _enginesDisposed));
        }

        protected override string ReadPage(IDisposable engine, byte[] pdf, int page)
        {
            var tracked = (TrackedEngine)engine;
            if (!tracked.TryEnter())
            {
                Interlocked.Exchange(ref _sharedEngineViolation, 1);
            }

            var current = Interlocked.Increment(ref _activeCalls);
            UpdatePeak(current);
            try
            {
                return readPage(tracked, page);
            }
            finally
            {
                Interlocked.Decrement(ref _activeCalls);
                tracked.Exit();
            }
        }

        private void UpdatePeak(int candidate)
        {
            int observed;
            while ((observed = Volatile.Read(ref _peakConcurrentCalls)) < candidate)
            {
                if (Interlocked.CompareExchange(ref _peakConcurrentCalls, candidate, observed) == observed)
                {
                    break;
                }
            }
        }
    }
}
