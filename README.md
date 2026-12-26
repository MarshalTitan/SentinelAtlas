# Sentinel Atlas

## MappingTheRealm in 0.1.2.1

Atlas can preview walking and flight routes without moving your character. Use **Test MTR** on the card to refresh its connection status. Hub and the compatibility bridge are optional.

Open **Plugins → MappingTheRealm**. If MTR is missing, use **Copy Puni.sh repository** to add `https://love.puni.sh/ment.json` to Dalamud and install [MappingTheRealm](https://github.com/PunishXIV/MappingTheRealm) 2.0 or later. Once installed, the card shows **Open Settings** and indicates when MTR needs enabling or updating in Dalamud.

Choose a map marker and **Preview walk** or **Preview flight**. Flight needs a ready flight mesh. The blue line shows the path at request time. Distance includes height changes. The time estimate uses your **Routes** speed, so adjust it for your travel mode. Check the floor before relying on a marker without known elevation.

For a different territory, **Preview travel** requests an MTR simulation for markers with known elevation. Its estimate depends on unlocks, route policy and navigation data. **Clear** cancels a pending preview. Selecting another marker or changing territory discards the previous result. No preview issues movement, teleport or stop commands.

Explore a territory, find objectives you have yet to complete and pin your next stops. Atlas reads your own game files and character state. It runs independently on Dalamud API 15, with SentinelCore bundled.

Install **Sentinel Atlas** from the [Sentinel Dalamud catalog](https://raw.githubusercontent.com/MarshalTitan/Sentinel/main/repo.json). Enter `/satlas` to open, restore or close it.

| Command | Use |
| --- | --- |
| `/satlas here` | Follow your current territory again |
| `/satlas world` | Filter territories by expansion, region and localized name |
| `/satlas map` | Pick a floor, toggle layers and select markers |
| `/satlas objectives` | Browse objectives, unlocks and reference entries |
| `/satlas find <name>` | Find a zone, item or activity across territories |
| `/satlas pins` | Review pins and unlock the floating tracker |
| `/satlas overlay` | Toggle the tracker independently |
| `/satlas duo` | Opt in to compare permitted shared gaps |
| `/satlas plugins` | Check optional plugin availability |

**Explore** follows your current territory unless you select another area. Use **Current zone** to resume following. **Up next** ranks confirmed missing pins first and then nearby gaps by straight-line distance on the same map. Click a row for details. Click a shared map position repeatedly to cycle stacked markers. Hover shortened labels to read the full text. **Map + flag** opens a native link for known coordinates. Check the in-game map for floor changes and restricted areas.

**Appearance** provides Modern 3 Obsidian, Modern 2 and text sizing. The floating tracker has its own size, transparency, position, collapse and lock settings. A locked tracker is click-through. Unlock it from **My pins**. Pins and recent completions are saved per character.

## How progress works

- Atlas builds a local index after first use. It joins the game's territory, map, level, quest, shop, gathering, fishing and unlock sheets on a worker. Character readings run in small batches on the framework thread while Atlas or its tracker is visible. The zone refreshes before the rest of the world.
- A percentage covers indexed territory objectives with a known game reading. Every location of an objective can count in that territory. These figures describe indexed coverage, not every possible activity or a percentage of unique account unlocks. Fishing, gathering and collection flags indicate that the character obtained the entry somewhere. Matching an activity with a zone does not establish where it was originally completed.
- Game checks include aetherytes, aether currents, sightseeing, one-time quests with a known issuer, gathering log entries, fishing log fish including Big Fish, mapped Blue Mage spells, Triple Triad opponents with resident data, local achievements and identified mount, minion and orchestrion unlocks. A missing flag does not guarantee eligibility today. Open the native Achievements window if achievement data is unavailable. Initial readings do not populate the recent discoveries list.
- **Unverified** indicates a pending reading. **Unavailable** indicates a failed or unsupported check. **Reference** covers information such as vendor stock, gear sources, observed FATE locations, fishing holes and elite marks. **Reviewed** is a manual note. None of these four states contributes to percentages.
- Open the native **Shared FATE** window and select an expansion tab while Atlas is open to read available rank and progress. You can also record the rank manually. Manual ranks and transient FATE positions stay separate from completion. A spawn does not grant achievement credit.
- Source coverage depends on explicit sheet links, including direct shop references and quest rewards. Atlas includes matched FATE achievement descriptions where possible. It cannot infer all indirect shops, quest prerequisites, monster spawns, alternate gathering locations, hidden achievements or limited-time rewards. A missing marker means no supported position was found. A coordinate grid appears while a game map texture is loading or unavailable.
- The index and current readings are local. Only the last 128 observed transitions are retained per character. No player name, friend identity or private notes are sent.

## Optional connections

**Map → Sources** loads additional locations when providers are available. Press again for another page of Exchange offers. Check the final price and eligibility in Exchange. Atlas cannot authorize any purchase, crafting order or movement.

| Plugin | Connection |
| --- | --- |
| Sentinel Workshop | Monster material locations via `Sentinel.SentinelWorkshop.Drops.v1` and recipe lookup. Source listings come from Workshop's credited FFXIV Teamcraft data. |
| Sentinel Exchange | A read-only territory offer search through `Sentinel.SentinelExchange.Order.v1` and item lookup |
| Sentinel Glamour | Outfit search for an item |
| Sentinel Duo | **Together** reads `Sentinel.SentinelDuo.SharedMissing.v1` only when enabled. Both people need an online connection and applicable sharing permissions. Only a confirmed local gap in a shared category can appear. Peer results stay in memory. |
| MappingTheRealm | Optional walking, flight and cross-territory previews. Floor projection and travel estimates are approximate. |

For other local plugins, `Sentinel.SentinelAtlas.Locate.v1` accepts a territory ID or search text as a string on the framework thread. A true response means the request was accepted, even if indexing is still in progress. `Sentinel.SentinelAtlas.Summary.v1` provides a short local zone summary.

## Build and verification

Use the .NET 10 SDK with Dalamud API 15. Set DALAMUD_HOME if using a nonstandard developer installation.

```sh
python .github/package.py prepare
dotnet restore tests/Tests.csproj --locked-mode
dotnet build tests/Tests.csproj -c Release --no-restore
dotnet run --project tests/Tests.csproj -c Release --no-build
python .github/package.py check
```

The packaging step verifies the fixed [Hub 0.16.0.0 release](https://github.com/MarshalTitan/SentinelHub/releases/tag/v0.16.0.0) by SHA-256 and includes its 350 panoramas, matching thumbnails and manifest with 1,126 territory IDs. No Hub DLL is copied. Users need no second download. The host loads artwork on demand through the shared bounded cache.

Tests use generated fixture data and native ImGui. In game, check territory changes, multi-floor flag placement, route preview and unlocks against the client. Verify Shared FATE tab readings, a new vista completion, an achievement-list refresh, permission withdrawal, overlay persistence across restarts and a second character. Compare frame pacing while moving with the interface open and closed.

## Collection routes in 0.1.1

Use `/satlas routes` for a trip of up to 48 stops. Start from pins, verified local gaps, BLU or gathering job objectives, or permitted shared gaps. Planned items matches available local reservations from Workshop, Exchange, Goals, Glamour and Leves against indexed sources. Load optional vendor and drop references on the map first. Inventory, Azure, Goals and Rewind links open the corresponding tool when available.

The planner keeps stops in the same territory and map together and prefers short straight lines. It suggests extra verified gaps within 60 yalms of each leg. Recalculate after moving. Times omit terrain, access checks, acquisition time and unknown distances. Fares are the game's quotes at the origin when building, not predicted prices from future locations. Each stop opens the map with its known requirements. No teleport, movement or spending is performed.

Save up to 16 named personal routes per character. Duo plans use a deterministic order on each client for the same verified, consented gap set. Shared itineraries stay transient and clear when leaving Routes or losing shared readings. Hub receives verified gap suggestions, item lookup and an optional backup of speed and transfer estimates only.

From **World → Map gallery**, select an expansion or region and browse up to six territory maps at a time. Select a tile to see other map layers and the full objective list. Markers are positioned only when their base map and coordinates agree. Percentages continue to count verified territory-wide readings, including other floors.
