// WorkshopMapCycle for CS2 (CounterStrikeSharp): map rotation with Workshop and official maps, !rtv, !nominate, !maps, !nextmap.
// Settings: counterstrikesharp/configs/workshop_mapcycle.json (written on the first start).
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Menu;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;

namespace WorkshopMapCycle;

public class MapEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Label { get; set; } = "";
    public bool Official => Id == "";           // ships with the game (csgo/maps/<Name>.vpk)
    public string Cfg { get; set; } = "";       // optional cfg (csgo/cfg/<Cfg>) run on this map only, e.g. AWP-only;
                                                // the game-mode cfg re-runs on every map load, so the next map is back to normal
}

public class CycleConfig
{
    public string Tag { get; set; } = "Maps";
    public List<MapEntry> Maps { get; set; } = new();
    public string DefaultMap { get; set; } = "";          // map Name; empty = first in Maps
    public int IdleMinutes { get; set; } = 10;
    public List<string> IdleMaps { get; set; } = new();     // empty-server rotation (map names); empty = go to DefaultMap
    public bool NoVoteIdle { get; set; } = false;          // match end without votes -> next IdleMaps map
    public int IdleSlotOffset { get; set; } = -1;          // minute offset of the clock slot; -1 = old timing (empty IdleMinutes)
    public int IdleMinEmpty { get; set; } = 10;            // with slots, minutes the server must have been empty
    public int MatchEndDelay { get; set; } = 23;           // seconds after the win panel (must be > VoteSeconds, < mp_match_restart_delay)
    public bool ValveVote { get; set; } = false;           // read Valve's end-of-match vote (mp_endmatch_votenextmap 1)
    public int VoteSeconds { get; set; } = 20;             // = mp_endmatch_votenextleveltime
    public bool ChangeAtRoundEnd { get; set; } = false;   // true: an !rtv winner loads at round end; false: after 5 seconds
    public double RtvRatio { get; set; } = 0.6;
    public int MaxMapRetries { get; set; } = 3;            // loop breaker (loads that miss the cycle in the window)
    public int RetryWindowMinutes { get; set; } = 10;
    public int RetryPauseMinutes { get; set; } = 15;
}

public class WorkshopMapCycle : BasePlugin
{
    public override string ModuleName => "WorkshopMapCycle";
    public override string ModuleVersion => "1.0.0";
    public override string ModuleAuthor => "";
    public override string ModuleDescription => "Workshop map rotation, !rtv and !nominate";

    private CycleConfig _cfg = new();
    private string _cfgFile = "";
    private readonly Random _rnd = new();
    private readonly HashSet<ulong> _rtv = new();
    private readonly List<MapEntry> _nominations = new();
    private readonly Dictionary<ulong, string> _votes = new();
    private bool _voteOpen, _changing;
    private MapEntry? _pending;
    private DateTime _mapStarted = DateTime.UtcNow, _lastVote = DateTime.MinValue, _emptySince = DateTime.UtcNow;
    // rename detection + loop breaker
    private readonly Dictionary<string, MapEntry> _alias = new(StringComparer.OrdinalIgnoreCase);
    private string? _reqId;                       // workshop id of the last host_workshop_map we sent
    private DateTime _reqAt = DateTime.MinValue;
    private string _prevMap = "";
    private readonly List<DateTime> _misses = new();
    private DateTime _pauseUntil = DateTime.MinValue;

    private string Tag => $" {ChatColors.Green}[{_cfg.Tag}]{ChatColors.Default}";
    private static string G(object s) => $"{ChatColors.Green}{s}{ChatColors.Default}";
    private static bool IsHuman(CCSPlayerController? p) => p != null && p.IsValid && !p.IsBot && !p.IsHLTV && p.SteamID > 76561197960265728UL;

    private static List<CCSPlayerController> Players()
    {
        try { return Utilities.GetPlayers().Where(p => p.IsValid && !p.IsHLTV).ToList(); }
        catch { return new(); }
    }
    private static int Humans() => Players().Count(IsHuman);

