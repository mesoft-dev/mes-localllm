using System.Text;
using MesLocalLlm.Core.Interfaces;
using UglyToad.PdfPig;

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
        var sb = new StringBuilder();
        var pageIndex = 0;

        foreach (var page in document.GetPages())
        {
            pageIndex++;
            if (pageIndex > 1)
            {
                sb.AppendLine();
                sb.AppendLine($"--- Page {pageIndex} ---");
            }

            sb.AppendLine(page.Text);
        }

        return new PdfExtractionResult(sb.ToString().Trim(), document.NumberOfPages);
    }
}
