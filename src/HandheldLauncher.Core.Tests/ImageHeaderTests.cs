using HandheldLauncher.Core.Services.Artwork;
using Xunit;

namespace HandheldLauncher.Core.Tests;

public class ImageHeaderTests
{
    [Theory]
    [InlineData("Png", "iVBORw0KGgoAAAANSUhEUgAAACUAAAAVCAIAAABOhrD5AAAAMklEQVR4XmM8wcXFQEfAREe7QGDUPuqC0fCkLhgNT+qC0fCkLhgNT+qC0fCkLqB3eAIArt4BBpPK2L4AAAAASUVORK5CYII=")]
    [InlineData("Jpeg", "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/2wBDAQkJCQwLDBgNDRgyIRwhMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjL/wAARCAAVACUDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwDgqKKK8M/VAooooAKKKKACiiigAooooAKKKKAP/9k=")]
    [InlineData("Gif", "R0lGODdhJQAVAIEAAMgKCgAAAAAAAAAAACwAAAAAJQAVAEAILwABCBxIsKDBgwgTKlzIsKHDhxAjSpxIsaLFixgzatzIsaPHjyBDihxJsqRJkgEBADs=")]
    [InlineData("WebpLossy", "UklGRkwAAABXRUJQVlA4IEAAAABQAwCdASolABUAPm02l0ikIyIhJWgAgA2JZwB2AABYzxq0AAD+8iJf/+xZy2BKD//7nA/7nA/7nA/isc2A0AAA")]
    [InlineData("WebpLossless", "UklGRh4AAABXRUJQVlA4TBEAAAAvJAAFAAdQhSJXof+BiOh/AAA=")]
    [InlineData("WebpExtended", "UklGRnAAAABXRUJQVlA4WAoAAAAQAAAAJAAAFAAAQUxQSAoAAAABB1DAiAhERP8DVlA4IEAAAABQAwCdASolABUAPm02l0ikIyIhJWgAgA2JZwB2AABYzxq0AAD+8iJf/+xZy2BKD//7nA/7nA/7nA/isc2A0AAA")]
    public void ReadsSizeFromHeaderOnly(string format, string base64)
    {
        using var ms = new MemoryStream(Convert.FromBase64String(base64));
        var size = ImageHeader.TryReadSize(ms);
        Assert.True(size is not null, format);
        Assert.Equal((37, 21), size!.Value);
    }

    [Fact]
    public void Bmp()
    {
        var b = new byte[54];
        b[0] = (byte)'B'; b[1] = (byte)'M';
        BitConverter.GetBytes(37).CopyTo(b, 18);
        BitConverter.GetBytes(-21).CopyTo(b, 22);
        Assert.Equal((37, 21), ImageHeader.TryReadSize(new MemoryStream(b))!.Value);
    }

    [Fact]
    public void GarbageOrTruncatedIsNull()
    {
        Assert.Null(ImageHeader.TryReadSize(new MemoryStream(new byte[] { 1, 2, 3 })));
        Assert.Null(ImageHeader.TryReadSize(new MemoryStream(new byte[64])));
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 };
        Assert.Null(ImageHeader.TryReadSize(new MemoryStream(png)));
    }
}