    public override void Load(bool hotReload)
    {
        var configs = Path.GetFullPath(Path.Combine(ModuleDirectory, "..", "..", "configs"));
        _cfgFile = Path.Combine(configs, "workshop_mapcycle.json");
        LoadConfig();
        AddCommand("css_rtv", "Vote to change the map", (p, i) => Rtv(p));
        AddCommand("css_nominate", "Nominate a map for the next vote", (p, i) => { if (IsHuman(p)) Nominate(p!, i.ArgString.Trim()); });
        AddCommand("css_maps", "Maps on this server", (p, i) => MapsCmd(p, i));
        AddCommand("css_nextmap", "The next map", (p, i) => Reply(p, i, $"{Tag} Next map: {G(Label(NextMap()))}"));
        AddCommand("css_mapcycle_reload", "Reload workshop_mapcycle.json", (p, i) => { if (p == null) { LoadConfig(); i.ReplyToCommand($"[WorkshopMapCycle] {_cfg.Maps.Count} maps"); } });
        AddCommand("css_mapcycle_status", "Console: map cycle state", (p, i) =>
        {
            if (p != null) return;
            i.ReplyToCommand($"[WorkshopMapCycle] {ModuleVersion} map {Server.MapName} = {Current()?.Label ?? "NOT IN THE CYCLE"}, " +
                             $"misses {_misses.Count}/{_cfg.MaxMapRetries}" +
                             (DateTime.UtcNow < _pauseUntil ? $", retries PAUSED until {_pauseUntil:HH:mm} UTC" : "") +
                             (_alias.Count > 0 ? ", renamed: " + string.Join(", ", _alias.Select(a => $"{a.Value.Name} ({a.Value.Id}) -> {a.Key}")) : ""));
        });
        AddCommand("css_mapcycle_next", "Console: go to the next map now", (p, i) => { if (p == null) ChangeTo(_pending ?? NextMap(), "console"); });
        AddCommandListener("say", OnSay, HookMode.Post);
        AddCommandListener("say_team", OnSay, HookMode.Post);
        RegisterListener<Listeners.OnMapStart>(map =>
        {
            _rtv.Clear(); _votes.Clear(); _voteOpen = false; _pending = null; _changing = false; _matchEnded = false; _mapStarted = DateTime.UtcNow; _emptySince = DateTime.UtcNow;
            var prev = _prevMap; _prevMap = map;
            var reqId = _reqId; var reqAge = (DateTime.UtcNow - _reqAt).TotalSeconds; _reqId = null;
            if (_cfg.Maps.Count > 0 && ByName(map) == null)
            {
                // the workshop map we just asked for came up under a name the config does not know -> author renamed it
                // no "not the previous map" check - the live test showed a server already sitting on the renamed map
                // reloads the same name when asked for the id, and that check blocked the alias (3 loads -> GIVING UP)
                var asked = reqId == null ? null : _cfg.Maps.FirstOrDefault(m => m.Id == reqId);
                var local = LocalMap(map);
                if (asked != null && reqAge < 180 && !local)
                {
                    _alias[map] = asked;
                    Console.WriteLine($"[WorkshopMapCycle] WARNING: workshop {asked.Id} ({asked.Label}) now loads map '{map}', " +
                                      $"workshop_mapcycle.json says '{asked.Name}' (renamed by its author?). Using '{map}' as {asked.Label}; " +
                                      "fix the Name in workshop_mapcycle.json.");
                }
                // public servers boot on an official map (a workshop map on the command line comes before the Steam logon
                // and never loads); any map that is not in the cycle -> the default workshop map a few seconds later
                else
                {
                    if (asked != null) Console.WriteLine($"[WorkshopMapCycle] '{map}' not taken as {asked.Name}: {(local ? "official map" : $"asked {reqAge:0} s ago")} (prev '{prev}')");
                    AddTimer(5f, () => Retry($"start map {map} is not in the cycle"), TimerFlags.STOP_ON_MAPCHANGE);
                }
            }
            if (ByName(map) != null) _misses.Clear();
            // per-map cfg after the game-mode cfg has run (again before every round, see OnRoundPrestart)
            AddTimer(3f, () => MapCfg("map start"), TimerFlags.STOP_ON_MAPCHANGE);
        });
        AddTimer(30f, IdleCheck, TimerFlags.REPEAT);
    }

