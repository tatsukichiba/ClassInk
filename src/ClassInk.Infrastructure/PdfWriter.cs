using System.Globalization;
using System.Text;

namespace ClassInk.Infrastructure;

// Minimal PDF 1.4 image document. Rendering is supplied by the WPF layer, one page at a time.
public sealed class PdfWriter : IDisposable
{
    private readonly Stream output;
    private readonly List<long> offsets = [0, 0, 0];
    private readonly List<int> pages = [];
    private bool complete;
    public PdfWriter(Stream output) { this.output = output; Write("%PDF-1.4\n%ClassInk\n"); }
    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    private void Write(string text) => output.Write(Encoding.ASCII.GetBytes(text));
    private void Begin(int id) { offsets[id] = output.Position; Write($"{id} 0 obj\n"); }
    public void AddPage(byte[] jpeg, int pixelWidth, int pixelHeight, double widthDip, double heightDip)
    {
        if (complete) throw new InvalidOperationException("PDFは完了しています。");
        if (jpeg.Length == 0 || pixelWidth <= 0 || pixelHeight <= 0 || !double.IsFinite(widthDip) || !double.IsFinite(heightDip) || widthDip <= 0 || heightDip <= 0)
            throw new ArgumentOutOfRangeException(nameof(widthDip));
        var page = offsets.Count; offsets.AddRange([0, 0, 0]); pages.Add(page);
        var width = Number(widthDip * 72 / 96); var height = Number(heightDip * 72 / 96);
        Begin(page);
        Write($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width} {height}] /Resources << /XObject << /Im0 {page + 1} 0 R >> >> /Contents {page + 2} 0 R >>\nendobj\n");
        Begin(page + 1);
        Write($"<< /Type /XObject /Subtype /Image /Width {pixelWidth} /Height {pixelHeight} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpeg.Length} >>\nstream\n");
        output.Write(jpeg); Write("\nendstream\nendobj\n");
        var content = $"q {width} 0 0 {height} 0 0 cm /Im0 Do Q\n";
        Begin(page + 2); Write($"<< /Length {Encoding.ASCII.GetByteCount(content)} >>\nstream\n{content}endstream\nendobj\n");
    }
    public void Complete()
    {
        if (complete) return;
        if (pages.Count == 0) throw new InvalidOperationException("PDFにページがありません。");
        Begin(1); Write("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Begin(2); Write($"<< /Type /Pages /Count {pages.Count} /Kids [{string.Join(" ", pages.Select(p => $"{p} 0 R"))}] >>\nendobj\n");
        var xref = output.Position;
        Write($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1)) Write(offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
        Write($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n"); complete = true;
    }
    public void Dispose() { if (!complete && pages.Count > 0) Complete(); }
}
