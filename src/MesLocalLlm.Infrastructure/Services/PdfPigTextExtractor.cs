using MesLocalLlm.Core.Interfaces;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace MesLocalLlm.Infrastructure.Services;

public sealed class PdfPigTextExtractor : IPdfTextExtractor
{
    public PdfExtractionResult Extract(Stream pdfStream)
    {
        if (pdfStream.CanSeek)
        {
            pdfStream.Position = 0;
        }

        using var document = PdfDocument.Open(pdfStream);
        var pages = new List<string>();
        var hasImages = new List<bool>();

        // page.Text glues lines together (e.g. "98765432109Telefon"), which hides PII from the redactor.
        foreach (var page in document.GetPages())
        {
            pages.Add(ContentOrderTextExtractor.GetText(page).Trim());
            hasImages.Add(page.GetImages().Any());
        }

        return new PdfExtractionResult(PdfExtractionResult.JoinPages(pages), document.NumberOfPages, pages, hasImages);
    }
}