    private const string Example = """
        {
          // Id = Workshop number. Leave Id empty for maps that ship with the game.
          "Maps": [
            { "Id": "", "Name": "de_mirage", "Label": "Mirage" },
            { "Id": "", "Name": "de_dust2", "Label": "Dust 2" },
            { "Id": "", "Name": "de_inferno", "Label": "Inferno" }
          ],
          "DefaultMap": "de_mirage",
          "IdleMinutes": 10
        }
        """;

    private void LoadConfig()
    {
        try
        {
            if (!File.Exists(_cfgFile))
            {
                File.WriteAllText(_cfgFile, Example);
                Console.WriteLine($"[WorkshopMapCycle] wrote an example config: {_cfgFile}");
            }
            _cfg = JsonSerializer.Deserialize<CycleConfig>(File.ReadAllText(_cfgFile), new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) ?? new();
            _cfg.Maps = _cfg.Maps.Where(m => m.Name.Length > 0 && m.Name.All(c => char.IsLetterOrDigit(c) || c is '_' or '-') &&
                (m.Official || (m.Id.All(char.IsDigit) && m.Id.Length > 3))).ToList();
            foreach (var m in _cfg.Maps.Where(m => m.Official && !LocalMap(m.Name)))
                Console.WriteLine($"[WorkshopMapCycle] WARNING: official map {m.Name} is not in csgo/maps");
            foreach (var m in _cfg.Maps) if (string.IsNullOrWhiteSpace(m.Label)) m.Label = m.Name;
        }
        catch (Exception e) { Console.WriteLine($"[WorkshopMapCycle] config {_cfgFile}: {e.Message}"); }
        Console.WriteLine($"[WorkshopMapCycle] {_cfg.Maps.Count} maps, default {DefaultMap()?.Name}" +
                          (_cfg.IdleMaps.Count > 0 ? $", idle rotation {string.Join(" > ", _cfg.IdleMaps)}" : "") +
                          (_cfg.IdleSlotOffset >= 0 ? $", idle slots every {_cfg.IdleMinutes} min at +{_cfg.IdleSlotOffset}" : ""));
    }

    // config name first, then a name learned from a renamed workshop map
    private MapEntry? ByName(string n) => _cfg.Maps.FirstOrDefault(m => m.Name.Equals(n, StringComparison.OrdinalIgnoreCase))
                                          ?? (_alias.TryGetValue(n, out var a) && _cfg.Maps.Contains(a) ? a : null);
    private MapEntry? Current() => ByName(Server.MapName);

    // an official map ships as csgo/maps/<name>.vpk (instances link them in); workshop maps never live there
    private static bool LocalMap(string name)
    {
        try { return File.Exists(Path.Combine(Server.GameDirectory, "csgo", "maps", name + ".vpk")); }
        catch { return true; }   // unsure -> never alias
    }

    // every "not on a cycle map, load the default" goes through here; more than MaxMapRetries in RetryWindowMinutes
    // -> pause for RetryPauseMinutes and stay where we are (a playable map beats a reload loop)
    private void Retry(string why)
    {
        var now = DateTime.UtcNow;
        if (now < _pauseUntil) return;
        _misses.RemoveAll(t => (now - t).TotalMinutes > _cfg.RetryWindowMinutes);
        if (_misses.Count >= _cfg.MaxMapRetries)
        {
            _pauseUntil = now.AddMinutes(_cfg.RetryPauseMinutes);
            Console.WriteLine($"[WorkshopMapCycle] GIVING UP for {_cfg.RetryPauseMinutes} min: {_misses.Count} map loads in {_cfg.RetryWindowMinutes} min " +
                              $"did not end on a cycle map (now on '{Server.MapName}'). Check the map names in workshop_mapcycle.json.");
            _misses.Clear();
            return;
        }
        _misses.Add(now);
        ChangeTo(DefaultMap(), why);
    }
    private MapEntry? DefaultMap() => _cfg.Maps.FirstOrDefault(m => m.Name == _cfg.DefaultMap) ?? _cfg.Maps.FirstOrDefault();
    private static string Label(MapEntry? m) => m == null ? "?" : m.Label;

