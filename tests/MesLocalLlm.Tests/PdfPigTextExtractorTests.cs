using MesLocalLlm.Infrastructure.Services;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace MesLocalLlm.Tests;

public sealed class PdfPigTextExtractorTests
{
    [Fact]
    public void Extract_KeepsSeparateLinesApart()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(PageSize.A4);
        page.AddText("TCKN: 98765432109", 12, new PdfPoint(50, 700), font);
        page.AddText("Telefon: 0533 555 99 88", 12, new PdfPoint(50, 680), font);

        var result = new PdfPigTextExtractor().Extract(new MemoryStream(builder.Build()));

        Assert.DoesNotContain("98765432109Telefon", result.Text);
        Assert.Equal(2, result.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }
}
