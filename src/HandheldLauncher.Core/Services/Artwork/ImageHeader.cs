namespace HandheldLauncher.Core.Services.Artwork;

/// <summary>
/// 0.32 (auditoria, abertura): largura e altura de uma imagem lendo só o cabeçalho do arquivo.
/// O tile abria o logo inteiro (decodificação completa, na thread da tela) só para saber se era
/// válido. PNG, JPEG, GIF, WebP e BMP; outro formato ou arquivo cortado → null (quem chama decide).
/// </summary>
public static class ImageHeader
{
    public static (int Width, int Height)? TryReadSize(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096);
            return TryReadSize(fs);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public static (int Width, int Height)? TryReadSize(Stream s)
    {
        var head = new byte[30];
        var n = ReadAtMost(s, head, 0, head.Length);
        if (n < 10) return null;

        // PNG: assinatura + IHDR (largura/altura big-endian nos bytes 16–23)
        if (n >= 24 && head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47)
            return Valid(BigEndian32(head, 16), BigEndian32(head, 20));

        // GIF87a/GIF89a: little-endian 16 bits nos bytes 6–9
        if (head[0] == 'G' && head[1] == 'I' && head[2] == 'F')
            return Valid(head[6] | head[7] << 8, head[8] | head[9] << 8);

        // BMP: BITMAPINFOHEADER, largura/altura em 18–25 (altura pode ser negativa)
        if (n >= 26 && head[0] == 'B' && head[1] == 'M')
        {
            var h = BitConverter.ToInt32(head, 22);
            return h == int.MinValue ? null : Valid(BitConverter.ToInt32(head, 18), Math.Abs(h));
        }

        // WebP: RIFF....WEBP + VP8 / VP8L / VP8X
        if (n >= 30 && head[0] == 'R' && head[1] == 'I' && head[2] == 'F' && head[3] == 'F'
            && head[8] == 'W' && head[9] == 'E' && head[10] == 'B' && head[11] == 'P')
        {
            if (head[12] == 'V' && head[13] == 'P' && head[14] == '8')
            {
                switch ((char)head[15])
                {
                    case ' ': return Valid((head[26] | head[27] << 8) & 0x3FFF, (head[28] | head[29] << 8) & 0x3FFF);
                    case 'L':
                        var b = head[21] | head[22] << 8 | head[23] << 16 | head[24] << 24;
                        return Valid((b & 0x3FFF) + 1, ((b >> 14) & 0x3FFF) + 1);
                    case 'X':
                        return Valid((head[24] | head[25] << 8 | head[26] << 16) + 1, (head[27] | head[28] << 8 | head[29] << 16) + 1);
                }
            }
            return null;
        }

        // JPEG: percorre os marcadores até um SOFn
        if (head[0] == 0xFF && head[1] == 0xD8)
        {
            if (!s.CanSeek) return null;
            s.Position = 2;
            var buf = new byte[9];
            while (true)
            {
                int b;
                do { b = s.ReadByte(); } while (b == 0xFF);
                if (b < 0) return null;
                var marker = b;
                if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) continue;
                if (ReadAtMost(s, buf, 0, 2) < 2) return null;
                var len = buf[0] << 8 | buf[1];
                if (len < 2) return null;
                var isSof = marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC;
                if (isSof)
                {
                    if (ReadAtMost(s, buf, 0, 5) < 5) return null;
                    return Valid(buf[3] << 8 | buf[4], buf[1] << 8 | buf[2]);
                }
                s.Seek(len - 2, SeekOrigin.Current);
                if (s.Position >= s.Length) return null;
            }
        }
        return null;
    }

    private static (int, int)? Valid(int w, int h) => w > 0 && h > 0 ? (w, h) : null;

    private static int BigEndian32(byte[] b, int i) => b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3];

    private static int ReadAtMost(Stream s, byte[] buf, int offset, int count)
    {
        var total = 0;
        while (total < count)
        {
            var r = s.Read(buf, offset + total, count - total);
            if (r <= 0) break;
            total += r;
        }
        return total;
    }
}
