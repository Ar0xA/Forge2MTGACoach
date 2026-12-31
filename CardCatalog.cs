using Microsoft.Data.Sqlite;


// Keep Forge object IDs separate from Arena print IDs. Unidentified slots have
// only zone membership. The coach must never look them up as a different card.
static class CardCatalog
{
    static readonly Lazy<Dictionary<string, int>> catalog = new(LoadCards);
    public static int Lookup(string name) => catalog.Value.GetValueOrDefault(name);

    public static string DatabaseStatus { get; private set; } = "";
    static Dictionary<string, int> LoadCards()
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string? database = Environment.GetEnvironmentVariable("MTGA_CARD_DATABASE");
            if (string.IsNullOrEmpty(database))
            {
                foreach (var drive in DriveInfo.GetDrives())
                {
                    if (drive.DriveType != DriveType.Fixed) continue;
                    foreach (string steam in new[] { "SteamLibrary", "Program Files (x86)/Steam", ".steam/steam" })
                    {
                        var raw = Path.Combine(drive.RootDirectory.FullName, steam, "steamapps/common/MTGA/MTGA_Data/Downloads/Raw");
                        if (!Directory.Exists(raw)) continue;
                        database = Directory.GetFiles(raw, "Raw_CardDatabase*.mtga").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                        if (database != null) break;
                    }
                    if (database != null) break;
                }
            }
            if (database == null) throw new FileNotFoundException("Set MTGA_CARD_DATABASE to Arena’s Raw_CardDatabase file for card names.");
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ToString());
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = """
                SELECT l.Loc, MAX(c.GrpId) FROM Cards c
                JOIN Localizations_enUS l ON l.LocId = c.TitleId
                WHERE c.IsToken = 0 AND c.IsPrimaryCard = 1 AND c.IsRebalanced = 0
                GROUP BY l.Loc
                """;
            using var rows = command.ExecuteReader();
            while (rows.Read()) if (!rows.IsDBNull(0)) result[rows.GetString(0)] = rows.GetInt32(1);
        }
        catch (Exception ex) { DatabaseStatus = ex.Message; }
        return result;
    }

}
