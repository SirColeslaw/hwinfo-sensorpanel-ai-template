# HWiNFO Sensor Panel: AI template

Build your own always-on sensor panel for Windows with the help of an AI agent. This repository contains a working panel from one real PC and a guide that tells the AI how to adapt it to **your** hardware, display and taste.

> It is not a ready-to-install app. The reference is wired to one specific PC and will show gaps on yours until the AI has adapted it.

![Sensor panel in demo mode with invented values](docs/screenshot-demo.png)

*Demo mode with invented values. To try it, open `reference/panel/test.html` in a browser and add `?sim=demo` to the address. HWiNFO is not needed for that.*

## Before you start: the 12-hour limit

The panel reads its data from HWiNFO's REST API server. **Without an HWiNFO license, that server is limited to 12 hours.**

- **Free version:** enough to build and test the panel, and for sessions under 12 hours.
- **HWiNFO Pro:** needed if the panel should run around the clock.

Without the API the panel cannot show live HWiNFO values. It then dims and shows a notice instead of passing off old values as current. Details: [docs/hwinfo.md](docs/hwinfo.md)

The free version is for non-commercial use. This project is not affiliated with HWiNFO.

## What you need

- Windows 11
- HWiNFO64 8.70 or newer
- .NET 10 SDK
- An AI agent that can read files and run commands on your PC, for example Claude Code. A plain chat works too, but then you copy files and output yourself.
- Optional: PresentMon for the FPS display

## Quick start

1. Download or clone this repository.
2. In HWiNFO, open Sensors > Remote Center > API and click Start.
3. Open the folder in your AI agent and paste:

```text
Read AGENTS.md and docs/hwinfo.md completely. Then help me build my own sensor panel
based on the reference in this repository. First ask me about my hardware, my display,
my HWiNFO license and what I want to see. Read my real sensors instead of guessing names.
Go step by step and wait for my OK before you change anything on my system.
```

## Privacy

Raw HWiNFO data contains the serial numbers of your drives. Use `reference/tools/list-sensors.ps1` to get a list with those serial numbers removed, and do not publish raw dumps.

---

## Kurz auf Deutsch

Vorlage, mit der du dir zusammen mit einer KI ein eigenes Sensor-Panel baust. Die KI liest `AGENTS.md`, fragt dich nach Hardware und Wünschen und passt die Referenz an. Sie antwortet auf Deutsch, wenn du Deutsch schreibst.

**Wichtig:** Ohne HWiNFO-Lizenz ist der REST-Server auf 12 Stunden begrenzt. Zum Ausprobieren und für einzelne Sitzungen reicht das, für den Dauerbetrieb brauchst du HWiNFO Pro.
