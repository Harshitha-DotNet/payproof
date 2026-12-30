using PayProof.Application.Extraction;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace PayProof.Infrastructure.Files;

/// <summary>Turns a PDF into text, one line per printed row. Scanned images have no text and end up in review.</summary>
public sealed class PdfText : IPdfText
{
    public IReadOnlyList<string> ReadPages(Stream pdf)
    {
        using var copy = new MemoryStream();
        pdf.CopyTo(copy);
        using var document = PdfDocument.Open(copy.ToArray());
        return [.. document.GetPages().Select(ToLines)];
    }

    private static string ToLines(UglyToad.PdfPig.Content.Page page)
    {
        var rows = new List<List<Word>>();
        foreach (var word in page.GetWords().OrderByDescending(w => w.BoundingBox.Bottom))
        {
            // Words whose baselines are within 3 points of each other are on the same row.
            var row = rows.LastOrDefault(r => Math.Abs(r[0].BoundingBox.Bottom - word.BoundingBox.Bottom) < 3);
            if (row is null) rows.Add([word]); else row.Add(word);
        }
        return string.Join('\n', rows.Select(r => string.Join(' ', r.OrderBy(w => w.BoundingBox.Left).Select(w => w.Text))));
    }
}
