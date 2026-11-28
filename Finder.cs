using System;
using System.Collections.Generic;
using System.Linq;

namespace Bookmarks;

// Поиск: все слова должны найтись (в любом порядке), каждое слово пробуется и как есть,
// и как набранное в другой раскладке. Вес: название > ручные алиасы > алиасы от нейросети
// > описание > папка (её имя и алиасы).
public static class Finder
{
    const string Ru = "йцукенгшщзхъфывапролджэячсмитьбю";
    const string En = "qwertyuiop[]asdfghjkl;'zxcvbnm,.";

    static string Norm(string s) => s.ToLowerInvariant().Replace('ё', 'е');

    static string Swap(string s)
    {
        var a = s.ToCharArray();
        for (int i = 0; i < a.Length; i++)
        {
            int r = Ru.IndexOf(a[i]);
            if (r >= 0) { a[i] = En[r]; continue; }
            int e = En.IndexOf(a[i]);
            if (e >= 0) a[i] = Ru[e];
        }
        return new string(a);
    }

    public static string[][] Terms(string q) =>
        Norm(q).Split(' ', StringSplitOptions.RemoveEmptyEntries)
               .Select(t => new[] { t, Swap(t) }.Distinct().ToArray())
               .ToArray();

    static int Score(string field, string v, int exact, int start, int word, int any)
    {
        if (field.Length == 0) return 0;
        if (field == v) return exact;
        if (field.StartsWith(v, StringComparison.Ordinal)) return start;
        int idx = field.IndexOf(v, StringComparison.Ordinal);
        if (idx < 0) return 0;
        return char.IsLetterOrDigit(field[idx - 1]) ? any : word;
    }

    static List<string> Norms(IEnumerable<string> list) => list.Select(Norm).Where(x => x.Length > 0).ToList();

    // Алиасы всех папок на пути записи (включая её собственную)
    static List<string> FolderAliases(Item i, IReadOnlyDictionary<(string, string), FolderEntry> map)
    {
        var res = new List<string>();
        string cur = "";
        foreach (var part in i.Folder.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            cur = cur.Length == 0 ? part : cur + "/" + part;
            if (map.TryGetValue((i.Tab, cur), out var f))
            {
                res.AddRange(Norms(f.Aliases));
                res.AddRange(Norms(f.AutoAliases));
            }
        }
        return res;
    }

    public static int ScoreItem(Item i, string[][] terms, IReadOnlyDictionary<(string, string), FolderEntry> folders)
    {
        var name = Norm(i.Name);
        var desc = Norm(i.Description);
        var path = Norm(i.Folder);
        var last = i.Folder.Length > 0 ? Norm(Vault.NameOf(i.Folder)) : "";
        var tab = Norm(i.Tab);
        var own = Norms(i.Aliases);
        var auto = Norms(i.AutoAliases);
        var folderAl = FolderAliases(i, folders);

        int total = 0;
        foreach (var variants in terms)
        {
            int best = 0;
            foreach (var v in variants)
            {
                best = Math.Max(best, Score(name, v, 100, 85, 75, 60));
                foreach (var a in own) best = Math.Max(best, Score(a, v, 95, 80, 70, 55));
                foreach (var a in auto) best = Math.Max(best, Score(a, v, 90, 75, 65, 50));
                best = Math.Max(best, Score(desc, v, 50, 45, 42, 38));
                best = Math.Max(best, Score(last, v, 40, 32, 30, 26));
                foreach (var a in folderAl) best = Math.Max(best, Score(a, v, 30, 28, 26, 22));
                best = Math.Max(best, Score(path, v, 22, 22, 22, 20));
                best = Math.Max(best, Score(tab, v, 10, 10, 10, 8));
            }
            if (best == 0) return 0;
            total += best;
        }
        return total;
    }

    public static int ScoreFolder(FolderEntry f, string[][] terms, IReadOnlyDictionary<(string, string), FolderEntry> folders)
    {
        var name = Norm(Vault.NameOf(f.Path));
        var path = Norm(f.Path);
        var tab = Norm(f.Tab);
        var own = Norms(f.Aliases);
        var auto = Norms(f.AutoAliases);
        var up = new List<string>();
        for (var p = Vault.Parent(f.Path); p.Length > 0; p = Vault.Parent(p))
            if (folders.TryGetValue((f.Tab, p), out var pf)) { up.AddRange(Norms(pf.Aliases)); up.AddRange(Norms(pf.AutoAliases)); }

        int total = 0;
        foreach (var variants in terms)
        {
            int best = 0;
            foreach (var v in variants)
            {
                best = Math.Max(best, Score(name, v, 70, 58, 50, 44));
                foreach (var a in own) best = Math.Max(best, Score(a, v, 66, 54, 46, 40));
                foreach (var a in auto) best = Math.Max(best, Score(a, v, 60, 50, 44, 38));
                best = Math.Max(best, Score(path, v, 30, 30, 30, 28));
                foreach (var a in up) best = Math.Max(best, Score(a, v, 26, 24, 22, 20));
                best = Math.Max(best, Score(tab, v, 8, 8, 8, 6));
            }
            if (best == 0) return 0;
            total += best;
        }
        return total;
    }
}
