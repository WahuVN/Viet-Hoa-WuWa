using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace VHWuWa.Infrastructure;

/// <summary>Compose the audited ten-font R29 set without dropping the nine fallback faces.</summary>
public static class R29FontComposition
{
    public const string MainFace = "Client/Content/Aki/UI/Framework/LGUI/Font/LaguSansBold.ufont";
    public const string DefaultRelativePath = "content/font/VietnameseFonts_B119_100_P.pak";
    private static readonly HashSet<string> Expected = new(StringComparer.Ordinal)
    {
        MainFace, "Client/Content/Aki/Font/SourceHanSans-Normal.ufont",
        "Client/Content/Aki/UI/Framework/LGUI/Font/FontJa.ufont",
        "Client/Content/Aki/UI/Framework/LGUI/Font/FontKo.ufont",
        "Client/Content/Aki/UI/Framework/LGUI/Font/FontTh.ufont",
        "Client/Content/Aki/UI/Framework/LGUI/Font/H7GBKHeavy.ufont",
        "Client/Content/Aki/UI/Framework/LGUI/Font/HYDiShengYingXiongTiW.ufont",
        "Client/Content/Aki/UI/Framework/LGUI/Font/Kanit-Medium.ufont",
        "Client/Content/Aki/UI/Framework/LGUI/Font/MotoyaAporoStdW5.ufont",
        "Client/Content/Aki/UI/Framework/LGUI/Font/SUITE-Bold.ufont"
    };

    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, DefaultRelativePath);
    public static string VerifyDefault(string path)
    {
        var manifestPath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", "r65-release.json"));
        using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifestPath));
        var hash = manifest.RootElement.GetProperty("fontPakSha256").GetString();
        using var fs = File.OpenRead(path);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(fs)), hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("SHA-256 bộ font B119 không khớp bản phát hành.");
        var faces = ReadFaces(path);
        if (!Expected.SetEquals(faces.Keys)) throw new InvalidDataException("B119 không đủ 10 tài nguyên.");
        return path;
    }

    private static string FString(BinaryReader r)
    {
        var n = r.ReadInt32();
        if (n < 1 || n > 1024) throw new InvalidDataException("Tên entry không hợp lệ.");
        var bytes = r.ReadBytes(n);
        if (bytes.Length != n || bytes[^1] != 0) throw new InvalidDataException("Tên entry bị cắt.");
        return new UTF8Encoding(false, true).GetString(bytes, 0, n - 1);
    }

    // Only the uncompressed V12 layout emitted by our existing V11->V12 converter is accepted.
    // Check both index hashes and every payload hash; never unpack arbitrary paths to disk.
    public static Dictionary<string, byte[]> ReadFaces(string path)
    {
        var len = new FileInfo(path).Length;
        if (len < 221 || len > 64L * 1024 * 1024) throw new InvalidDataException("Dung lượng PAK font không hợp lệ.");
        if (!PakV12Converter.TryVerifyV12(path, out var reason)) throw new InvalidDataException(reason);
        var data = File.ReadAllBytes(path);
        using var mem = new MemoryStream(data, false);
        using var r = new BinaryReader(mem, Encoding.UTF8);
        var footer = data.AsSpan(data.Length - 221);
        var magic = footer.LastIndexOf(new byte[] { 0xE1, 0x12, 0x6F, 0x5A });
        if (magic < 17) throw new InvalidDataException("Thiếu footer V12.");
        mem.Position = data.Length - 221 + magic + 8;
        var primary = r.ReadInt64();
        var primarySize = r.ReadInt64();
        var primaryHash = r.ReadBytes(20);
        ReadOnlySpan<byte> Range(long start, long size)
        {
            if (start < 0 || size < 0 || start > data.LongLength - size)
                throw new InvalidDataException("Index hoặc tài nguyên nằm ngoài PAK.");
            return data.AsSpan((int)start, (int)size);
        }
        if (!SHA1.HashData(Range(primary, primarySize)).AsSpan().SequenceEqual(primaryHash))
            throw new InvalidDataException("SHA-1 index chính không khớp.");
        mem.Position = primary;
        if (FString(r) != "../../../") throw new InvalidDataException("Mount point font không hợp lệ.");
        var count = r.ReadInt32();
        if (count is < 1 or > 10) throw new InvalidDataException("Số font không hợp lệ.");
        r.ReadInt64();
        (long offset, long size) ReadIndex()
        {
            if (r.ReadInt32() != 1) throw new InvalidDataException("Thiếu index.");
            var offset = r.ReadInt64(); var size = r.ReadInt64(); var hash = r.ReadBytes(20);
            if (!SHA1.HashData(Range(offset, size)).AsSpan().SequenceEqual(hash))
                throw new InvalidDataException("SHA-1 index không khớp.");
            return (offset, size);
        }
        _ = ReadIndex();
        var directory = ReadIndex();
        if (r.ReadInt32() != count * 13) throw new InvalidDataException("Layout V12 font không được hỗ trợ.");
        var entries = new (uint size, uint offset)[count];
        for (var i = 0; i < count; i++)
        {
            if (r.ReadUInt32() != 0xe0000000 || r.ReadByte() != 0)
                throw new InvalidDataException("Font nén/mã hóa không được hỗ trợ.");
            entries[i] = (r.ReadUInt32(), r.ReadUInt32());
        }
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var used = new HashSet<int>();
        mem.Position = directory.offset;
        var dirs = r.ReadInt32();
        if (dirs < 1 || dirs > 10) throw new InvalidDataException("Số thư mục font không hợp lệ.");
        for (int i = 0; i < dirs; i++)
        {
            var folder = FString(r);
            var files = r.ReadInt32();
            if (files < 0 || files > count) throw new InvalidDataException("Số entry thư mục không hợp lệ.");
            for (int j = 0; j < files; j++)
            {
                var name = folder + FString(r);
                var entry = r.ReadInt32();
                if (!Expected.Contains(name) || entry < 0 || entry % 13 != 0 || entry / 13 >= count || !used.Add(entry / 13))
                    throw new InvalidDataException("PAK chứa tài nguyên font không được hỗ trợ.");
                var (size, offset) = entries[entry / 13];
                if ((long)offset + 53 + size > primary || size < 12) throw new InvalidDataException("Payload font không hợp lệ.");
                var header = Range(offset, 53);
                if (System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(header[8..]) != size ||
                    System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(header[16..]) != size ||
                    System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header[24..]) != 0 ||
                    header[48] != 0) throw new InvalidDataException("Header payload font không hợp lệ.");
                var payload = Range((long)offset + 53, size);
                if (!SHA1.HashData(payload).AsSpan().SequenceEqual(header.Slice(28, 20)))
                    throw new InvalidDataException("SHA-1 tài nguyên font không khớp.");
                result.Add(name, payload.ToArray());
            }
        }
        if (result.Count != count || mem.Position > directory.offset + directory.size)
            throw new InvalidDataException("Index thư mục font không đầy đủ.");
        return result;
    }

    // For Vietnamese NFC text: all tone combinations of all vowel families, and đ/Đ.
    public static void ValidateVietnameseFont(byte[] data)
    {
        if (data.Length < 12 || data.Length > 32 * 1024 * 1024)
            throw new InvalidDataException("Tệp font không hợp lệ.");
        var bytes = data.AsSpan();
        ushort U16(int offset) => System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset, 2));
        uint U32(int offset) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
        if (U32(0) is not (0x00010000 or 0x4F54544F or 0x74727565))
            throw new InvalidDataException("Chỉ hỗ trợ font TTF/OTF đơn, không hỗ trợ bộ TTC.");
        var tables = U16(4);
        int cmap = -1, cmapLength = 0;
        for (int i = 0; i < tables; i++)
        {
            var p = 12 + i * 16;
            if (p > data.Length - 16) throw new InvalidDataException("Bảng font bị cắt.");
            if (U32(p) != 0x636d6170) continue;
            cmap = checked((int)U32(p + 8));
            cmapLength = checked((int)U32(p + 12));
            break;
        }
        if (cmap < 0 || cmapLength < 4 || cmap > data.Length - cmapLength)
            throw new InvalidDataException("Font thiếu bảng cmap.");
        var end = cmap + cmapLength;
        var subtables = new List<int>();
        for (int i = 0; i < U16(cmap + 2); i++)
        {
            int p = cmap + 4 + 8 * i;
            if (p > end - 8) throw new InvalidDataException("cmap bị cắt.");
            var platform = U16(p); var encoding = U16(p + 2);
            var sub = checked(cmap + (int)U32(p + 4));
            if (sub < cmap || sub > end - 8) continue;
            if (platform == 0 || (platform == 3 && encoding is 1 or 10))
                if (U16(sub) is 4 or 12) subtables.Add(sub);
        }
        bool Has(int ch, int sub)
        {
            int format = U16(sub);
            if (format == 12)
            {
                if (sub > end - 16) return false;
                long length = U32(sub + 4), groups = U32(sub + 12);
                if (length < 16 || sub + length > end || groups > (length - 16) / 12) return false;
                int lo = 0, hi = (int)groups - 1;
                while (lo <= hi)
                {
                    int mid = (lo + hi) / 2, p = sub + 16 + mid * 12;
                    var start = U32(p); var stop = U32(p + 4);
                    if (ch < start) hi = mid - 1;
                    else if (ch > stop) lo = mid + 1;
                    else return U32(p + 8) + (uint)ch - start != 0;
                }
            }
            else
            {
                int length = U16(sub + 2), segments = U16(sub + 6) / 2;
                if (length < 16 || sub + length > end || segments < 1 || 16 + 8 * segments > length) return false;
                int ends = sub + 14, starts = ends + segments * 2 + 2, deltas = starts + segments * 2, offsets = deltas + segments * 2;
                for (int i = 0; i < segments; i++)
                {
                    if (ch > U16(ends + 2 * i)) continue;
                    if (ch < U16(starts + 2 * i)) return false;
                    int delta = U16(deltas + 2 * i), ro = U16(offsets + 2 * i);
                    if (ro == 0) return ((ch + delta) & 0xffff) != 0;
                    int loc = offsets + 2 * i + ro + 2 * (ch - U16(starts + 2 * i));
                    if (loc < sub || loc > sub + length - 2) return false;
                    int glyph = U16(loc);
                    return glyph != 0 && ((glyph + delta) & 0xffff) != 0;
                }
            }
            return false;
        }
        const string vowels = "aăâeêioôơuưyAĂÂEÊIOÔƠUƯY";
        var required = new HashSet<char>("đĐ");
        foreach (char vowel in vowels)
            foreach (var tone in new[] { "", "\u0300", "\u0301", "\u0303", "\u0309", "\u0323" })
                foreach (var ch in (vowel + tone).Normalize(NormalizationForm.FormC)) required.Add(ch);
        var missing = required.Where(ch => !subtables.Any(s => Has(ch, s))).ToArray();
        if (missing.Length > 0) throw new InvalidDataException("Font thiếu " + missing.Length + " ký tự tiếng Việt: " + new string(missing.Take(12).ToArray()));
    }

    /// <summary>
    /// If input is a TrueType Collection (.ttc / 'ttcf'), deterministically extract a standalone SFNT (.ttf/.otf),
    /// preferring the first face in the collection that passes full Vietnamese glyph validation.
    /// </summary>
    public static byte[] ExtractTtcIfNeeded(byte[] input)
    {
        if (input is null || input.Length < 16) return input ?? Array.Empty<byte>();
        if (System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(input.AsSpan(0, 4)) != 0x74746366) // 'ttcf'
            return input;

        uint count = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(input.AsSpan(8, 4));
        if (count < 1 || count > 128 || 12L + count * 4L > input.Length)
            throw new InvalidDataException("Tệp bộ font TTC không hợp lệ hoặc bị hỏng.");

        byte[]? firstExtracted = null;
        for (int idx = 0; idx < (int)count; idx++)
        {
            var candidate = ExtractSingleTtcFace(input, idx);
            firstExtracted ??= candidate;
            try
            {
                ValidateVietnameseFont(candidate);
                return candidate;
            }
            catch
            {
                // Try next face in the TTC collection if this face lacks Vietnamese glyphs.
            }
        }
        return firstExtracted!;
    }

    private static byte[] ExtractSingleTtcFace(byte[] raw, int index)
    {
        uint u32(int o) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(o, 4));
        ushort u16(int o) => System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(raw.AsSpan(o, 2));

        long fontOffsetLong = u32(12 + index * 4);
        if (fontOffsetLong < 12 || fontOffsetLong + 12 > raw.Length)
            throw new InvalidDataException("Offset mặt chữ trong TTC nằm ngoài phạm vi tệp.");
        int fontOffset = (int)fontOffsetLong;
        uint sfntVersion = u32(fontOffset);
        int numTables = u16(fontOffset + 4);
        if (numTables < 1 || numTables > 256 || (long)fontOffset + 12L + numTables * 16L > raw.Length)
            throw new InvalidDataException("Bảng thư mục mặt chữ TTC bị cắt.");

        var tables = new List<(string Tag, byte[] TagBytes, byte[] Data)>(numTables);
        int rec = fontOffset + 12;
        for (int i = 0; i < numTables; i++)
        {
            var tagBytes = raw.AsSpan(rec, 4).ToArray();
            var tag = Encoding.ASCII.GetString(tagBytes);
            long tOff = u32(rec + 8);
            long tLen = u32(rec + 12);
            if (tOff < 0 || tLen < 0 || tOff + tLen > raw.Length || tLen > 32L * 1024 * 1024)
                throw new InvalidDataException("Dữ liệu bảng trong TTC bị cắt.");
            tables.Add((tag, tagBytes, raw.AsSpan((int)tOff, (int)tLen).ToArray()));
            rec += 16;
        }

        tables.Sort((a, b) => string.CompareOrdinal(a.Tag, b.Tag));
        int maxPow2 = 1, entrySelector = 0;
        while (maxPow2 * 2 <= numTables) { maxPow2 *= 2; entrySelector++; }
        ushort searchRange = (ushort)(maxPow2 * 16);
        ushort rangeShift = (ushort)(numTables * 16 - searchRange);

        long totalBody = 0;
        foreach (var t in tables) totalBody += (t.Data.Length + 3) & ~3;
        int headerAndDir = 12 + 16 * numTables;
        var outBytes = new byte[checked((int)(headerAndDir + totalBody))];

        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(outBytes.AsSpan(0, 4), sfntVersion);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(outBytes.AsSpan(4, 2), (ushort)numTables);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(outBytes.AsSpan(6, 2), searchRange);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(outBytes.AsSpan(8, 2), (ushort)entrySelector);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(outBytes.AsSpan(10, 2), rangeShift);

        int dirPos = 12;
        int bodyPos = headerAndDir;
        foreach (var t in tables)
        {
            int paddedLen = (t.Data.Length + 3) & ~3;
            t.Data.CopyTo(outBytes, bodyPos);
            uint checksum = 0;
            for (int p = 0; p < paddedLen; p += 4)
                checksum = unchecked(checksum + System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(outBytes.AsSpan(bodyPos + p, 4)));

            t.TagBytes.CopyTo(outBytes, dirPos);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(outBytes.AsSpan(dirPos + 4, 4), checksum);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(outBytes.AsSpan(dirPos + 8, 4), (uint)bodyPos);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(outBytes.AsSpan(dirPos + 12, 4), (uint)t.Data.Length);
            dirPos += 16;
            bodyPos += paddedLen;
        }
        return outBytes;
    }

    public static async Task<byte[]> PrepareGameFontAsync(byte[] input, CancellationToken ct = default)
    {
        input = ExtractTtcIfNeeded(input);
        ValidateVietnameseFont(input);
        var compiler = Path.Combine(AppContext.BaseDirectory, "tools", "font-weight-instance.exe");
        if (!File.Exists(compiler))
            throw new FileNotFoundException("Thiếu bộ kiểm tra và tạo font tĩnh.", compiler);
        var work = Path.Combine(Path.GetTempPath(), "VHWuWa_FontInk_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var source = Path.Combine(work, "source.font");
            var output = Path.Combine(work, "static.font");
            await File.WriteAllBytesAsync(source, input, ct).ConfigureAwait(false);
            var psi = new ProcessStartInfo(compiler) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "--prepare", source, output }) psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi) ?? throw new IOException("Không chạy được bộ kiểm tra font.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(true); } catch { }
                throw;
            }
            var log = await stdout.ConfigureAwait(false);
            var error = await stderr.ConfigureAwait(false);
            if (process.ExitCode != 0 || !File.Exists(output))
                throw new InvalidDataException("Font không đạt kiểm tra nét chữ: " + error.Trim());
            var bytes = await File.ReadAllBytesAsync(output, ct).ConfigureAwait(false);
            ValidateVietnameseFont(bytes);
            return bytes;
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }
    public static async Task BuildAsync(string basePak, byte[] mainFont, string repak, string output, CancellationToken ct = default)
    {
        ValidateVietnameseFont(mainFont);
        var faces = ReadFaces(basePak);
        if (!Expected.SetEquals(faces.Keys)) throw new InvalidDataException("Bộ font nguồn B119 thiếu tài nguyên.");
        faces[MainFace] = mainFont;
        var work = Path.Combine(Path.GetTempPath(), "VHWuWa_FontMerge_" + Guid.NewGuid().ToString("N"));
        try
        {
            var stage = Path.Combine(work, "content");
            foreach (var pair in faces)
            {
                ct.ThrowIfCancellationRequested();
                var dst = Path.Combine(stage, pair.Key.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.WriteAllBytes(dst, pair.Value);
            }
            var v11 = Path.Combine(work, "font.v11");
            var psi = new ProcessStartInfo(repak) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "pack", "--version", "V11", "--mount-point", "../../../", stage, v11 }) psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi) ?? throw new IOException("Không chạy được repak.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(true); } catch { }
                throw;
            }
            if (process.ExitCode != 0) throw new IOException("repak: " + await stderr.ConfigureAwait(false));
            _ = await stdout.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            PakV12Converter.ConvertV11ToV12(v11, output);
            var actual = ReadFaces(output);
            if (!Expected.SetEquals(actual.Keys) || faces.Any(f => !actual[f.Key].AsSpan().SequenceEqual(f.Value)))
                throw new IOException("Kiểm tra lại 10 tài nguyên font thất bại.");
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }
}
