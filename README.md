# WorkshopMapCycle

Map rotation for CS2 servers, with Workshop maps and official maps in the same list.

**[Download WorkshopMapCycle 1.0.0](https://github.com/naknemo/cs2-workshop-map-cycle/releases/tag/v1.0.0)**

| Command | What it does |
|---|---|
| `!rtv` | Asks for a map vote. The vote opens when enough players agree |
| `!nominate` | Puts a map in the next vote |
| `!maps` | Lists the maps |
| `!nextmap` | Shows the next map |

It also:

- changes back to the default map, or goes through a list of maps, while the server is empty
- loads your default map if the server starts on a map that isn't in the list
- keeps working when a Workshop author renames a map, and tells you in the console
- stops retrying for a while if a map won't load, so the server doesn't end up in a reload loop

## Install

1. You need [CounterStrikeSharp](https://docs.cssharp.dev/docs/guides/getting-started.html). Built against API 1.0.376 and tested on 1.0.380.
2. Unzip into your server's `csgo` folder. The plugin lands in `addons/counterstrikesharp/plugins/WorkshopMapCycle`.
3. Restart the server.

The config file is created on the first start: `addons/counterstrikesharp/configs/workshop_mapcycle.json`. Edit it, then type `css_mapcycle_reload` in the server console.

## Config

```json
{
  "Maps": [
    { "Id": "", "Name": "de_mirage", "Label": "Mirage" },
    { "Id": "1234567890", "Name": "the_map_name", "Label": "My Workshop map", "Cfg": "my_map.cfg" }
  ],
  "DefaultMap": "de_mirage",
  "IdleMinutes": 10
}
```

`Id` is the number at the end of the map's Workshop link. Leave it empty for maps that ship with the game. `Cfg` is optional and runs on that map only.

| Setting | Default | What it does |
|---|---|---|
| `Tag` | Maps | The name in front of chat messages |
| `DefaultMap` | the first map | Loaded when the server is empty or on an unknown map |
| `IdleMinutes` | 10 | Minutes empty before that happens |
| `IdleMaps` | empty | Map names to go through while empty, instead of staying on `DefaultMap` |
| `RtvRatio` | 0.6 | Part of the players that has to type `!rtv` |
| `ChangeAtRoundEnd` | false | true = the vote winner loads at the end of the round, not after 5 seconds |
| `MatchEndDelay` | 23 | Seconds from the end of the match to the map change. Keep it below `mp_match_restart_delay` |
| `NoVoteIdle` | false | true = a match that ends without votes goes to the next map in `IdleMaps` |
| `ValveVote` | false | true = use the game's own end-of-match vote. Needs `mp_endmatch_votenextmap 1` and a map group in the same order as `Maps` |

## Console

`css_mapcycle_status`, `css_mapcycle_next`, `css_mapcycle_reload`

## Good to know

- **Beta.** Tested on a test server with bots, not with real players yet. Please open an issue if something is wrong.
- Written with AI (Claude).
- To build it yourself: `dotnet build src` with the .NET 10 SDK.
- More free plugins: [cs2-server-plugins](https://github.com/naknemo/cs2-server-plugins).

## Support the project

WorkshopMapCycle is free. If it helps your server, you can [donate](https://naknemo.cc/donate/).

MIT licence.
