using Microsoft.Data.Sqlite;
using System.Text.Json;

static void Require(bool ok, string description)
{
    if (!ok) throw new Exception(description);
}

var dir = Directory.CreateTempSubdirectory("forge2coach-check-").FullName;
try
{
    var output = Path.Combine(dir,"Player.log");
    File.WriteAllText(output,"Arena");
    try { using var other = new CoachOutput(output); throw new Exception("Overwrote Arena"); }
    catch (IOException) { Require(File.ReadAllText(output) == "Arena","Output guard"); }
    File.Delete(output);
    using var log = new CoachOutput(output);

    var session = Path.Combine(dir,"private");
    int total = ForgeCards.Prepare(session);
    using var reader = new SqliteConnection(new SqliteConnectionStringBuilder
    {
        DataSource = Directory.GetFiles(session,"*.mtga",SearchOption.AllDirectories).Single(),
        Mode = SqliteOpenMode.ReadOnly, Pooling = false
    }.ToString());
    reader.Open();

    // Open the reader first. Both names are created after all indexes loaded.
    string name = "Test " + Guid.NewGuid().ToString("N");
    var card = new WebCard(41,name,7,7,false,0,2,3,false,false,false,[],
        "Test text.","Creature — Test","{2}{U}");
    var game = new WebGame();
    var players = new[] { 7,12,23,55 }.Select(i => new WebPlayer(i,"Seat "+i,40,[],7,92,false,[],[],[],[])).ToArray();
    var input = new BrowserState(Guid.NewGuid().ToString(),1,[7],players,1,"MAIN1",7,false,[]);
    log.Append(game.Convert(input,"")!);
    players[0].Cards["Hand"] = [card,card with { Id = 42, Name = name+" II" }];
    players[1].Cards["Hand"] = [card with { Id = 99, Name = "Private card" }];
    players[0].Mana["2"] = 3;
    var record = game.Convert(input with { Seq = 2 },"Seat 7")!;
    log.Append(record);
    Require(game.LocalName == "Seat 7" && !record.Contains("Private card"),"Seat identity and opponent privacy");
    int id = ForgeCards.Resolve(card);
    Require(id >= 0x40000000 && id != ForgeCards.Resolve(players[0].Cards["Hand"][1]),"Distinct IDs");
    Require(ForgeCards.Available(id) && record.Contains(id.ToString()),"Published ID");
    using var query = reader.CreateCommand();
    query.CommandText = """
        SELECT n.Loc,t.Loc,a.Loc,c.Power,c.Toughness,c.OldSchoolManaText FROM Cards c
        JOIN Localizations_enUS n ON n.LocId=c.TitleId
        JOIN Localizations_enUS t ON t.LocId=c.TypeTextId
        JOIN Localizations_enUS a ON a.LocId=CAST(substr(c.AbilityIds,3) AS INTEGER)
        WHERE c.GrpId=$id
        """;
    query.Parameters.AddWithValue("$id",id);
    using var rows = query.ExecuteReader();
    Require(rows.Read() && rows.GetString(0)==name && rows.GetString(1)==card.Type &&
        rows.GetString(2)==card.Text && rows.GetString(3)=="2" && rows.GetString(4)=="3"
        && rows.GetString(5)=="o(2)o(U)", "Live database lookup");
    Console.WriteLine($"Passed output protection, local seat, hidden hand, two late cards and lookup. {total} additional IDs indexed.");
}
finally
{
    ForgeCards.End();
    Directory.Delete(dir,true);
}
