# Agent guide: build a custom sensor panel with HWiNFO

You are helping a user build their own always-on hardware sensor panel for Windows. `reference/` is a complete, working panel that was made for **one specific PC**. Treat it as an example to adapt, not as a product to install.

Reply in the user's language. Work one step at a time: propose, wait for the user's OK, then act.

## Architecture

```
HWiNFO REST API (127.0.0.1:8080) --\
PresentMon (FPS, optional) ---------> helper (C#, .NET 10) --> /api/panel (127.0.0.1:8090) --> panel (HTML/JS in WebView2)
ping, drives, display mode --------/
```

| Path | Content |
|---|---|
| `reference/config.json` | Ports, ping targets, drives, window, and `Map`: panel key -> HWiNFO group (regex) + reading path |
| `reference/helper/` | Polls all sources, serves the JSON and the page, shows the borderless window |
| `reference/panel/index.html` | The panel: one file, 1080 x 640 px |
| `reference/panel/test.html` | Same panel plus simulations. `?sim=demo` uses invented values and works without HWiNFO or the helper. Others: (`?sim=temps`, `?sim=game`, `?sim=stale`, ...) |
| `reference/tools/list-sensors.ps1` | Lists the user's sensors, drive serial numbers redacted |
| `reference/tools/build-filter.ps1` | Reduces the API to the values the panel needs |
| `docs/hwinfo.md` | License limit, API behavior, autostart. **Read before step 1.** |

Comments and UI text in the reference are German. Translate the UI text to the user's language.

## Step 1: Clarify

Ask about:
- **HWiNFO license and running time.** Without a license the REST API server is limited to 12 hours. Tell the user this before building anything and let them decide (see "The 12-hour limit" below).
- Hardware: CPU, GPU, cooling (air, AIO, custom loop), special sensors, second PC
- Target display: resolution, orientation, area the panel may use
- What they want to see, and what they do not need
- FPS display wanted? It needs PresentMon and a Windows group membership.

## Step 2: Read the real sensors

Never guess sensor names. They differ by CPU, GPU, mainboard and HWiNFO language.

1. The user starts the server: HWiNFO > Sensors > Remote Center > API > Start.
2. Set the HWiNFO language to English, so that names match between endpoints.
3. Run `reference/tools/list-sensors.ps1`. Without shell access, ask the user to run it and paste the output.
4. Map every wanted value to a listed sensor. If one is missing, say so and leave the tile out. Do not fake a value.

## Step 3: Agree on the design

Propose tiles and a layout for the user's display and get their OK before writing code.

Hard-wired to the original PC in `panel/index.html`; check each one:
- Titles (GPU, CPU and second PC names are placeholders: `Modell`, `Name`), drive letters C:/D:, network tiles 2.5G/10G
- 32 thread cells, two CCDs, AMD-only values (PPT/TDC/EDC, HTC, SoC voltage)
- Memory data rate = clock x 16, valid for GDDR7 only
- `TH` / `TH2`: warning limits. Look up the limits for the user's hardware.
- Custom water loop, flow and pump, fan names and maximum speeds
- 12V-2x6 tile: needs an Aqua Computer AMPINEL
- PC2 tile: needs a second PC with its own endpoint, which is not part of this template

Remove a tile completely (HTML, CSS, JS) when the hardware is missing, and let the layout close the gap.

Open `panel/test.html?sim=demo` to show the user what the reference looks like before you change anything. When you add, rename or remove a value, update `demoData()` too.

## Step 4: Adapt and build

1. Copy `reference/` to the user's project folder and work there.
2. Edit `config.json`: `Map` (the network adapters are placeholders), `Ping` (placeholders), `Drives`, `Window`.
3. Adjust the whitelist in `tools/build-filter.ps1`, run it, check that nothing is reported as `NICHT GEFUNDEN` (not found), then run it with `-Apply`.
4. Build in `helper/`: `dotnet publish -c Release -o ..\bin --no-self-contained` (needs the .NET 10 SDK).
5. Start `bin\SensorPanelHelper.exe`. Log: `logs\helper.log`.

## Step 5: Test

- `http://127.0.0.1:8090/api/panel` returns JSON, and no mapped value is unexpectedly `null`
- Compare several values with the HWiNFO window
- Check warnings with `test.html?sim=temps` and the frozen state with `?sim=stale`
- Stop the REST server once: the panel must show its banner and must not pass off old values as live

## Step 6: Autostart (only after the user agrees)

- Helper: scheduled task at logon, normal rights
- HWiNFO: scheduled task at logon, highest rights
- Details and required settings: `docs/hwinfo.md`

## The 12-hour limit

- The REST API server is limited to 12 hours without an HWiNFO license. Shared Memory has the same cap, so switching to it does not help.
- Free use is fine for trying the panel out and for sessions under 12 hours. A panel that runs around the clock needs HWiNFO Pro.
- **Do not build a workaround**: no automatic restarts, clock tricks or UI automation to get past the limit. Offer the choices: accept it, buy a license, or use another sensor source.
- Keep the visible "API stopped" banner. A stopped API must never look like normal values.
- If a working panel suddenly stops, ask how long HWiNFO has been running and whether it is licensed before you debug code.

## Rules learned the hard way

**Values**
- API numbers are strings with a comma as thousands separator: `"4,810"`, `"25.3"`. Yes/No sensors return text.
- Structure: group > reading > numeric type key > `{ "Value": ... }`. Multi-value readings have child nodes.

**Panel performance**
- Endless CSS animations made WebView2 render at monitor refresh rate and used about 67 % of one CPU core. One central 15 fps JavaScript timer brought that down to about 24 %. Keep that timer.
- Short event animations (blink, banner) can stay in CSS.

**FPS**
- HWiNFO's 1 % and 0.1 % lows were almost always identical, apparently because of a very short window. The helper therefore runs PresentMon itself with a 60 s window.
- PresentMon needs membership in "Performance Log Users" (SID S-1-5-32-559), then sign out and in again.
- Keep `msedgewebview2.exe` on the ignore list, otherwise the panel measures itself.

**Editing**
- Never edit the live `index.html` step by step. Edit a copy, check it, then swap it in one move. The panel reloads itself on change.
- PowerShell 5.1 reads scripts without BOM as ANSI. Keep new `.ps1` files ASCII.

## Safety and privacy

- Keep both servers on `127.0.0.1`. Never forward these ports in the router.
- Ask before changing HWiNFO settings, scheduled tasks, firewall rules or group memberships.
- Screenshots for sharing: use `?sim=demo`, never the live panel.
- Raw API dumps and `panel.flt.json` contain drive serial numbers. Do not commit or publish them.
- Never ask for, store or commit an HWiNFO license key.
