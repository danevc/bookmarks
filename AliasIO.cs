using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bookmarks;

public record ExportOptions(bool Links, bool Logins, bool Existing);

public class ExportEntry
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public string? Type { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string Path { get; set; } = "";
    public List<string> Aliases { get; set; } = new();
    public string? Domain { get; set; }
    public List<string>? Logins { get; set; }
}

public class ImportUpdate
{
    public string Label { get; init; } = "";
    public bool IsFolder { get; init; }
    public List<string> Aliases { get; init; } = new();
    public Action<List<string>> Set { get; init; } = _ => { };
}

public class ImportPlan
{
    public int Files, Unknown, Dropped;
    public List<ImportUpdate> Updates { get; } = new();
    public int AliasCount => Updates.Sum(u => u.Aliases.Count);

    public void Apply() { foreach (var u in Updates) u.Set(u.Aliases); }

    public string Summary()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Файлов: {Files}");
        sb.AppendLine($"Будет задано алиасов: {AliasCount} для {Updates.Count} элементов (папок: {Updates.Count(u => u.IsFolder)})");
        if (Unknown > 0) sb.AppendLine($"Неизвестных id (пропущено): {Unknown}");
        if (Dropped > 0) sb.AppendLine($"Некорректных элементов (пропущено): {Dropped}");
        sb.AppendLine();
        foreach (var u in Updates.Take(12))
            sb.AppendLine($"{u.Label}: {string.Join(", ", u.Aliases.Take(8))}{(u.Aliases.Count > 8 ? ", ..." : "")}");
        if (Updates.Count > 12) sb.AppendLine($"... и ещё {Updates.Count - 12}");
        sb.AppendLine();
        sb.Append("Алиасы от нейросети у этих элементов будут заменены. Твои ручные алиасы не трогаются.");
        return sb.ToString();
    }
}

// Экспорт для нейросети и импорт алиасов обратно.
// В экспорт НИКОГДА не попадают значения секретных полей и тексты/команды.
public static class AliasIO
{
    public const string Format = "bookmarks-aliases/1";
    public const int ChunkSize = 120;

    static readonly JsonSerializerOptions Out = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string FolderId(string tab, string path) => "f|" + tab + "|" + path;

    static string TypeName(ItemType t) => t switch
    {
        ItemType.Link => "url", ItemType.Text => "text", ItemType.Secret => "secret",
        ItemType.Set => "values", ItemType.Launch => "run", _ => "text"
    };

    static string? HostOf(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        url = url.Trim();
        if (!url.Contains("://")) url = "https://" + url;
        return Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.Length > 0 ? u.Host : null;
    }

    static bool IsLoginLabel(string label)
    {
        var l = label.ToLowerInvariant();
        return new[] { "login", "user", "логин", "польз", "mail", "почт" }.Any(l.Contains);
    }

    public static List<ExportEntry> BuildEntries(Vault v, ExportOptions o)
    {
        var res = new List<ExportEntry>();
        List<string> Al(List<string> manual, List<string> auto) =>
            o.Existing ? manual.Concat(auto).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList() : new List<string>();

        foreach (var f in v.Data.Folders.OrderBy(f => f.Tab).ThenBy(f => f.Path))
        {
            var parent = Vault.Parent(f.Path);
            res.Add(new ExportEntry
            {
                Id = FolderId(f.Tab, f.Path), Kind = "folder", Name = Vault.NameOf(f.Path),
                Path = f.Tab + (parent.Length > 0 ? "/" + parent : ""), Aliases = Al(f.Aliases, f.AutoAliases)
            });
        }
        foreach (var i in v.Data.Items.OrderBy(i => i.Tab).ThenBy(i => i.Folder).ThenBy(i => i.Name))
        {
            var e = new ExportEntry
            {
                Id = i.Id, Kind = "item", Type = TypeName(i.Type), Name = i.Name,
                Description = i.Description.Length > 0 ? i.Description : null,
                Path = i.Tab + (i.Folder.Length > 0 ? "/" + i.Folder : ""),
                Aliases = Al(i.Aliases, i.AutoAliases)
            };
            if (o.Links && i.Type == ItemType.Link)
            {
                var fld = i.Fields.FirstOrDefault();
                if (fld != null && !fld.Secret) e.Domain = HostOf(fld.Value); // только домен, без пути и параметров
            }
            if (o.Logins && i.Type == ItemType.Set)
            {
                var l = i.Fields.Where(f => !f.Secret && f.Value.Length > 0 && IsLoginLabel(f.Label)).Select(f => f.Value).ToList();
                if (l.Count > 0) e.Logins = l;
            }
            res.Add(e);
        }
        return res;
    }

    public static int PartCount(int n) => Math.Max(1, (n + ChunkSize - 1) / ChunkSize);

