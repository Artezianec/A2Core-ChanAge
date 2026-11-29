# Official client autoplay + PCAP segmentation

Windows-only bot that plays the **official** AION2 client unattended, drives input through the **Interception** driver (anti-cheat blocks synthetic APIs), and records **dumpcap** ring buffers on server ports **13328** and **13700** for offline decode.

**Volunteer quick start:** read [../README.md](../README.md) (English) or [../README.ru.md](../README.ru.md) (Russian) for install, sanitization, and Discord upload. Language: `language: en|ru` in `config.yaml`, wizard selector, or `--lang`.

## Prerequisites

| Item | Notes |
|------|--------|
| Windows + your resolution (recalibrate via setup wizard) | Game window title `AION2` |
| Python 3.11+ on PATH | Override with `OFFICIAL_CAPTURE_PYTHON` |
| [Interception driver](https://github.com/oblitum/Interception) | Install + reboot; `interception-python` |
| Wireshark / `dumpcap` on PATH | Ring capture `-b duration:600` |
| Npcap | Same as parent `official-capture` tooling |

```powershell
cd <repo>\tools\official-capture\autoplay
python -m pip install -r requirements.txt
```

Default devices in `config.yaml`: keyboard `0`, mouse `12` — adjust for your PC. The bot sends **Ctrl+Shift** once at start to force **EN** keyboard layout.

## How to run

Install deps, log into the official client, then use the GUI (recommended) or CLI. Run **as Administrator** so dumpcap and global hotkeys work. Default hotkeys: **F9** pause, **F10** stop (`hotkeys` in `config.yaml`).

```powershell
cd <repo>\tools\official-capture\autoplay
run_gui.cmd
# or: python gui.py --lang en
```

GUI modes: **Capture only**, **Capture + bot**, **Dry-run**. On first start, the **setup wizard** opens (English or Russian per `language` / UI selector).

CLI:

```powershell
C:\Python312\python.exe main.py --config config.yaml
C:\Python312\python.exe main.py --mode capture_only
C:\Python312\python.exe main.py --dry-run
```

| Hotkey | Action |
|--------|--------|
| **F12** | Pause / resume (Пауза) |
| **Ctrl+F12** | Stop (Стоп) |

## Template capture workflow

With the game visible at the desired UI state:

```powershell
C:\Python312\python.exe capture_template.py dialog_accept 920 750 120 40
```

Writes `templates/dialog_accept.png` (never overwrites; suffixes if name exists). Reference templates in `config.yaml` under `templates:` with `threshold` and `region`.

Placeholder regions and template filenames ship in `config.yaml`; **detection will not work until you capture real PNGs** on your monitor layout.

## Session layout

```
sessions/YYYYMMDD-HHMM/
  raw/                    # dumpcap ring_*.pcapng
  001_quest-<slug>/
    manifest.json
    packets.jsonl         # split by decoder + segmenter
    HHMMSS_dialog.png     # event screenshots
  decode/                 # temporary decoder output
logs/bot.log
```

When a new quest becomes active (quest tracker template), a new numbered folder is created. Closed ring files trigger the external decoder; packets are appended to quest folders by UTC timestamp.

## Safety (enforced)

- **Region blacklist** (`blacklist_regions`): blocks clicks in shop, paid resurrection, chat, settings areas (configure rects).
- No chat typing, purchases, settings, or ToS accept clicks in handlers.
- Death: **free resurrection only** — no paid-res clicks; handler is wait-only.
- Auto-pause if the cursor moves without bot action (human at desk).

## Config reference (main keys)

| Key | Purpose |
|-----|---------|
| `interception.*` | Device IDs and layout hotkey |
| `dumpcap.*` | `dumpcap` path, ports, ring seconds, NIC |
| `decoder.command` | argv prefix to decode each closed pcap |
| `regions.*` | Client-coordinate ROIs for vision |
| `templates.*` | PNG name, match threshold, region key |
| `blacklist_regions` | Hard-ban click targets |
| `quests.*` / `combat.*` / `skills_ui.*` | Keys and placeholder click points |
| `bot.stuck_*` | 45 s no visual change → jump/turn/re-click; then return scroll |
| `vision.ocr.enabled` | Optional `easyocr` / `tesseract` (template match is primary) |

## Tests (pure Python)

```powershell
C:\Python312\python.exe -m unittest discover -s tests -p "test_*.py"
```

## Modules

| File | Role |
|------|------|
| `gui.py` | Tkinter control panel (start/pause, templates, combat config) |
| `main.py` | Loop, hotkeys, human pause, orchestration |
| `config_util.py` | Config save + template status helpers |
| `input.py` | Interception keyboard/mouse + blacklist guard |
| `vision.py` | `mss` capture, OpenCV templates, optional OCR |
| `states.py` | Screen states, handlers, stuck recovery |
| `capture.py` | dumpcap ring buffer |
| `segmenter.py` | Quest folders, manifests, packet split |
| `capture_template.py` | ROI → PNG helper |

## Legal / account risk

Automation on the live official service may violate NCSoft terms. Use only disposable accounts you accept losing (same guidance as parent `official-capture`).