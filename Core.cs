using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bookmarks;

public enum ItemType { Link, Text, Secret, Set, Launch }

public class Field
{
    public string Label { get; set; } = "";
    public string Value { get; set; } = "";   // открытый текст, либо base64(nonce|tag|cipher) если Secret
    public bool Secret { get; set; }
}

public class Item
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";   // алиасы и пометки для поиска
    public string Tab { get; set; } = "";
    public string Folder { get; set; } = "";        // путь вида "сервера/prod", пусто = корень вкладки
    public ItemType Type { get; set; }
    public List<Field> Fields { get; set; } = new();
    public bool Pinned { get; set; }
    public int UseCount { get; set; }
    public DateTime? LastUsed { get; set; }
    public List<string> Aliases { get; set; } = new();      // ручные, для поиска
    public List<string> AutoAliases { get; set; } = new();  // от нейросети, заменяются при импорте

    [JsonIgnore]
    public string Glyph => Type switch
    {
        ItemType.Link => "\uE71B",
        ItemType.Text => "\uE8C8",
        ItemType.Secret => "\uE72E",
        ItemType.Set => "\uE8FD",
        ItemType.Launch => "\uE768",
        _ => ""
    };

    // Подпись в списке, если нет описания. Секреты сюда никогда не попадают.
    [JsonIgnore]
    public string Subtitle => Type switch
    {
        ItemType.Link or ItemType.Launch => Fields.FirstOrDefault()?.Value ?? "",
        ItemType.Text => (Fields.FirstOrDefault()?.Value ?? "").Replace('\n', ' '),
        ItemType.Secret => "секрет",
        ItemType.Set => string.Join(", ", Fields.Select(f => f.Label).Where(l => l.Length > 0)),
        _ => ""
    };
}

public class FolderEntry
{
    public string Tab { get; set; } = "";
    public string Path { get; set; } = "";
    public bool Collapsed { get; set; }
    public List<string> Aliases { get; set; } = new();
    public List<string> AutoAliases { get; set; } = new();
}

public class VaultFile
{
    public string? Salt { get; set; }
    public string? Check { get; set; }
    public int LockMinutes { get; set; } = 60;            // сколько ключ живёт в памяти без использования
    public int HomeUsedCount { get; set; } = 4;           // сколько "частых" показывать на главной
    public int HomeRecentCount { get; set; } = 4;         // сколько "недавних" показывать на главной
    public int ClipboardGapMs { get; set; } = 450;        // пауза между значениями группы, чтобы все попали в историю Win+V
    public List<string> Tabs { get; set; } = new();
    public string LastTab { get; set; } = "";
    public List<FolderEntry> Folders { get; set; } = new();
    public List<Item> Items { get; set; } = new();
}

public class Vault
{
    static readonly string Dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Bookmarks");
    static readonly string FilePath = System.IO.Path.Combine(Dir, "vault.json");
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public VaultFile Data { get; private set; } = new();
    public int Version { get; private set; }   // растёт при каждом сохранении: окна понимают, что список устарел
    byte[]? _key;
    DateTime _expires;

    public const string HomeName = "Главная"; // виртуальная вкладка, в Data.Tabs её нет

    public Vault()
    {
        if (File.Exists(FilePath))
            Data = JsonSerializer.Deserialize<VaultFile>(File.ReadAllText(FilePath), Opts) ?? new();

        // миграция со старого формата (без вкладок)
        if (Data.LockMinutes == 15) Data.LockMinutes = 60; // старый дефолт
        if (Data.Tabs.Count == 0) Data.Tabs.Add("Общее");
        if (Data.Tabs.Contains(HomeName))
        {
            var n = "Общее";
            for (int k = 2; Data.Tabs.Contains(n); k++) n = "Общее " + k;
            RenameTab(HomeName, n);
        }
        if (Data.LastTab != "" && !Data.Tabs.Contains(Data.LastTab)) Data.LastTab = ""; // "" = главная
        foreach (var i in Data.Items)
        {
            if (string.IsNullOrEmpty(i.Tab) || !Data.Tabs.Contains(i.Tab)) i.Tab = Data.Tabs[0];
            i.Folder = Normalize(i.Folder);
            EnsureFolder(i.Tab, i.Folder);
        }
        // папки из удалённых/переименованных вкладок: записи из них уже перенесены выше, сами папки - мусор
        Data.Folders.RemoveAll(f => !Data.Tabs.Contains(f.Tab));
        // главная стала компактнее: старый дефолт 8 -> 4
        if (Data.HomeUsedCount == 8) Data.HomeUsedCount = 4;
        if (Data.HomeRecentCount == 8) Data.HomeRecentCount = 4;
        if (Data.ClipboardGapMs < 450) Data.ClipboardGapMs = 450; // 250 мс история Win+V иногда не успевала прочитать
    }

