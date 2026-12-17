using System.Text;
using System.Text.RegularExpressions;

namespace MesLocalLlm.Core;

public sealed record DocumentPageChunk(int ChunkIndex, int StartPage, int EndPage, string Text);

/// <summary>
/// Splits long documents (&gt; 8,000 chars) into page-aligned chunks so no trailing pages
/// (e.g. a final-page policy limit amendment) are silently truncated before local LLM auditing (T2).
/// </summary>
public static partial class DocumentChunker
{
    [GeneratedRegex(@"^--- Page (\d+) ---\s*$", RegexOptions.Multiline | RegexOptions.Compiled)]
    private static partial Regex PageMarkerRegex();

    public static IReadOnlyList<DocumentPageChunk> SplitByPages(
        string extractedText,
        int maxChunkCharacters = DocumentChecks.MaxModelCharacters)
    {
        if (string.IsNullOrEmpty(extractedText))
        {
            return [new DocumentPageChunk(1, 1, 1, string.Empty)];
        }

        if (extractedText.Length <= maxChunkCharacters)
        {
            var pages = ParsePages(extractedText);
            return [new DocumentPageChunk(1, pages[0].PageNumber, pages[^1].PageNumber, extractedText)];
        }

        var parsedPages = ParsePages(extractedText);
        var chunks = new List<DocumentPageChunk>();
        var buffer = new StringBuilder();
        var startPage = parsedPages[0].PageNumber;
        var endPage = startPage;

        void Flush()
        {
            if (buffer.Length == 0) return;
            chunks.Add(new DocumentPageChunk(chunks.Count + 1, startPage, endPage, buffer.ToString().Trim()));
            buffer.Clear();
        }

        foreach (var (pageNumber, pageText) in parsedPages)
        {
            var section = pageNumber == 1
                ? pageText
                : $"--- Page {pageNumber} ---\n{pageText}";

            // Single oversized page: flush existing buffer and slice the page itself cleanly.
            if (section.Length > maxChunkCharacters)
            {
                Flush();
                var offset = 0;
                while (offset < section.Length)
                {
                    var len = Math.Min(maxChunkCharacters, section.Length - offset);
                    var slice = section.Substring(offset, len);
                    chunks.Add(new DocumentPageChunk(chunks.Count + 1, pageNumber, pageNumber, slice.Trim()));
                    offset += len;
                }
                startPage = pageNumber + 1;
                endPage = pageNumber + 1;
                continue;
            }

            if (buffer.Length > 0 && buffer.Length + section.Length + 2 > maxChunkCharacters)
            {
                Flush();
                startPage = pageNumber;
            }
            else if (buffer.Length == 0)
            {
                startPage = pageNumber;
            }

            if (buffer.Length > 0)
            {
                buffer.Append("\n\n");
            }

            buffer.Append(section);
            endPage = pageNumber;
        }

        Flush();
        return chunks;
    }

    private static List<(int PageNumber, string Text)> ParsePages(string text)
    {
        var matches = PageMarkerRegex().Matches(text);
        if (matches.Count == 0)
        {
            return [(1, text.Trim())];
        }

        var pages = new List<(int PageNumber, string Text)>();
        var firstEnd = matches[0].Index;
        var page1 = text[..firstEnd].Trim();
        pages.Add((1, page1));

        for (var i = 0; i < matches.Count; i++)
        {
            var pageNo = int.TryParse(matches[i].Groups[1].Value, out var n) ? n : i + 2;
            var bodyStart = matches[i].Index + matches[i].Length;
            var bodyEnd = i + 1 < matches.Count ? matches[i + 1].Index : text.Length;
            var body = text[bodyStart..bodyEnd].Trim();
            pages.Add((pageNo, body));
        }

        return pages;
    }
}