    public static string ToJson(IEnumerable<ExportEntry> entries, int part, int parts) =>
        JsonSerializer.Serialize(new { format = Format, part, parts, entries = entries.ToList() }, Out);

    // Пишет один файл или несколько (name-1.json, name-2.json ...). Рядом кладёт alias-prompt.txt
    public static List<string> WriteFiles(string path, List<ExportEntry> entries, bool withPrompt)
    {
        var written = new List<string>();
        int parts = PartCount(entries.Count);
        var dir = System.IO.Path.GetDirectoryName(path) ?? ".";
        var baseName = System.IO.Path.GetFileNameWithoutExtension(path);
        var ext = System.IO.Path.GetExtension(path);
        for (int p = 1; p <= parts; p++)
        {
            var chunk = entries.Skip((p - 1) * ChunkSize).Take(ChunkSize);
            var file = parts == 1 ? path : System.IO.Path.Combine(dir, $"{baseName}-{p}{ext}");
            File.WriteAllText(file, ToJson(chunk, p, parts), new UTF8Encoding(false));
            written.Add(file);
        }
        if (withPrompt)
        {
            var pf = System.IO.Path.Combine(dir, "alias-prompt.txt");
            File.WriteAllText(pf, Prompt(), new UTF8Encoding(false));
            written.Add(pf);
        }
        return written;
    }

    public static string Prompt()
    {
        using var s = typeof(AliasIO).Assembly.GetManifestResourceStream("alias-prompt.txt");
        if (s == null) return "(промпт не найден в сборке)";
        using var r = new StreamReader(s, Encoding.UTF8);
        return r.ReadToEnd();
    }

    // ---------- импорт ----------
    static string? ExtractJson(string text)
    {
        var t = text.Trim();
        int f1 = t.IndexOf("```", StringComparison.Ordinal);
        if (f1 >= 0)
        {
            int nl = t.IndexOf('\n', f1);
            int f2 = t.LastIndexOf("```", StringComparison.Ordinal);
            if (nl >= 0 && f2 > nl) t = t[(nl + 1)..f2];
        }
        int a = t.IndexOf('{'), b = t.LastIndexOf('}');
        if (a >= 0 && b > a) return t[a..(b + 1)];
        a = t.IndexOf('['); b = t.LastIndexOf(']');
        return a >= 0 && b > a ? t[a..(b + 1)] : null;
    }

    static JsonElement? FindArray(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array) return root;
        if (root.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in new[] { "results", "entries", "items" })
            if (root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Array) return p;
        return null;
    }

    static List<string> Clean(JsonElement arr, string name, IEnumerable<string> manual)
    {
        var res = new List<string>();
        var seen = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase) { name };
        foreach (var m in manual) seen.Add(m);
        foreach (var a in arr.EnumerateArray())
        {
            if (a.ValueKind != JsonValueKind.String) continue;
            var s = string.Join(' ', (a.GetString() ?? "").Replace(',', ' ').Replace(';', ' ')
                .Split(' ', StringSplitOptions.RemoveEmptyEntries));
            if (s.Length == 0 || s.Length > 40 || s.Any(char.IsControl)) continue;
            if (seen.Add(s)) res.Add(s);
            if (res.Count >= 15) break;
        }
        return res;
    }

    public static ImportPlan Parse(IEnumerable<string> texts, Vault v)
    {
        var plan = new ImportPlan();
        var items = new Dictionary<string, Item>();
        foreach (var i in v.Data.Items) items.TryAdd(i.Id, i);
        var folders = new Dictionary<string, FolderEntry>();
        foreach (var f in v.Data.Folders) folders.TryAdd(FolderId(f.Tab, f.Path), f);

        foreach (var text in texts)
        {
            plan.Files++;
            var json = ExtractJson(text) ?? throw new FormatException("в файле не найден JSON");
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var arr = FindArray(doc.RootElement) ?? throw new FormatException("не найден массив results");
            foreach (var el in arr.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object ||
                    !el.TryGetProperty("id", out var idp) || idp.ValueKind != JsonValueKind.String ||
                    !el.TryGetProperty("aliases", out var ap) || ap.ValueKind != JsonValueKind.Array)
                { plan.Dropped++; continue; }

                var id = idp.GetString()!;
                if (items.TryGetValue(id, out var it))
                {
                    var list = Clean(ap, it.Name, it.Aliases);
                    if (list.Count > 0) plan.Updates.Add(new ImportUpdate { Label = it.Name, Aliases = list, Set = l => it.AutoAliases = l });
                }
                else if (folders.TryGetValue(id, out var fo))
                {
                    var list = Clean(ap, Vault.NameOf(fo.Path), fo.Aliases);
                    if (list.Count > 0) plan.Updates.Add(new ImportUpdate { Label = "папка " + fo.Path, IsFolder = true, Aliases = list, Set = l => fo.AutoAliases = l });
                }
                else plan.Unknown++;
            }
        }
        return plan;
    }
}