    // ---------- папки и вкладки ----------
    public static string Parent(string path) { int i = path.LastIndexOf('/'); return i < 0 ? "" : path[..i]; }
    public static string NameOf(string path) => path[(path.LastIndexOf('/') + 1)..];
    public static string Normalize(string path) =>
        string.Join('/', path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    public FolderEntry? FindFolder(string tab, string path) => Data.Folders.FirstOrDefault(f => f.Tab == tab && f.Path == path);

    public void EnsureFolder(string tab, string path)
    {
        path = Normalize(path);
        if (path.Length == 0) return;
        string cur = "";
        foreach (var part in path.Split('/'))
        {
            cur = cur.Length == 0 ? part : cur + "/" + part;
            if (FindFolder(tab, cur) == null) Data.Folders.Add(new FolderEntry { Tab = tab, Path = cur });
        }
    }

    public int CountIn(string tab, string path) =>
        Data.Items.Count(i => i.Tab == tab && (i.Folder == path || i.Folder.StartsWith(path + "/")));

    public bool RenameFolder(string tab, string path, string newName)
    {
        newName = newName.Replace("/", "-").Trim();
        if (newName.Length == 0) return false;
        var parent = Parent(path);
        var np = parent.Length == 0 ? newName : parent + "/" + newName;
        if (np == path) return true;
        if (FindFolder(tab, np) != null) return false;
        string Remap(string p) => p == path ? np : p.StartsWith(path + "/") ? np + p[path.Length..] : p;
        foreach (var f in Data.Folders.Where(f => f.Tab == tab)) f.Path = Remap(f.Path);
        foreach (var i in Data.Items.Where(i => i.Tab == tab)) i.Folder = Remap(i.Folder);
        return true;
    }

    public void DeleteFolder(string tab, string path)
    {
        bool In(string p) => p == path || p.StartsWith(path + "/");
        Data.Folders.RemoveAll(f => f.Tab == tab && In(f.Path));
        Data.Items.RemoveAll(i => i.Tab == tab && In(i.Folder));
    }

    public bool MoveTab(string name, int dir)
    {
        int i = Data.Tabs.IndexOf(name), j = i + dir;
        if (i < 0 || j < 0 || j >= Data.Tabs.Count) return false;
        (Data.Tabs[i], Data.Tabs[j]) = (Data.Tabs[j], Data.Tabs[i]);
        return true;
    }

    // ---------- копирование / вставка записей и папок ----------
    public static Item CloneItem(Item i) => new()
    {
        Name = i.Name, Description = i.Description, Tab = i.Tab, Folder = i.Folder, Type = i.Type,
        Fields = i.Fields.Select(f => new Field { Label = f.Label, Value = f.Value, Secret = f.Secret }).ToList(),
        Aliases = new List<string>(i.Aliases), AutoAliases = new List<string>(i.AutoAliases)
    };

    string UniqueName(Item c)
    {
        bool Taken(string n) => Data.Items.Any(i => i.Tab == c.Tab && i.Folder == c.Folder && i.Name == n);
        if (!Taken(c.Name)) return c.Name;
        for (int k = 1; ; k++)
        {
            var n = c.Name + (k == 1 ? " (копия)" : $" (копия {k})");
            if (!Taken(n)) return n;
        }
    }

    public Item PasteItem(Item src, bool cut, string tab, string folder)
    {
        folder = Normalize(folder);
        EnsureFolder(tab, folder);
        if (cut) { src.Tab = tab; src.Folder = folder; return src; }
        var c = CloneItem(src);
        c.Tab = tab;
        c.Folder = folder;
        c.Name = UniqueName(c);
        Data.Items.Add(c);
        return c;
    }

    // Возвращает новый путь папки или null (причина в error)
    public string? PasteFolder(string srcTab, string srcPath, bool cut, string destTab, string destParent, out string error)
    {
        error = "";
        destParent = Normalize(destParent);
        if (FindFolder(srcTab, srcPath) == null) { error = "Папка уже удалена"; return null; }
        if (srcTab == destTab && (destParent == srcPath || destParent.StartsWith(srcPath + "/")))
        { error = "Нельзя вставить папку в саму себя"; return null; }

        string Join(string parent, string n) => parent.Length == 0 ? n : parent + "/" + n;
        var name = NameOf(srcPath);
        var newPath = Join(destParent, name);
        if (cut && srcTab == destTab && newPath == srcPath) return srcPath; // уже на месте
        if (FindFolder(destTab, newPath) != null)
        {
            if (cut) { error = "Такая папка уже есть"; return null; }
            for (int k = 1; FindFolder(destTab, newPath) != null; k++)
                newPath = Join(destParent, name + (k == 1 ? " (копия)" : $" (копия {k})"));
        }

        EnsureFolder(destTab, destParent);
        bool In(string p) => p == srcPath || p.StartsWith(srcPath + "/");
        string Remap(string p) => newPath + p[srcPath.Length..];
        var folders = Data.Folders.Where(f => f.Tab == srcTab && In(f.Path)).ToList();
        var items = Data.Items.Where(i => i.Tab == srcTab && In(i.Folder)).ToList();
        if (cut)
        {
            foreach (var f in folders) { f.Path = Remap(f.Path); f.Tab = destTab; }
            foreach (var i in items) { i.Folder = Remap(i.Folder); i.Tab = destTab; }
        }
        else
        {
            foreach (var f in folders)
                Data.Folders.Add(new FolderEntry
                {
                    Tab = destTab, Path = Remap(f.Path), Collapsed = f.Collapsed,
                    Aliases = new List<string>(f.Aliases), AutoAliases = new List<string>(f.AutoAliases)
                });
            foreach (var i in items)
            {
                var c = CloneItem(i);
                c.Tab = destTab;
                c.Folder = Remap(i.Folder);
                Data.Items.Add(c);
            }
        }
        return newPath;
    }

    public bool AddTab(string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name == HomeName || Data.Tabs.Contains(name)) return false;
        Data.Tabs.Add(name);
        return true;
    }

