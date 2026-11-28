using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Bookmarks;

// Импорт паролей из CSV Google/Chrome: name,url,username,password,note
public static class GoogleImport
{
    public class Entry
    {
        public string Name = "", Url = "", User = "", Pass = "";
    }

    public static List<List<string>> ParseCsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var sb = new StringBuilder();
        bool quoted = false, any = false;
        if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i++; }
                    else quoted = false;
                }
                else sb.Append(c);
            }
            else if (c == '"') { quoted = true; any = true; }
            else if (c == ',') { row.Add(sb.ToString()); sb.Clear(); any = true; }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                if (any || sb.Length > 0) { row.Add(sb.ToString()); rows.Add(row); }
                row = new List<string>();
                sb.Clear();
                any = false;
            }
            else { sb.Append(c); any = true; }
        }
        if (any || sb.Length > 0) { row.Add(sb.ToString()); rows.Add(row); }
        return rows;
    }

    static string Host(string url)
    {
        var u = url.Contains("://") ? url : "https://" + url;
        return Uri.TryCreate(u, UriKind.Absolute, out var x) && x.Host.Length > 0 ? x.Host : url;
    }

    // Возвращает записи и число пропущенных (пустых) строк. note игнорируется.
    public static (List<Entry> Entries, int Skipped) Read(string text)
    {
        var recs = ParseCsv(text);
        if (recs.Count == 0) throw new FormatException("файл пустой");
        var head = recs[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
        int iName = head.IndexOf("name"), iUrl = head.IndexOf("url"), iUser = head.IndexOf("username"), iPass = head.IndexOf("password");
        if (iPass < 0 || (iName < 0 && iUrl < 0))
            throw new FormatException("не похоже на экспорт паролей Google: нужны колонки name, url, username, password");

        string Get(List<string> r, int i) => i >= 0 && i < r.Count ? r[i].Trim() : "";
        var res = new List<Entry>();
        int skipped = 0;
        foreach (var r in recs.Skip(1))
        {
            var e = new Entry { Name = Get(r, iName), Url = Get(r, iUrl), User = Get(r, iUser), Pass = r.Count > iPass ? r[iPass] : "" };
            if (e.User.Length == 0 && e.Pass.Length == 0) { skipped++; continue; }
            if (e.Name.Length == 0) e.Name = e.Url.Length > 0 ? Host(e.Url) : "Без названия";
            res.Add(e);
        }
        return (res, skipped);
    }
}
