using FluentAssertions;
using Xunit;

namespace PlatenReports.Pdf.Tests;

public class PdfImageSupportTests
{
    // 2x2 RGB images, real encoder output (Pillow), so the decoder has a whole file to read.
    private const string PngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAFklEQVR4nGP8z8DAwMDAxMDAwMDAAAANHQEDasKb6QAAAABJRU5ErkJggg==";

    private const string JpegBase64 =
        "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/2wBDAQkJCQwLDBgNDRgyIRwhMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjL/wAARCAACAAIDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwDi6KKK+ZP3E//Z";

    // Valid files PDFsharp 6.2.4 does not support: a CMYK JPEG and a 16-bit greyscale PNG.
    private const string CmykJpegBase64 =
        "/9j/7gAOQWRvYmUAZAAAAAAA/9sAQwAIBgYHBgUIBwcHCQkICgwUDQwLCwwZEhMPFB0aHx4dGhwcICQuJyAiLCMcHCg3KSwwMTQ0NB8nOT04MjwuMzQy/8AAFAgAAgACBEMRAE0RAFkRAEsRAP/EAB8AAAEFAQEBAQEBAAAAAAAAAAABAgMEBQYHCAkKC//EALUQAAIBAwMCBAMFBQQEAAABfQECAwAEEQUSITFBBhNRYQcicRQygZGhCCNCscEVUtHwJDNicoIJChYXGBkaJSYnKCkqNDU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6g4SFhoeIiYqSk5SVlpeYmZqio6Slpqeoqaqys7S1tre4ubrCw8TFxsfIycrS09TV1tfY2drh4uPk5ebn6Onq8fLz9PX29/j5+v/aAA4EQwBNAFkASwAAPwD3+vf69/r3+v/Z";

    private const string Gray16PngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACEAAAAAAHTY67AAAAC0lEQVR4nGNggAEAAAoAAX+AdF4AAAAASUVORK5CYII=";

    [Theory]
    [InlineData(PngBase64)]
    [InlineData(JpegBase64)]
    public void Accepts_images_the_renderer_can_draw(string base64) =>
        PdfImageSupport.CanDecode(Convert.FromBase64String(base64)).Should().BeTrue();

    [Theory]
    [InlineData(CmykJpegBase64)]
    [InlineData(Gray16PngBase64)]
    public void Refuses_valid_files_in_formats_the_renderer_drops(string base64) =>
        PdfImageSupport.CanDecode(Convert.FromBase64String(base64)).Should().BeFalse();

    [Fact]
    public void Refuses_empty_bytes() =>
        PdfImageSupport.CanDecode([]).Should().BeFalse();

    [Fact]
    public void Refuses_a_png_signature_with_nothing_behind_it()
    {
        var bytes = new byte[40];
        Convert.FromBase64String(PngBase64).AsSpan(0, 8).CopyTo(bytes);

        PdfImageSupport.CanDecode(bytes).Should().BeFalse();
    }

    [Fact]
    public void Refuses_a_truncated_png() =>
        PdfImageSupport.CanDecode(Convert.FromBase64String(PngBase64)[..40]).Should().BeFalse();

    [Fact]
    public void Refuses_a_truncated_jpeg()
    {
        var jpeg = Convert.FromBase64String(JpegBase64);

        PdfImageSupport.CanDecode(jpeg[..(jpeg.Length / 2)]).Should().BeFalse();
    }

    [Fact]
    public void Rejects_null() =>
        FluentActions.Invoking(() => PdfImageSupport.CanDecode(null!)).Should().Throw<ArgumentNullException>();
}