    private MapEntry? NextMap()
    {
        if (_pending != null) return _pending;
        if (_cfg.Maps.Count == 0) return null;
        if (_cfg.NoVoteIdle && NextIdle() is { } idle) return idle;
        var cur = Current();
        var i = cur == null ? -1 : _cfg.Maps.IndexOf(cur);
        return _cfg.Maps[(i + 1) % _cfg.Maps.Count];
    }

    // the IdleMaps map after the current one (the first if the current map is not in the list); null = no idle rotation
    private MapEntry? NextIdle()
    {
        var idle = _cfg.IdleMaps.Select(n => _cfg.Maps.FirstOrDefault(m => m.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))
            .Where(m => m != null).Select(m => m!).ToList();
        if (idle.Count == 0) return null;
        var cur = Current();
        return idle[((cur == null ? -1 : idle.FindIndex(m => m.Name == cur.Name)) + 1) % idle.Count];
    }

    private void ChangeTo(MapEntry? m, string why)
    {
        if (m == null || _changing) return;
        _changing = true;
        // LAN / test mode (sv_lan 1, no Steam logon): workshop downloads can't work, the maps are mounted locally -> changelevel
        var lan = ConVar.Find("sv_lan")?.GetPrimitiveValue<bool>() ?? false;
        Console.WriteLine($"[WorkshopMapCycle] map change -> {m.Name} ({(m.Official ? "official" : m.Id)}){(m.Official ? " [changelevel]" : lan ? " [lan: changelevel]" : "")}: {why}");
        if (!lan && !m.Official) { _reqId = m.Id; _reqAt = DateTime.UtcNow; }
        // a known renamed map is loaded under its real name in LAN mode
        var lanName = _alias.FirstOrDefault(a => a.Value == m).Key ?? m.Name;
        Server.ExecuteCommand(lan || m.Official ? $"changelevel {lanName}" : $"host_workshop_map {m.Id}");
        AddTimer(30f, () => _changing = false);   // the command failed if we are still here after 30 s
    }

    // ---- match end + round end ----------------------------------------------------------------------------------
    private bool _matchEnded;

    [GameEventHandler]
    public HookResult OnMatchEnd(EventCsWinPanelMatch e, GameEventInfo info)
    {
        if (_matchEnded) return HookResult.Continue;
        _matchEnded = true;
        var fallback = NextMap();
        var valve = _cfg.ValveVote && (ConVar.Find("mp_endmatch_votenextmap")?.GetPrimitiveValue<bool>() ?? false);
        if (!valve)
        {
            if (fallback != null) Server.PrintToChatAll($"{Tag} Next map: {G(fallback.Label)} in {_cfg.MatchEndDelay} seconds.");
            AddTimer(_cfg.MatchEndDelay, () => ChangeTo(_pending ?? fallback, "match end"), TimerFlags.STOP_ON_MAPCHANGE);
            return HookResult.Continue;
        }
        if (Humans() > 0) Server.PrintToChatAll($"{Tag} Vote for the next map on the screen ({_cfg.VoteSeconds} seconds).");
        MapEntry? pick = null;
        AddTimer(_cfg.VoteSeconds + 1, () =>
        {
            pick = ValveVotePick(out var why);
            if (pick == null) { pick = _pending ?? fallback; why = _pending != null ? "no votes, !rtv winner" : "no votes, next in the list"; }
            Console.WriteLine($"[WorkshopMapCycle] end-of-match vote -> {pick?.Name} ({why})");
            if (pick != null)
                Server.PrintToChatAll($"{Tag} Next map: {G(pick.Label)}{(pick == Current() ? " again" : "")} ({why}).");
        }, TimerFlags.STOP_ON_MAPCHANGE);
        AddTimer(Math.Max(_cfg.MatchEndDelay, _cfg.VoteSeconds + 2), () =>
        {
            var idle = Humans() == 0 ? NextIdle() : null;
            if (idle != null) ChangeTo(idle, "match end, empty server"); else ChangeTo(pick ?? _pending ?? fallback, "end-of-match vote");
        }, TimerFlags.STOP_ON_MAPCHANGE);
        return HookResult.Continue;
    }

