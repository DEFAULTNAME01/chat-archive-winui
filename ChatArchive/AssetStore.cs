using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ChatArchive;

internal sealed class AssetStore
{
    private static readonly Regex ExportFileId = new(
        @"^file[-_][A-Za-z0-9]+(?=[.-]|$)", RegexOptions.CultureInvariant);
    private readonly string folder;
    private readonly Dictionary<string, ZipArchiveEntry> entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> savedAssets = new(StringComparer.Ordinal);

    public AssetStore(ZipArchive zip, string staging)
    {
        folder = Path.Combine(staging, "附件");
        foreach (var entry in zip.Entries)
        {
            string name = ChatExport.EntryName(entry);
            var id = ExportFileId.Match(name);
            if (id.Success)
                entries.TryAdd(id.Value, entry);
        }
    }

    public int Copied { get; private set; }
    public int Missing { get; private set; }

    public async Task<string> LinkAsync(string id, string? name, CancellationToken cancellationToken)
    {
        if (!savedAssets.TryGetValue(id, out string? fileName))
        {
            if (entries.TryGetValue(id, out var entry))
            {
                fileName = await SaveAsync(entry, name, cancellationToken);
                Copied++;
            }
            else
            {
                Missing++;
            }
            savedAssets.Add(id, fileName);
        }

        string label = ChatExport.EscapeInline(ChatExport.NormalizeTitle(name ?? fileName ?? id));
        if (fileName is null)
            return $"附件未找到（{label}）";

        string extension = Path.GetExtension(fileName).ToLowerInvariant();
        string link = $"[{label}](../附件/{Uri.EscapeDataString(fileName)})";
        return extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" ? "!" + link : link;
    }

    private async Task<string> SaveAsync(ZipArchiveEntry entry, string? originalName, CancellationToken cancellationToken)
    {
        string label = string.IsNullOrWhiteSpace(originalName) ? ChatExport.EntryName(entry) : originalName;
        string safeName = ChatExport.SafeFileName(label, int.MaxValue);
        string extension = Path.GetExtension(safeName);
        if (extension.Length > 12)
            extension = "";
        string stem = extension.Length > 0 ? safeName[..^extension.Length] : safeName;

        using var input = entry.Open();
        byte[] header = new byte[16];
        int headerLength = await input.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellationToken);
        if (extension.Length == 0 || extension.Equals(".dat", StringComparison.OrdinalIgnoreCase))
            extension = DetectExtension(header.AsSpan(0, headerLength)) ?? ".dat";

        Directory.CreateDirectory(folder);
        string fileName = $"{(Copied + 1).ToString("D5", CultureInfo.InvariantCulture)} {ChatExport.SafeFileName(stem, 75)}{extension}";
        await using var output = new FileStream(Path.Combine(folder, fileName), FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 65536, FileOptions.Asynchronous);
        await output.WriteAsync(header.AsMemory(0, headerLength), cancellationToken);
        await input.CopyToAsync(output, cancellationToken);
        return fileName;
    }

    private static string? DetectExtension(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
            return ".png";
        if (bytes.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF }))
            return ".jpg";
        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8))
            return ".gif";
        if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8))
            return ".webp";
        if (bytes.StartsWith("%PDF-"u8))
            return ".pdf";
        return null;
    }
}
