# Official server capture — volunteer guide

Thank you for helping the Aion2 community research project. These tools passively record game traffic on the **official** NCSoft AION2 client and (optionally) run a guided UI scenario or autoplay loop so we can compare protocol behavior with our private test server.

**Account risk:** automation and packet capture on the live official service may violate NCSoft terms of use. Use only a **disposable account** you are willing to lose.

## What it does

| Tool | Purpose |
|------|---------|
| `live_sniffer.py` | Passive TCP capture (ports 13328 / 13700) + TLS SNI hints → `packets.jsonl` |
| `scenario_runner.py` | Replays a UI checklist and writes scenario markers into the same log |
| `autoplay/` | Optional unattended quest/combat loop + Wireshark `dumpcap` ring buffers ([details](autoplay/README.md)) |
| `package_volunteer_upload.py` | **Sanitizes** a session folder and builds a `.zip` for Discord upload |

Server→client game traffic (port 13328) decodes similarly to our existing PCAP workflow. Client→server on 13328 stays RC4-encrypted in passive capture.

## Requirements

- **Windows 10/11** (tools are Windows-focused)
- **Official AION2** client (Steam or publisher launcher), logged into an official server
- **Python 3.11+** on PATH (`python`), or set `OFFICIAL_CAPTURE_PYTHON`
- **[Npcap](https://npcap.com/)** with WinPcap API-compatible mode (for live scapy capture)
- **Wireshark** / `dumpcap` on PATH (for autoplay ring capture)
- **[Interception driver](https://github.com/oblitum/Interception)** — only if you run the autoplay bot (not needed for sniffer-only)

## Install

From the repository root:

```powershell
python -m pip install -r tools\official-capture\requirements.txt
```

For autoplay, also install:

```powershell
python -m pip install -r tools\official-capture\autoplay\requirements.txt
```

## Language (English / Russian)

Default is **English**. Switch any time:

- **Config:** `language: en` or `language: ru` in `autoplay/config.yaml` (wizard + GUI)
- **CLI:** `--lang en` or `--lang ru` on `live_sniffer.py`, `scenario_runner.py`, `package_volunteer_upload.py`, `autoplay/main.py`, `autoplay/gui.py`
- **Environment:** `OFFICIAL_CAPTURE_LANG=ru`

Strings live in `lib/locales/en.json` and `lib/locales/ru.json` (no extra i18n libraries).

## First run — setup wizard (autoplay)

1. Install Python deps and start the official client; enter the world on your test character.
2. Open `tools\official-capture\autoplay\run_gui.cmd` **as Administrator** (recommended).
3. Pick **en** or **ru** in the language control.
4. The **setup wizard** opens if templates/regions are missing: capture UI regions (quest tracker, HP bar, combat frame, blacklist zones, etc.). Required steps must be completed once per machine resolution.
5. Save — settings go to `autoplay/config.yaml` and `autoplay/templates/`.

For **capture-only** volunteers (no bot), you can skip autoplay and use the sniffer + scenario path below.

## How to run

### A) Sniffer + UI scenario (lighter)

1. Log in on the official server and stand in town.
2. From repo root (Administrator cmd if Npcap requires it):

```cmd
tools\official-capture\start-official-capture.cmd
```

Or manually:

```powershell
python tools\official-capture\live_sniffer.py --lang en
python tools\official-capture\scenario_runner.py --lang en
```

### B) Autoplay + PCAP rings (full)

```powershell
cd tools\official-capture\autoplay
run_gui.cmd
```

Modes: **Capture only**, **Capture + bot**, **Dry-run**. Hotkeys (defaults): **F9** pause, **F10** stop — configurable in `config.yaml`.

## Where output goes

| Mode | Output directory |
|------|------------------|
| Sniffer / scenario | `tools/official-capture/output/official-capture-YYYYMMDD-HHMMSS/` (override with env `OFFICIAL_CAPTURE_OUTPUT`) |
| Autoplay | `tools/official-capture/autoplay/sessions/YYYYMMDD-HHMM/` |

Typical files: `packets.jsonl`, `markers.jsonl`, `https-endpoints.jsonl`, optional `capture.pcapng` or `raw/ring_*.pcapng`, `session.json`, `logs/bot.log`.

These folders are **not** committed to git — keep them local until sanitized.

## Sanitize and send captures

**Always** package before sharing:

```powershell
python tools\official-capture\package_volunteer_upload.py --lang en
# Autoplay session:
python tools\official-capture\package_volunteer_upload.py --autoplay-session tools\official-capture\autoplay\sessions\<folder> --lang en
```

Optional: `--character-name YourChar` (repeatable) to mask a name in logs. Do **not** pass `--include-pcap` unless staff explicitly asks — PCAPs contain IPs and TLS payloads.

**What we mask:** emails, `C:\Users\...` paths, NIC device GUIDs, IPv4 addresses, long hex tokens, workspace paths in `session.json`, sensitive marker fields (`remote`, `token`, etc.).

**Excluded from volunteer zips:** raw PCAP, event screenshots (by default), maintainer `research_timeline.jsonl` / `research_summary.json`, and `bot.log`.

**What may remain:** public NCSoft hostnames in TLS SNI, opcode names, server→client decoded protocol fields, quest step labels you typed into scenarios. **Screenshots** (if included) can still show your character name on screen — excluded by default.

Upload the resulting **`volunteer-upload-*.zip`** to the project **Discord #capture** channel (link in project docs). Do not send raw capture output folders.

## Calibrate scenario coordinates (optional)

```powershell
python tools\official-capture\scenario_runner.py --calibrate --scenario tools\official-capture\scenario.example.yaml
```

Writes `scenario.calibrated.yaml`.

## Troubleshooting

| Issue | Fix |
|-------|-----|
| `scapy not installed` | `pip install -r tools/official-capture/requirements.txt` |
| `Expected one peer on port 13328` | Be **in world**, not character select |
| F12 ignored | Run terminal as Administrator |
| No Npcap | `live_sniffer.py --netsh` |
| `dumpcap` not found | Install Wireshark; set `dumpcap.executable` in config if non-default |

## Optional decode

If optional `.usmap` mappings are available, `tools/packet_schema.py` can enrich decoded fields in `packets.jsonl`. Volunteers can upload sanitized JSONL without them.