    // Valve's vote: gamerules m_nEndMatchMapGroupVoteOptions[slot] = index into the mapgroup (-1 = empty slot),
    // each player's m_nEndMatchNextMapVote = the slot they clicked, m_nEndMatchMapVoteWinner = winning slot.
    // Mapgroup order = workshop_mapcycle.json order. Everything is logged so the first
    // real vote shows whether these meanings hold.
    private MapEntry? ValveVotePick(out string why)
    {
        why = "";
        try
        {
            var gr = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault()?.GameRules;
            if (gr == null) { why = "no gamerules"; return null; }
            var opts = gr.EndMatchMapGroupVoteOptions.ToArray();
            int winner = gr.EndMatchMapVoteWinner;
            var nextlevel = ConVar.Find("nextlevel")?.StringValue ?? "";
            var tally = new Dictionary<int, int>();
            var raw = new List<string>();
            foreach (var p in Players().Where(IsHuman))
            {
                int v = p.EndMatchNextMapVote;
                raw.Add($"{p.PlayerName}={v}");
                if (v >= 0 && v < opts.Length && opts[v] >= 0) tally[v] = tally.GetValueOrDefault(v) + 1;
            }
            MapEntry? ByIdx(int idx) => idx >= 0 && idx < _cfg.Maps.Count ? _cfg.Maps[idx] : null;
            Console.WriteLine($"[WorkshopMapCycle] vote raw: options [{string.Join(",", opts)}] winner {winner} nextlevel '{nextlevel}' votes [{string.Join(" ", raw)}]");
            if (tally.Count > 0)
            {
                int top = tally.Values.Max();
                var best = tally.Where(kv => kv.Value == top).Select(kv => kv.Key).ToList();
                // a tie: Valve's own winner slot if it is one of the tied ones, else random
                int slot = best.Contains(winner) ? winner : best[_rnd.Next(best.Count)];
                var m = ByIdx(opts[slot]);
                if (m != null) { why = $"{top} vote{(top == 1 ? "" : "s")}"; return m; }
            }
            if (winner >= 0 && winner < opts.Length && ByIdx(opts[winner]) is { } w) { why = "vote winner"; return w; }
            var nl = ByName(nextlevel);
            if (nl != null && tally.Count > 0) { why = "vote (nextlevel)"; return nl; }
        }
        catch (Exception ex) { Console.WriteLine($"[WorkshopMapCycle] vote read failed: {ex.Message}"); why = "vote read failed"; }
        return null;
    }

    private void MapCfg(string why)
    {
        var c = Current()?.Cfg;
        if (string.IsNullOrWhiteSpace(c) || c.Any(ch => !(char.IsLetterOrDigit(ch) || ch is '_' or '-' or '.'))) return;
        if (why == "map start") Console.WriteLine($"[WorkshopMapCycle] {Server.MapName}: exec {c} ({why})");
        Server.ExecuteCommand($"exec {c}");
    }