    public bool RenameTab(string old, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name == HomeName || (name != old && Data.Tabs.Contains(name)) || !Data.Tabs.Contains(old)) return false;
        Data.Tabs[Data.Tabs.IndexOf(old)] = name;
        foreach (var i in Data.Items.Where(i => i.Tab == old)) i.Tab = name;
        foreach (var f in Data.Folders.Where(f => f.Tab == old)) f.Tab = name;
        if (Data.LastTab == old) Data.LastTab = name;
        return true;
    }

    public void DeleteTab(string name)
    {
        if (Data.Tabs.Count <= 1) return;
        Data.Tabs.Remove(name);
        Data.Items.RemoveAll(i => i.Tab == name);
        Data.Folders.RemoveAll(f => f.Tab == name);
        if (Data.LastTab == name) Data.LastTab = "";
    }

    public void MarkUsed(Item it)
    {
        it.UseCount++;
        it.LastUsed = DateTime.UtcNow;
    }

    // ---------- шифрование ----------
    public bool HasMaster => Data.Salt != null;

    public bool IsUnlocked
    {
        get
        {
            if (_key != null && DateTime.UtcNow > _expires) Lock();
            return _key != null;
        }
    }

    public void Lock()
    {
        if (_key != null) CryptographicOperations.ZeroMemory(_key);
        _key = null;
    }

    void Touch() => _expires = DateTime.UtcNow.AddMinutes(Data.LockMinutes);

    static byte[] Derive(string pw, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pw), salt, 300_000, HashAlgorithmName.SHA256, 32);

    public void SetupMaster(string pw)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        Data.Salt = Convert.ToBase64String(salt);
        _key = Derive(pw, salt);
        Touch();
        Data.Check = Encrypt("ok");
        Save();
    }

    // Проверка пароля без побочных эффектов: можно звать из фонового потока
    public byte[]? Verify(string pw)
    {
        var k = Derive(pw, Convert.FromBase64String(Data.Salt!));
        try { if (Decrypt(Data.Check!, k) != "ok") return null; }
        catch (CryptographicException) { return null; }
        return k;
    }

    public void Accept(byte[] key)
    {
        Lock();
        _key = key;
        Touch();
    }

    public bool TryUnlock(string pw)
    {
        var k = Verify(pw);
        if (k == null) return false;
        Accept(k);
        return true;
    }

    string Encrypt(string plain) => Encrypt(plain, _key ?? throw new InvalidOperationException("Секреты заблокированы"));

    static string Encrypt(string plain, byte[] key)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var data = Encoding.UTF8.GetBytes(plain);
        var cipher = new byte[data.Length];
        var tag = new byte[16];
        using var gcm = new AesGcm(key, 16);
        gcm.Encrypt(nonce, data, cipher, tag);
        return Convert.ToBase64String(nonce.Concat(tag).Concat(cipher).ToArray());
    }

    static string Decrypt(string b64, byte[] key)
    {
        var all = Convert.FromBase64String(b64);
        var nonce = all[..12];
        var tag = all[12..28];
        var cipher = all[28..];
        var plain = new byte[cipher.Length];
        using var gcm = new AesGcm(key, 16);
        gcm.Decrypt(nonce, cipher, tag, plain);
        return Encoding.UTF8.GetString(plain);
    }

    public string Seal(string plain) { Touch(); return Encrypt(plain); }

    public string Reveal(Field f)
    {
        if (!f.Secret) return f.Value;
        if (!IsUnlocked) throw new InvalidOperationException("Секреты заблокированы");
        Touch();
        return Decrypt(f.Value, _key!);
    }

    // ---------- смена и сброс мастер-пароля ----------
    public static string DataDir => Dir;

    void Backup()
    {
        if (File.Exists(FilePath)) File.Copy(FilePath, FilePath + ".bak", true);
    }

    // Всё пересчитывается заранее: если что-то пойдёт не так, файл не пострадает
    public bool ChangeMaster(string oldPw, string newPw)
    {
        if (Data.Salt == null) return false;
        var oldKey = Derive(oldPw, Convert.FromBase64String(Data.Salt));
        try { if (Decrypt(Data.Check!, oldKey) != "ok") return false; }
        catch (CryptographicException) { return false; }

        var fields = Data.Items.SelectMany(i => i.Fields).Where(f => f.Secret).ToList();
        var newSalt = RandomNumberGenerator.GetBytes(16);
        var newKey = Derive(newPw, newSalt);
        var oldValues = fields.Select(f => f.Value).ToList();
        var newValues = fields.Select(f => Encrypt(Decrypt(f.Value, oldKey), newKey)).ToList();
        var newCheck = Encrypt("ok", newKey);
        var (oldSalt, oldCheck) = (Data.Salt, Data.Check);

        Backup();
        try
        {
            for (int i = 0; i < fields.Count; i++) fields[i].Value = newValues[i];
            Data.Salt = Convert.ToBase64String(newSalt);
            Data.Check = newCheck;
            Save();
        }
        catch
        {
            for (int i = 0; i < fields.Count; i++) fields[i].Value = oldValues[i];
            Data.Salt = oldSalt;
            Data.Check = oldCheck;
            throw;
        }
        Lock();
        _key = newKey;
        Touch();
        CryptographicOperations.ZeroMemory(oldKey);
        return true;
    }

    public (int Fields, int Items) SecretStats()
    {
        var items = Data.Items.Where(i => i.Fields.Any(f => f.Secret)).ToList();
        return (items.Sum(i => i.Fields.Count(f => f.Secret)), items.Count);
    }

    // Забыл пароль: секретные значения удаляются, всё остальное остаётся
    public void ResetSecrets()
    {
        Backup();
        foreach (var i in Data.Items) i.Fields.RemoveAll(f => f.Secret);
        Data.Items.RemoveAll(i => i.Fields.Count == 0);
        Data.Salt = null;
        Data.Check = null;
        Lock();
        Save();
    }

    // ---------- алиасы ----------
    public static List<string> ParseAliases(string s) =>
        s.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
         .Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();

    public static string JoinAliases(IEnumerable<string> a) => string.Join(", ", a);

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Data, Opts));
        File.Move(tmp, FilePath, true);
        Version++;
    }
}
