using System.Buffers.Binary;
using Microsoft.Data.Sqlite;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

// Coach resolves names and rules through its MTGJSON indexes before consulting Arena.
// These IDs only exist in the private HOME supplied to the launched coach.
static class ForgeCards
{
    sealed record Entry(string name, string oracle_text, string type_line, string mana_cost,
        double cmc, string[] colors, string layout = "normal");
    static readonly Lazy<Dictionary<string,Entry>> library = new(Load);
    static readonly object gate = new();
    static readonly Dictionary<int,string> keys = [];
    static readonly Dictionary<string,int> ids = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<int,Entry> observed = [];
    static readonly Dictionary<int,(int? Power, int? Toughness)> stats = [];
    static HashSet<int> loaded = [];
    static SqliteConnection? live;
    static readonly string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    const string coachData = ".arenamcp";
    public static string Warning { get; private set; } = "";

    static int Key(string name)
    {
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(name.Normalize().ToUpperInvariant()));
        int id = (BinaryPrimitives.ReadInt32LittleEndian(digest) & 0x3fffffff) | 0x40000000;
        // A 30-bit hash alone collides at realistic collection sizes. Resolve
        // collisions deterministically, reserving the same ID for the whole run.
        if (ids.TryGetValue(name, out int known)) return known;
        while (keys.ContainsKey(id)) id = id == int.MaxValue ? 0x40000000 : id + 1;
        keys.Add(id,name);
        ids.Add(name,id);
        return id;
    }

    public static int Resolve(WebCard card)
    {
        if (string.IsNullOrWhiteSpace(card.Name)) return 0;
        int native = CardCatalog.Lookup(card.Name);
        if (native > 0) return native;
        lock (gate)
        {
            if (library.Value.TryGetValue(card.Name,out var existing)) return Key(existing.name);
            string cost = card.Cost ?? "";
            var info = Details(card.Name,card.Text ?? "",card.Type ?? "",cost);
            int id = Key(card.Name);
            if (!observed.TryGetValue(id,out var previous) || (previous.oracle_text, previous.type_line, previous.mana_cost) != (info.oracle_text, info.type_line, info.mana_cost))
            {
                if (previous != null && previous.oracle_text.Length > 0 && info.oracle_text.Length == 0)
                    return id;
                if (live != null) AddLive(id,info,card.Power,card.Toughness);
                observed[id] = info;
                stats[id] = (card.Power,card.Toughness);
            }
            return id;
        }
    }

    public static bool Available(int id)
    {
        lock (gate) return id > 0 && (id < 0x40000000 || loaded.Contains(id));
    }

    public static void End()
    {
        lock (gate)
        {
            live?.Dispose();
            live = null;
            loaded.Clear();
        }
    }

    // The Coach keeps its MTGJSON index in memory, but it queries the card
    // database on a miss. Commit a newly seen card before publishing its ID.
    static void AddLive(int id, Entry e, int? power, int? toughness)
    {
        using var tx = live!.BeginTransaction();
        using var command = live.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            INSERT OR REPLACE INTO Localizations_enUS(LocId,Loc,Formatted)
                VALUES ($id,$name,1),(-$id,$type,1),($textId,$text,1);
            INSERT OR REPLACE INTO Cards
                (GrpId,TitleId,Types,Power,Toughness,Colors,IsToken,ExpansionCode,AbilityIds,
                 Order_Title,TypeTextId,OldSchoolManaText,IsPrimaryCard,IsRebalanced)
                VALUES ($id,$id,'',$power,$toughness,$colors,0,'FRG',$ability,$name,-$id,$mana,1,0);
            """;
        long textId = (long)id + 2147483648L;
        command.Parameters.AddWithValue("$id",id);
        command.Parameters.AddWithValue("$name",e.name);
        command.Parameters.AddWithValue("$type",e.type_line);
        command.Parameters.AddWithValue("$textId",textId);
        command.Parameters.AddWithValue("$text",e.oracle_text);
        command.Parameters.AddWithValue("$ability","0:" + textId);
        command.Parameters.AddWithValue("$power",power?.ToString() ?? "");
        command.Parameters.AddWithValue("$toughness",toughness?.ToString() ?? "");
        command.Parameters.AddWithValue("$colors",string.Join(",",e.colors));
        command.Parameters.AddWithValue("$mana",Regex.Replace(e.mana_cost,@"\{([^}]+)\}","o($1)"));
        command.ExecuteNonQuery();
        tx.Commit();
        loaded.Add(id);
    }

    public static string DatabaseRoot(string profile) => Path.Combine(profile,"ForgeCards");

    static void OpenLive(string profile)
    {
        string path = Path.Combine(DatabaseRoot(profile),"Downloads","Raw");
        Directory.CreateDirectory(path);
        string file = Path.Combine(path,"Raw_CardDatabase_Forge.mtga");
        live = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = file, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false, DefaultTimeout = 2
        }.ToString());
        live.Open();
        using var command = live.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS Localizations_enUS(LocId INTEGER PRIMARY KEY, Loc TEXT, Formatted INTEGER);
            CREATE TABLE IF NOT EXISTS Cards(GrpId INTEGER PRIMARY KEY, TitleId INTEGER, Types TEXT, Power TEXT,
                Toughness TEXT, Colors TEXT, IsToken INTEGER, ExpansionCode TEXT, AbilityIds TEXT, Order_Title TEXT,
                TypeTextId INTEGER, SubtypeTextId INTEGER, OldSchoolManaText TEXT, IsPrimaryCard INTEGER, IsRebalanced INTEGER);
            CREATE TABLE IF NOT EXISTS Abilities(Id INTEGER PRIMARY KEY, TextId INTEGER);
            DELETE FROM Cards;
            DELETE FROM Localizations_enUS;
            """;
        command.ExecuteNonQuery();
    }

    static Entry Details(string name,string text,string type,string cost)
    {
        if (cost == "no cost") cost = "";
        if (!cost.Contains('{'))
            cost = string.Concat(cost.Split(' ',StringSplitOptions.RemoveEmptyEntries).Select(s => "{" + s + "}"));
        var colors = Regex.Matches(cost, "[WUBRG]").Select(m => m.Value).Distinct().ToArray();
        double cmc = 0;
        foreach (Match symbol in Regex.Matches(cost, @"\{([^}]+)\}"))
        {
            string part = symbol.Groups[1].Value.Split('/')[0];
            cmc += int.TryParse(part,out int number) ? number : part is "X" or "Y" or "Z" ? 0 : 1;
        }
        return new Entry(name,text.Replace("\\n","\n"),type.Replace(" - "," — "),cost,cmc,colors);
    }

    static Dictionary<string,Entry> Load()
    {
        var result = new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
        var path = Path.Combine(home,coachData,"mtgjson","name_index.json");
        try
        {
            if (File.Exists(path))
            {
                using var input = File.OpenRead(path);
                var names = JsonSerializer.Deserialize<Dictionary<string,Entry>>(input);
                foreach (var card in names?.Values ?? Enumerable.Empty<Entry>())
                    if (!string.IsNullOrWhiteSpace(card.name)) result[card.name] = card;
            }
        }
        catch (Exception ex) { Warning = $"Could not load Coach’s card index. {ex.Message}"; }

        try
        {
            string? zip = Environment.GetEnvironmentVariable("FORGE_CARD_ZIP");
            if (string.IsNullOrWhiteSpace(zip))
                zip = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed)
                    .SelectMany(d => new[] { "forge", "Games/forge", "games/forge" }
                        .Select(f => Path.Combine(d.RootDirectory.FullName,f,"res","cardsfolder","cardsfolder.zip")))
                    .Append(Path.Combine(home,"Games","forge","res","cardsfolder","cardsfolder.zip"))
                    .FirstOrDefault(File.Exists);
            if (zip == null) Warning = "Set FORGE_CARD_ZIP for additional card definitions. Visible cards use Forge Web details.";
            if (zip != null)
            {
                using var archive = ZipFile.OpenRead(zip);
                foreach (var file in archive.Entries)
                {
                    if (!file.Name.EndsWith(".txt") || file.Length > 1024*1024) continue;
                    using var reader = new StreamReader(file.Open());
                    string name = "", text = "", type = "", cost = "";
                    while (reader.ReadLine() is string line)
                    {
                        if (line == "ALTERNATE") break;
                        if (line.StartsWith("Name:")) name = line[5..].Trim();
                        if (line.StartsWith("Oracle:")) text = line[7..].Trim();
                        if (line.StartsWith("Types:")) type = line[6..].Trim();
                        if (line.StartsWith("ManaCost:")) cost = line[9..].Trim();
                    }
                    if (name.Length > 0 && !result.ContainsKey(name))
                        result[name] = Details(name,text,type,cost);
                }
            }
        }
        catch (Exception ex) { Warning = $"Forge definitions unavailable. {ex.Message}"; }
        return result;
    }

    public static int Prepare(string profile)
    {
        lock (gate)
        {
            End();
            try
            {
                var ready = PrepareIndexes(profile);
                OpenLive(profile);
                loaded = ready;
                foreach (var (id,info) in observed)
                {
                    var pt = stats.GetValueOrDefault(id);
                    AddLive(id,info,pt.Power,pt.Toughness);
                }
                return ready.Count;
            }
            catch { End(); throw; }
        }
    }

    static HashSet<int> PrepareIndexes(string profile)
    {
        var names = new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
        var byId = new Dictionary<int,Entry>();
        foreach (var card in library.Value.Values.OrderBy(c=>c.name,StringComparer.Ordinal))
        {
            if (!names.TryAdd(card.name.ToLowerInvariant(), card)) continue;
            int real = CardCatalog.Lookup(card.name);
            byId[real > 0 ? real : Key(card.name)] = card;
        }
        // Keep both bulk and indexed forms valid if Coach rebuilds an index.
        string root = Path.Combine(profile,coachData);
        string dir = Path.Combine(root,"mtgjson");
        Directory.CreateDirectory(dir);
        string secondary = Path.Combine(root,"cache","scryfall");
        Directory.CreateDirectory(secondary);
        using (var bulkFile = File.Create(Path.Combine(dir,"AtomicCards.json")))
        using (var bulk = new Utf8JsonWriter(bulkFile))
        using (var cache = new StreamWriter(Path.Combine(secondary,"default_cards.json"),false,new UTF8Encoding(false)))
        {
            bulk.WriteStartObject();
            bulk.WriteStartObject("data");
            foreach (var (id,c) in byId)
            {
                bulk.WriteStartArray(c.name);
                JsonSerializer.Serialize(bulk, new { c.name, text = c.oracle_text, type = c.type_line,
                    manaCost = c.mana_cost, manaValue = c.cmc, c.colors, c.layout,
                    identifiers = new { mtgArenaId = id.ToString() } });
                bulk.WriteEndArray();
                cache.WriteLine(JsonSerializer.Serialize(new { arena_id = id, c.name, c.oracle_text, c.type_line,
                    c.mana_cost, c.cmc, c.colors, c.layout }));
            }
            bulk.WriteEndObject();
            bulk.WriteEndObject();
            bulk.Flush();
        }
        CoachSession.WriteJson(Path.Combine(dir,"arena_id_index.json"),byId,true);
        CoachSession.WriteJson(Path.Combine(dir,"name_index.json"),names,true);
        return byId.Keys.Where(id => id >= 0x40000000).ToHashSet();
    }
}
