# Захват официального сервера — инструкция для волонтёров

Спасибо, что помогаете исследовательскому проекту Aion2. Эти инструменты **пассивно** записывают трафик официального клиента AION2 и (по желанию) выполняют UI-сценарий или цикл autoplay, чтобы сравнить протокол с нашим тестовым сервером.

**Риск для аккаунта:** автоматизация и перехват трафика на живом официальном сервисе могут нарушать правила NCSoft. Используйте только **одноразовый аккаунт**, потерю которого вы готовы принять.

## Что делает набор

| Инструмент | Назначение |
|------------|------------|
| `live_sniffer.py` | Пассивный TCP (13328 / 13700) + SNI HTTPS → `packets.jsonl` |
| `scenario_runner.py` | UI-чеклист и маркеры сценария в том же логе |
| `autoplay/` | Опциональный бот квестов/боя + кольцевые PCAP через `dumpcap` ([подробнее](autoplay/README.md)) |
| `package_volunteer_upload.py` | **Очищает** сессию и собирает `.zip` для Discord |

Трафик сервер→клиент на 13328 декодируется как в нашем PCAP-пайплайне. Клиент→сервер на 13328 в пассивном захвате остаётся за RC4.

## Требования

- **Windows 10/11**
- Официальный клиент **AION2**, вход на официальный сервер
- **Python 3.11+** в PATH (`python`) или переменная `OFFICIAL_CAPTURE_PYTHON`
- **[Npcap](https://npcap.com/)** (режим совместимости WinPcap)
- **Wireshark** / `dumpcap` в PATH (для autoplay)
- Драйвер **[Interception](https://github.com/oblitum/Interception)** — только для бота autoplay

## Установка

Из корня репозитория:

```powershell
python -m pip install -r tools\official-capture\requirements.txt
python -m pip install -r tools\official-capture\autoplay\requirements.txt
```

## Язык (английский / русский)

По умолчанию **английский**. Переключение:

- **Конфиг:** `language: en` или `language: ru` в `autoplay/config.yaml`
- **CLI:** `--lang en` или `--lang ru`
- **Переменная:** `OFFICIAL_CAPTURE_LANG=ru`

Строки в `lib/locales/en.json` и `lib/locales/ru.json`.

## Первый запуск — мастер настройки

1. Установите зависимости, войдите в мир на тестовом персонаже.
2. Запустите `tools\official-capture\autoplay\run_gui.cmd` **от администратора**.
3. Выберите **ru** или **en**.
4. Откроется **мастер настройки**: снимите области UI (трекер квестов, HP, бой, «чёрный список» кликов). Обязательные шаги — один раз на ваше разрешение экрана.
5. Настройки сохраняются в `autoplay/config.yaml` и `autoplay/templates/`.

Только захват без бота — см. раздел «Сниффер + сценарий» ниже.

## Запуск

### A) Сниффер + сценарий

```cmd
tools\official-capture\start-official-capture.cmd
```

Или вручную:

```powershell
python tools\official-capture\live_sniffer.py --lang ru
python tools\official-capture\scenario_runner.py --lang ru
```

### B) Autoplay + PCAP

```powershell
cd tools\official-capture\autoplay
run_gui.cmd
```

Режимы: **Только запись**, **Запись + бот**, **Без ввода**. Горячие клавиши по умолчанию: **F9** пауза, **F10** стоп.

## Куда пишутся файлы

| Режим | Папка |
|-------|--------|
| Сниффер / сценарий | `tools/official-capture/output/official-capture-...` (или `OFFICIAL_CAPTURE_OUTPUT`) |
| Autoplay | `tools/official-capture/autoplay/sessions/...` |

Файлы: `packets.jsonl`, `markers.jsonl`, `https-endpoints.jsonl`, при необходимости PCAP, `session.json`, `logs/bot.log`.

## Очистка и отправка

**Всегда** упаковывайте перед отправкой:

```powershell
python tools\official-capture\package_volunteer_upload.py --lang ru
python tools\official-capture\package_volunteer_upload.py --autoplay-session tools\official-capture\autoplay\sessions\<папка> --lang ru
```

Дополнительно: `--character-name ИмяПерсонажа` для маскировки имени в логах. **Не** используйте `--include-pcap` без запроса команды — в PCAP есть IP и TLS.

**Маскируем:** email, пути `C:\Users\...`, GUID сетевой карты, IPv4, длинные hex-токены, поля `remote`/`token` и т.п.

**Не попадает в zip:** сырой PCAP, скриншоты (по умолчанию), `research_timeline.jsonl`, `research_summary.json`, `bot.log`.

**Может остаться:** публичные hostname NCSoft в SNI, имена опкодов, декодированные поля сервер→клиент. Скриншоты (если включены) могут показывать имя персонажа — по умолчанию **исключены**.

Загрузите **`volunteer-upload-*.zip`** в канал **Discord #capture** проекта. Не отправляйте необработанные папки захвата.

## Калибровка сценария (опционально)

```powershell
python tools\official-capture\scenario_runner.py --calibrate --scenario tools\official-capture\scenario.example.yaml
```

## Решение проблем

| Проблема | Решение |
|----------|---------|
| Нет scapy | `pip install -r tools/official-capture/requirements.txt` |
| Нет peer на 13328 | Нужно быть **в мире**, не на выборе персонажа |
| F12 не срабатывает | Запуск от администратора |
| Нет Npcap | `live_sniffer.py --netsh` |
| Нет dumpcap | Установите Wireshark |