    [GameEventHandler]
    public HookResult OnRoundPrestart(EventRoundPrestart e, GameEventInfo info)
    {
        MapCfg("round prestart");   // before players respawn, so the default weapons apply this round
        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnRoundEnd(EventRoundEnd e, GameEventInfo info)
    {
        // never during the end-of-match screen (the last round_end comes with the win panel; Valve's vote is open then)
        if (_cfg.ChangeAtRoundEnd && _pending != null) AddTimer(4f, () => { if (!_matchEnded) ChangeTo(_pending, "vote winner at round end"); }, TimerFlags.STOP_ON_MAPCHANGE);
        return HookResult.Continue;
    }

    // clock slots so several servers on one machine never change map at the same moment
    private long _lastSlot = long.MinValue;
    private bool IdleDue()
    {
        var empty = (DateTime.UtcNow - _emptySince).TotalMinutes;
        if (_cfg.IdleSlotOffset < 0) return empty >= _cfg.IdleMinutes;
        if (empty < _cfg.IdleMinEmpty) return false;
        long period = Math.Max(5, _cfg.IdleMinutes);
        var mins = (long)(DateTime.UtcNow - DateTime.UnixEpoch).TotalMinutes - _cfg.IdleSlotOffset;
        var into = ((mins % period) + period) % period;
        if (into >= 3) return false;
        var slot = mins - into;
        if (slot == _lastSlot) return false;
        _lastSlot = slot;
        return true;
    }

    private string IdleWhy() => _cfg.IdleSlotOffset < 0 ? $"empty {_cfg.IdleMinutes} min" : $"idle slot (+{_cfg.IdleSlotOffset} every {_cfg.IdleMinutes} min)";

    private void IdleCheck()
    {
        // still not on a cycle map (workshop download failed, e.g. two servers fetching the same map at once
        // after an update) -> try the default map again; _changing clears 30 s after each attempt
        if (_cfg.Maps.Count > 0 && Current() == null && !_changing && (DateTime.UtcNow - _mapStarted).TotalSeconds > 20)
        {
            Retry($"retry: {Server.MapName} is not in the cycle");
            return;
        }
        if (Humans() > 0 || _voteOpen) { _emptySince = DateTime.UtcNow; return; }
        if (!IdleDue()) return;
        var idle = _cfg.IdleMaps
            .Select(n => _cfg.Maps.FirstOrDefault(m => m.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))
            .Where(m => m != null).Select(m => m!).ToList();
        if (idle.Count > 0)
        {
            // next map of the idle rotation (from the current one if it is in the list, else the first);
            // a map change resets _emptySince, so each map gets IdleMinutes before the next step
            var cur = Current();
            var i = cur == null ? -1 : idle.FindIndex(m => m.Name == cur.Name);
            var next = idle[(i + 1) % idle.Count];
            if (cur != null && next.Name == cur.Name) return;
            ChangeTo(next, $"{IdleWhy()} (idle rotation {(i + 1) % idle.Count + 1}/{idle.Count})");
            return;
        }
        var def = DefaultMap();
        if (def == null || Current()?.Name == def.Name) return;
        ChangeTo(def, IdleWhy());
    }

    // ---- commands -------------------------------------------------------------------------------------------------
    private static void Reply(CCSPlayerController? p, CommandInfo? info, string text)
    {
        if (p != null && p.IsValid && !p.IsBot) p.PrintToChat(text); else info?.ReplyToCommand(text);
    }

    private HookResult OnSay(CCSPlayerController? p, CommandInfo info)
    {
        if (!IsHuman(p)) return HookResult.Continue;
        var t = info.GetArg(1).Trim().ToLowerInvariant();
        switch (t)
        {
            case "rtv": case "rockthevote": Rtv(p); break;
            case "nominate": Nominate(p!, ""); break;
            case "nextmap": p!.PrintToChat($"{Tag} Next map: {G(Label(NextMap()))}"); break;
            case "maps": case "currentmap": MapsCmd(p, null); break;
        }
        return HookResult.Continue;
    }

    private void MapsCmd(CCSPlayerController? p, CommandInfo? info)
    {
        var cur = Current();
        Reply(p, info, $"{Tag} Maps: {string.Join(", ", _cfg.Maps.Select(m => m == cur ? G(m.Label) : m.Label))}");
        Reply(p, info, $" {G("!rtv")} vote to change, {G("!nominate")} put a map in the next vote, {G("!nextmap")}.");
    }

    private void Rtv(CCSPlayerController? p)
    {
        if (!IsHuman(p)) return;
        if (_cfg.Maps.Count < 2) { p!.PrintToChat($"{Tag} This server has one map."); return; }
        if (_voteOpen || _matchEnded) { p!.PrintToChat($"{Tag} A map vote is already open."); return; }
        if (_pending != null) { p!.PrintToChat($"{Tag} {G(_pending.Label)} is already coming next."); return; }
        if ((DateTime.UtcNow - _mapStarted).TotalSeconds < 120) { p!.PrintToChat($"{Tag} Give the map 2 minutes first."); return; }
        if ((DateTime.UtcNow - _lastVote).TotalSeconds < 300) { p!.PrintToChat($"{Tag} There was a map vote a moment ago, try again in a few minutes."); return; }
        int need = Math.Max(1, (int)Math.Ceiling(Humans() * _cfg.RtvRatio));
        if (!_rtv.Add(p!.SteamID)) { p.PrintToChat($"{Tag} You already want a new map ({_rtv.Count}/{need})."); return; }
        Server.PrintToChatAll($"{Tag} {G(p.PlayerName)} wants a new map ({_rtv.Count}/{need}). Type {G("rtv")} to agree.");
        if (_rtv.Count >= need) StartVote();
    }

    private void Nominate(CCSPlayerController p, string arg)
    {
        var maps = _cfg.Maps.Where(m => m != Current()).ToList();
        if (arg.Length == 0)
        {
            var menu = new ChatMenu("Nominate a map");
            foreach (var m in maps) { var mm = m; menu.AddMenuOption(mm.Label, (pl, _) => Nominate(pl, mm.Name)); }
            MenuManager.OpenChatMenu(p, menu);
            return;
        }
        var a = arg.ToLowerInvariant();
        var hit = maps.FirstOrDefault(m => m.Name.Equals(a, StringComparison.OrdinalIgnoreCase) || m.Label.Equals(arg, StringComparison.OrdinalIgnoreCase))
               ?? maps.FirstOrDefault(m => m.Name.Contains(a, StringComparison.OrdinalIgnoreCase) || m.Label.Contains(arg, StringComparison.OrdinalIgnoreCase));
        if (hit == null) { p.PrintToChat($"{Tag} No such map here. {G("!maps")} lists them."); return; }
        if (_nominations.Contains(hit)) { p.PrintToChat($"{Tag} {hit.Label} is already nominated."); return; }
        if (_nominations.Count >= 3) _nominations.RemoveAt(0);
        _nominations.Add(hit);
        Server.PrintToChatAll($"{Tag} {G(p.PlayerName)} nominated {G(hit.Label)}.");
    }

    private void StartVote()
    {
        _voteOpen = true; _votes.Clear(); _lastVote = DateTime.UtcNow;
        var cur = Current();
        var pool = _cfg.Maps.Where(m => m != cur && !_nominations.Contains(m)).OrderBy(_ => _rnd.Next());
        var options = _nominations.Concat(pool).Take(5).Select(m => m.Label).ToList();
        var keep = "Keep " + (cur?.Label ?? Server.MapName);
        options.Add(keep);
        Server.PrintToChatAll($"{Tag} Map vote: pick one in the menu (20 seconds).");
        foreach (var pl in Players().Where(IsHuman))
        {
            var menu = new ChatMenu("Next map?");
            foreach (var o in options)
            {
                var opt = o;
                menu.AddMenuOption(opt, (x, _) => { if (!_voteOpen) return; _votes[x.SteamID] = opt; x.PrintToChat($"{Tag} You voted {G(opt)}."); });
            }
            MenuManager.OpenChatMenu(pl, menu);
        }
        AddTimer(20f, () =>
        {
            _voteOpen = false; _rtv.Clear();
            if (_votes.Count == 0) { Server.PrintToChatAll($"{Tag} Nobody voted, the map stays."); return; }
            var win = _votes.Values.GroupBy(v => v).OrderByDescending(g => g.Count()).ThenBy(_ => _rnd.Next()).First();
            var n = win.Count();
            if (win.Key == keep) { Server.PrintToChatAll($"{Tag} The map stays ({n} vote{(n == 1 ? "" : "s")})."); return; }
            _pending = _cfg.Maps.FirstOrDefault(m => m.Label == win.Key);
            _nominations.Clear();
            if (_pending == null) return;
            if (_cfg.ChangeAtRoundEnd)
                Server.PrintToChatAll($"{Tag} {G(_pending.Label)} won the vote ({n} vote{(n == 1 ? "" : "s")}): it loads at the end of this round.");
            else
            {
                Server.PrintToChatAll($"{Tag} {G(_pending.Label)} won the vote ({n} vote{(n == 1 ? "" : "s")}): loading in 5 seconds.");
                AddTimer(5f, () => ChangeTo(_pending, "vote winner"));
            }
        });
    }

    [GameEventHandler]
    public HookResult OnPlayerConnectFull(EventPlayerConnectFull e, GameEventInfo info)
    {
        var p = e.Userid;
        if (IsHuman(p)) _emptySince = DateTime.UtcNow;
        return HookResult.Continue;
    }

    [GameEventHandler(HookMode.Pre)]
    public HookResult OnPlayerDisconnect(EventPlayerDisconnect e, GameEventInfo info)
    {
        var p = e.Userid;
        if (p != null && p.IsValid) _rtv.Remove(p.SteamID);
        return HookResult.Continue;
    }
}
