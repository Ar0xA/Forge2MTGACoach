using System.Text.Json;
using System.Text.Json.Serialization;

sealed record BrowserState(string Session, long Seq, int[] Local, WebPlayer[] Players, int Turn,
    string Phase, int? Active, bool Waiting, StackItem[]? Stack);
sealed record StackItem(int Id, int? Source, int? Player);
sealed record CommanderStat(int Id, int Amount);
sealed record WebPlayer(int Id, string Name, int Life, Dictionary<string,int> Mana, int Hand, int Library,
    bool Priority, Dictionary<string,int> Counters, Dictionary<string,WebCard[]> Cards,
    CommanderStat[] CommanderDamage, CommanderStat[] CommanderCasts);
sealed record WebCard(int Id, string Name, int? Owner, int? Controller, bool Tapped, int Damage,
    int? Power, int? Toughness, bool Commander, bool Attacking, bool Blocking, Dictionary<string,int> Counters,
    string? Text = null, string? Type = null, string? Cost = null);

sealed class WebGame
{
    static readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web)
        { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    static readonly Dictionary<string,string> colors = new()
    {
        ["1"]="White", ["2"]="Blue", ["4"]="Black", ["8"]="Red", ["16"]="Green", ["32"]="Colorless"
    };
    static readonly Dictionary<string,(string Phase,string Step)> phases = new()
    {
        ["UNTAP"]=("Beginning","Untap"), ["UPKEEP"]=("Beginning","Upkeep"), ["DRAW"]=("Beginning","Draw"),
        ["MAIN1"]=("Main1",""), ["MAIN2"]=("Main2",""), ["COMBAT_BEGIN"]=("Combat","BeginCombat"),
        ["COMBAT_DECLARE_ATTACKERS"]=("Combat","DeclareAttack"), ["COMBAT_DECLARE_BLOCKERS"]=("Combat","DeclareBlock"),
        ["COMBAT_FIRST_STRIKE_DAMAGE"]=("Combat","CombatDamage"), ["COMBAT_DAMAGE"]=("Combat","CombatDamage"),
        ["COMBAT_END"]=("Combat","EndCombat"), ["END_OF_TURN"]=("Ending","End"), ["CLEANUP"]=("Ending","Cleanup")
    };
    static readonly string[] zones = ["Hand","Library","Graveyard","Command","Battlefield","Exile","Stack"];
    int sequence;
    string session = "";
    public string LocalName { get; private set; } = "";
    public string Details { get; private set; } = "";
    public int Unmapped { get; private set; }
    public int Records { get; private set; }

    public string? Convert(BrowserState state, string expectedName)
    {
        if (state.Players is not { Length: >= 2 and <= 8 } || state.Local is not { Length: 1 })
            throw new InvalidDataException("Waiting for one local player in a Forge match.");
        if (state.Players.Any(p => p == null)) throw new InvalidDataException("Invalid player entry.");
        var seats = state.Players.Select((p,i) => (p.Id, Seat:i+1)).ToDictionary(x => x.Id,x => x.Seat);
        int Seat(int? key) => key.HasValue ? seats.GetValueOrDefault(key.Value) : 0;
        int local = Seat(state.Local[0]);
        if (local == 0) throw new InvalidDataException("Local player is missing from this game.");
        LocalName = state.Players[local-1].Name;
        if (string.IsNullOrWhiteSpace(LocalName)) throw new InvalidDataException("Waiting for Forge player identity.");
        if (expectedName.Length > 0 && LocalName != expectedName)
            throw new InvalidDataException($"Forge identifies you as {LocalName}. Check your player name.");
        foreach (var player in state.Players)
        {
            if (player.Cards == null || player.Cards.Values.Any(zone => zone == null ||
                zone.Any(card => card == null || card.Name == null || card.Counters == null)))
                throw new InvalidDataException($"Missing or invalid card data for {player.Name}.");
            if (player.CommanderDamage == null || player.CommanderCasts == null ||
                player.CommanderDamage.Any(entry => entry == null) || player.CommanderCasts.Any(entry => entry == null))
                throw new InvalidDataException($"Missing Commander information for {player.Name}.");
        }
        if (state.Stack?.Any(item => item == null) == true || state.Phase == null)
            throw new InvalidDataException("Missing phase or stack entry.");
        if (state.Session != session)
        {
            session = state.Session;
            sequence = 0;
        }

        var players = new List<object>();
        var objects = new List<object>();
        var zonesOut = new List<object>();
        var summary = new List<string>();
        var zoneIds = new Dictionary<(string,int),List<int>>();
        var missing = new HashSet<string>();
        var mapped = new HashSet<string>();
        int Resolve(WebCard card)
        {
            int id = ForgeCards.Resolve(card);
            if (!ForgeCards.Available(id)) missing.Add(card.Name);
            else if (id >= 0x40000000) mapped.Add(card.Name);
            return id;
        }
        int Instance(int key) => checked(key + 1000);
        foreach (var p in state.Players)
        {
            int seat = seats[p.Id];
            if (p.Name == null || p.Cards == null || p.Mana == null || p.CommanderDamage == null || p.CommanderCasts == null) throw new InvalidDataException("Incomplete player data.");
            if (p.Hand is <0 or >10000 || p.Library is <0 or >10000)
                throw new InvalidDataException("Invalid Forge hand or library size.");
            var mana = p.Mana.Where(m => colors.ContainsKey(m.Key) && m.Value > 0)
                .Select(m => new { color = "ManaColor_" + colors[m.Key], count = m.Value }).ToArray();
            players.Add(new { systemSeatNumber = seat, lifeTotal = p.Life, name = p.Name, manaPool = mana,
                counters = p.Counters, commanderDamage = p.CommanderDamage, commanderCasts = p.CommanderCasts });
            string pool = string.Join(" ",mana.Select(m => $"{m.count} {m.color[10..]}"));
            string damage = string.Join(", ", p.CommanderDamage.Select(d => $"#{d.Id} × {d.Amount}"));
            if (damage.Length > 0) summary.Add("Commander damage received  " + damage);
            summary.Add($"{p.Name}   •   Life {p.Life}   •   Hand {p.Hand}   •   Mana {(pool.Length == 0 ? "0" : pool)}");
            for (int i = 0; i < zones.Length; i++)
            {
                string zone = zones[i];
                bool shared = zone is "Battlefield" or "Exile" or "Stack";
                int owner = shared ? 0 : seat;
                int zoneId = 10 + i * 10 + owner;
                if (!zoneIds.TryGetValue((zone,owner), out var ids))
                {
                    zoneIds[(zone,owner)] = ids = [];
                    zonesOut.Add(new { zoneId, type = "ZoneType_" + zone, ownerSeatId = owner, objectInstanceIds = ids });
                }
                if (zone == "Library" || (zone == "Hand" && seat != local))
                {
                    int count = zone == "Library" ? p.Library : p.Hand;
                    for (int n = 0; n < count; n++) ids.Add(50000000 + zoneId * 10000 + n);
                    continue;
                }
                var cards = p.Cards.GetValueOrDefault(zone) ?? [];
                foreach (var card in cards)
                {
                    int instanceId = Instance(card.Id);
                    ids.Add(instanceId);
                    if (string.IsNullOrEmpty(card.Name)) continue;
                    int grpId = Resolve(card);
                    int controller = Seat(card.Controller);
                    int original = Seat(card.Owner);
                    objects.Add(new { instanceId, grpId, zoneId, name = card.Name,
                        ownerSeatId = original > 0 ? original : seat, controllerSeatId = controller > 0 ? controller : seat,
                        type = "GameObjectType_Card", visibility = zone == "Hand" ? "Visibility_Private" : "Visibility_Public",
                        viewers = zone == "Hand" ? new[] { local } : seats.Values.ToArray(),
                        isTapped = card.Tapped, damage = card.Damage, power = card.Power, toughness = card.Toughness,
                        isCommander = card.Commander, isAttacking = card.Attacking, isBlocking = card.Blocking,
                        counters = card.Counters.Select(c => new { type = c.Key, count = c.Value }) });
                }
                if (cards.Length > 0 && (zone is "Battlefield" or "Command" || zone == "Hand" && seat == local))
                    summary.Add($"  {zone}  " + string.Join(", ",cards.Select(c => (c.Name.Length == 0 ? "Hidden" : c.Name) + (c.Tapped ? " (tapped)" : ""))));
            }
        }
        foreach (var item in state.Stack ?? [])
        {
            if (!item.Source.HasValue) continue;
            var source = state.Players.SelectMany(p => p.Cards.Values).SelectMany(cards => cards)
                .FirstOrDefault(c => c.Id == item.Source);
            if (source == null || string.IsNullOrEmpty(source.Name)) continue;
            int instanceId = Instance(item.Id);
            zoneIds[("Stack", 0)].Add(instanceId);
            objects.Add(new { instanceId, grpId = Resolve(source), zoneId = 70,
                type = "GameObjectType_Ability", sourceId = Instance(source.Id), controllerSeatId = Seat(item.Player) });
        }
        var phase = phases.GetValueOrDefault(state.Phase, ("",""));
        var info = new { turnNumber = state.Turn, activePlayer = Seat(state.Active),
            priorityPlayer = Seat(state.Players.FirstOrDefault(p => p.Priority)?.Id),
            phase = phase.Item1.Length > 0 ? "Phase_" + phase.Item1 : "",
            step = phase.Item2.Length > 0 ? "Step_" + phase.Item2 : "" };
        var game = new
        {
            type = "GameStateType_Full", gameStateId = ++sequence, turnInfo = info,
            players, zones = zonesOut, gameObjects = objects
        };
        Unmapped = missing.Count;
        if (mapped.Count > 0) summary.Add("Coach lookup via Forge  •  " + string.Join(", ", mapped));
        if (missing.Count > 0) summary.Add("Launch Coach here for local card lookup  •  " + string.Join(", ",missing));
        Details = $"Turn {state.Turn}  •  {state.Phase}\n" + string.Join("\n", summary);
        Records++;
        var message = new { type = "GREMessageType_GameStateMessage", systemSeatIds = new[] { local }, gameStateMessage = game };
        return $"[UnityCrossThreadLogger]{DateTime.Now:HH:mm:ss.fff} GreToClientEvent " +
            JsonSerializer.Serialize(new { greToClientEvent = new { greToClientMessages = new[] { message } } }, json);
    }
}
