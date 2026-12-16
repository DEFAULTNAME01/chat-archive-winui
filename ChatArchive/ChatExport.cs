using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ChatArchive;

internal sealed record ArchiveResult(
    string DirectoryPath, int Conversations, int Attachments, int MissingAttachments, int SkippedRecords);

internal static class ChatExport
{
    private static readonly Regex ConversationFile = new(
        @"^conversations(?:[-_]?[0-9]+)?\.json$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex NestedExport = new(
        @"^Conversations(?:__.+)?\.zip$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

    public static async Task<ArchiveResult> ConvertAsync(string zipPath, string outputParent,
        IProgress<string>? progress, CancellationToken cancellationToken)
    {
        // Stage beside the destination so the completed directory can be moved atomically.
        string stagedPath = Path.Combine(outputParent, $".chat-archive-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagedPath);
        try
        {
            int count = 0;
            int skippedRecords = 0;
            AssetStore assets;
            using (var export = ZipFile.OpenRead(zipPath))
            {
                var directFiles = GetConversationFiles(export);
                if (directFiles.Length > 0)
                {
                    assets = await WriteArchiveAsync(export, directFiles);
                }
                else
                {
                    var nested = export.Entries.Where(entry => NestedExport.IsMatch(EntryName(entry))).ToArray();
                    if (nested.Length != 1)
                        throw new InvalidDataException("没有找到对话 JSON 或单个内层 Conversations ZIP。");

                    progress?.Report("正在读取内层对话 ZIP…");
                    string tempZip = Path.Combine(stagedPath, "input.tmp");
                    using var buffer = new FileStream(tempZip, FileMode.CreateNew, FileAccess.ReadWrite,
                        FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
                    using (var input = nested[0].Open())
                        await input.CopyToAsync(buffer, cancellationToken);
                    buffer.Position = 0;
                    using var inner = new ZipArchive(buffer, ZipArchiveMode.Read, leaveOpen: true);
                    var innerFiles = GetConversationFiles(inner);
                    if (innerFiles.Length == 0)
                        throw new InvalidDataException("内层 Conversations ZIP 中没有找到对话 JSON。");
                    assets = await WriteArchiveAsync(inner, innerFiles);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            string name = $"ChatGPT 归档 {DateTime.Now:yyyy-MM-dd HHmmss}";
            string destination = MoveCompletedArchive(stagedPath, outputParent, name);
            return new ArchiveResult(destination, count, assets.Copied, assets.Missing, skippedRecords);

            async Task<AssetStore> WriteArchiveAsync(ZipArchive zip, ZipArchiveEntry[] files)
            {
                var assetStore = new AssetStore(zip, stagedPath);
                string chatFolder = Path.Combine(stagedPath, "对话");
                Directory.CreateDirectory(chatFolder);
                var seenIds = new HashSet<string>(StringComparer.Ordinal);
                var index = new List<IndexItem>();
                var skippedByFile = new List<(string FileName, int Count)>();
                foreach (var entry in files)
                {
                    progress?.Report($"正在读取 {EntryName(entry)} · 已归档 {count} 段对话");
                    int skippedInFile = 0;
                    try
                    {
                        using var stream = entry.Open();
                        await foreach (var conversation in JsonSerializer.DeserializeAsyncEnumerable<JsonElement>(
                            stream, cancellationToken: cancellationToken))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (Get(conversation, "mapping").ValueKind != JsonValueKind.Object)
                            {
                                skippedInFile++;
                                continue;
                            }

                            string? id = GetText(conversation, "conversation_id") ?? GetText(conversation, "id");
                            if (!string.IsNullOrWhiteSpace(id) && !seenIds.Add(id))
                                continue;

                            string title = NormalizeTitle(GetText(conversation, "title"));
                            var created = ReadTime(conversation, "create_time");
                            int number = ++count;
                            string date = created?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "日期未知";
                            string fileName = $"{number:D5} {date} {SafeFileName(title, 75)}.md";
                            string markdown = await RenderConversationAsync(conversation, title, created,
                                assetStore, cancellationToken);
                            await File.WriteAllTextAsync(Path.Combine(chatFolder, fileName), markdown, cancellationToken);
                            index.Add(new IndexItem(title, fileName, created));
                            if (number % 20 == 0)
                                progress?.Report($"已归档 {number} 段对话…");
                        }
                    }
                    catch (JsonException error)
                    {
                        throw new InvalidDataException($"无法读取“{EntryName(entry)}”中的对话 JSON。", error);
                    }
                    if (skippedInFile > 0)
                    {
                        skippedByFile.Add((EntryName(entry), skippedInFile));
                        skippedRecords += skippedInFile;
                        progress?.Report($"{EntryName(entry)} · 已跳过 {skippedInFile} 条缺少消息映射的记录");
                    }
                }
                if (count == 0)
                    throw new InvalidDataException("找到了对话 JSON，但其中没有可归档的会话记录。");

                await WriteIndexAsync(stagedPath, index, assetStore.Missing, skippedByFile, cancellationToken);
                return assetStore;
            }
        }
        finally
        {
            try
            {
                if (Directory.Exists(stagedPath))
                    Directory.Delete(stagedPath, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static ZipArchiveEntry[] GetConversationFiles(ZipArchive zip) =>
        zip.Entries.Where(entry => ConversationFile.IsMatch(EntryName(entry)))
            .OrderBy(entry => entry.FullName, StringComparer.OrdinalIgnoreCase).ToArray();

    private static string MoveCompletedArchive(string staging, string parent, string name)
    {
        for (int suffix = 1; ; suffix++)
        {
            string destination = Path.Combine(parent, suffix == 1 ? name : $"{name} ({suffix})");
            try
            {
                Directory.Move(staging, destination);
                return destination;
            }
            catch (IOException) when (Directory.Exists(destination) || File.Exists(destination)) { }
        }
    }

    private static async Task<string> RenderConversationAsync(JsonElement conversation, string title,
        DateTimeOffset? created, AssetStore assets, CancellationToken cancellationToken)
    {
        var document = new StringBuilder();
        document.Append("# ").AppendLine(EscapeInline(title)).AppendLine();
        if (created is { } createdAt)
            document.Append("- 创建于 ").AppendLine(FormatTime(createdAt));
        if (ReadTime(conversation, "update_time") is { } updatedAt)
            document.Append("- 更新于 ").AppendLine(FormatTime(updatedAt));
        document.AppendLine();

        int turns = 0;
        foreach (var message in GetActiveMessages(conversation))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? role = GetText(Get(message, "author"), "role");
            var metadata = Get(message, "metadata");
            string? recipient = GetText(message, "recipient");
            if (role is not ("user" or "assistant") || Get(metadata, "is_visually_hidden_from_conversation").ValueKind == JsonValueKind.True
                || (role == "assistant" && recipient is not (null or "" or "all")))
                continue;

            var body = new List<string>();
            var messageAssets = new HashSet<string>(StringComparer.Ordinal);
            var content = Get(message, "content");
            var parts = Get(content, "parts");
            var attachments = Get(metadata, "attachments");
            var attachmentNames = new Dictionary<string, string?>(StringComparer.Ordinal);
            if (attachments.ValueKind == JsonValueKind.Array)
            {
                foreach (var attachment in attachments.EnumerateArray())
                {
                    if (GetText(attachment, "id") is { } id)
                        attachmentNames.TryAdd(id, GetText(attachment, "name"));
                }
            }

            bool hasText = false;
            if (parts.ValueKind == JsonValueKind.Array)
            {
                foreach (var part in parts.EnumerateArray())
                {
                    string? text = part.ValueKind == JsonValueKind.String
                        ? part.GetString()
                        : GetText(part, "text") ?? GetText(part, "transcript");
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        body.Add(text);
                        hasText = true;
                    }
                    if (GetText(part, "asset_pointer") is { } pointer)
                        await AddAssetAsync(pointer);
                }
            }
            if (!hasText && GetText(content, "text") is { } bodyText && !string.IsNullOrWhiteSpace(bodyText))
                body.Add(bodyText);
            if (GetText(content, "asset_pointer") is { } contentPointer)
                await AddAssetAsync(contentPointer);

            foreach (string id in attachmentNames.Keys)
                await AddAssetAsync(id);
            if (body.Count == 0)
                continue;

            turns++;
            document.Append("## ").AppendLine(role == "user" ? "用户" : "ChatGPT").AppendLine();
            document.AppendLine(string.Join("\n\n", body)).AppendLine();

            async Task AddAssetAsync(string pointer)
            {
                string id = pointer[(pointer.LastIndexOf('/') + 1)..];
                if (id.Length == 0 || !messageAssets.Add(id))
                    return;
                body.Add(await assets.LinkAsync(id, attachmentNames.GetValueOrDefault(id), cancellationToken));
            }
        }
        if (turns == 0)
            document.AppendLine("此对话没有可归档的用户或 ChatGPT 消息。");
        return document.ToString();
    }

    private static IEnumerable<JsonElement> GetActiveMessages(JsonElement conversation)
    {
        var nodes = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var node in Get(conversation, "mapping").EnumerateObject())
            nodes.TryAdd(node.Name, node.Value);
        string? current = GetText(conversation, "current_node");
        if (current is null || !nodes.ContainsKey(current))
        {
            var parents = nodes.Values.Select(node => GetText(node, "parent"))
                .ToHashSet(StringComparer.Ordinal);
            current = nodes.Where(node => !parents.Contains(node.Key))
                .OrderByDescending(node => ReadTime(Get(node.Value, "message"), "create_time"))
                .ThenByDescending(node => Get(node.Value, "message").ValueKind == JsonValueKind.Object)
                .Select(node => node.Key).FirstOrDefault();
        }

        var messages = new Stack<JsonElement>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (current != null && visited.Add(current) && nodes.TryGetValue(current, out var node))
        {
            if (Get(node, "message") is { ValueKind: JsonValueKind.Object } message)
                messages.Push(message);
            current = GetText(node, "parent");
        }
        return messages;
    }

    private static async Task WriteIndexAsync(string staging, List<IndexItem> items, int missingAttachments,
        List<(string FileName, int Count)> skippedByFile, CancellationToken cancellationToken)
    {
        await using var index = new StreamWriter(Path.Combine(staging, "索引.md"));
        await index.WriteLineAsync("# ChatGPT 对话归档");
        await index.WriteLineAsync($"\n共 {items.Count} 段对话。归档按对话的当前分支生成。");
        if (missingAttachments > 0)
            await index.WriteLineAsync($"\n有 {missingAttachments} 个附件在对话 ZIP 中无法匹配，原文中已标记。");
        foreach (var (fileName, count) in skippedByFile)
            await index.WriteLineAsync($"\n{EscapeInline(fileName)} 中有 {count} 条记录缺少消息映射，已跳过。");
        await index.WriteLineAsync();
        foreach (var item in items.OrderByDescending(item => item.Created))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string date = item.Created?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "日期未知";
            await index.WriteLineAsync($"- {date} · [{EscapeInline(item.Title)}](对话/{Uri.EscapeDataString(item.FileName)})");
        }
    }

    internal static string EntryName(ZipArchiveEntry entry) =>
        entry.FullName[(Math.Max(entry.FullName.LastIndexOf('/'), entry.FullName.LastIndexOf('\\')) + 1)..];

    internal static string NormalizeTitle(string? title) =>
        string.IsNullOrWhiteSpace(title) ? "未命名对话" : Regex.Replace(title.Trim(), @"\s+", " ");

    internal static string SafeFileName(string name, int limit)
    {
        var result = new StringBuilder();
        foreach (var rune in name.EnumerateRunes())
        {
            if (result.Length + rune.Utf16SequenceLength > limit)
                break;
            if (Rune.IsControl(rune) || (rune.IsAscii && Array.IndexOf(InvalidFileNameChars, (char)rune.Value) >= 0))
                result.Append('_');
            else
                result.Append(rune.ToString());
        }
        string safe = result.ToString().Trim().TrimEnd('.', ' ');
        return safe.Length == 0 ? "未命名" : safe;
    }

    internal static string EscapeInline(string text)
    {
        var escaped = new StringBuilder();
        foreach (char character in text)
        {
            escaped.Append(character switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '\\' or '[' or ']' or '*' or '_' or '~' or '#' or (char)96 => "\\" + character,
                _ => character.ToString()
            });
        }
        return escaped.ToString();
    }

    internal static JsonElement Get(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var property) ? property : default;

    internal static string? GetText(JsonElement value, string key) =>
        Get(value, key) is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;

    private static DateTimeOffset? ReadTime(JsonElement value, string key)
    {
        var raw = Get(value, key);
        if (raw.ValueKind != JsonValueKind.Number || !raw.TryGetDouble(out double seconds)
            || seconds is < -62135596800d or >= 253402300800d)
            return null;
        return DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds * 1000));
    }

    private static string FormatTime(DateTimeOffset date) => date.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);
    private sealed record IndexItem(string Title, string FileName, DateTimeOffset? Created);
}
