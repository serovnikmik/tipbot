# Обновление TipBot для друга

> **Переход со старой установки `C:\Streamer.bot` на TipStreamers.bot v2.0.0 выполняется одной командой:** `powershell -NoProfile -ExecutionPolicy Bypass -File ".\tools\update_tipbot.ps1" -Migrate`. Полная инструкция — `MIGRATE_RU.md`. Старый host останется нетронутым. Для уже мигрированной v2 используйте обычное обновление ниже без `-Migrate`.

Используйте этот файл, если TipBot уже был установлен ранее. Для первой установки нужен `START_HERE_RU.md`.

## Что сохранится

При правильном обновлении сохраняются:

- зрители, балансы и история `tipbot.db`;
- донатный журнал и пометки тестовых;
- pause и avatar stream sessions;
- цена типов из SQLite;
- Twitch/DonationAlerts OAuth и OBS WebSocket settings;
- avatar cache;
- команды, Actions, таймеры и остальная конфигурация Streamer.bot.

Старые `settings.json`, БД и `auth.db` deploy не перезаписывает. **Свою картинку стримера `rakiyana_avatar_icon.png` после обновления нужно заменить повторно**, потому что assets из нового ZIP перезаписываются.

## Автоматическое обновление из админки

Начиная с v1.4.0, когда в публичном GitHub repository появляется более новый стабильный release, иконка слева от переключателя типов становится подсвеченной и активной. Нажмите её, подтвердите закрытие Streamer.bot и дождитесь завершения updater.

Updater сам скачивает и проверяет пакет, закрывает host, делает backup, обновляет TipBot, сохраняет персональную аватарку и перезапускает host. Не закрывайте updater во время работы. Если host не закрылся или update не прошёл health check, используйте созданный backup/журнал.

Проверка выполняется при открытии `/admin` и раз в 6 часов, пока панель открыта. Если release отсутствует, версия та же/старше или GitHub недоступен, иконка серая; нажатие запускает повторную проверку. При наличии новой версии она подсвечивается зелёным.

**Первую update-capable версию v1.4.0 нужно один раз установить PowerShell-способом ниже.**

## Обновление одним PowerShell-скриптом

1. Полностью закройте Streamer.bot.
2. Распакуйте новую версию в отдельную папку.
3. Внутри папки `TipBot` откройте PowerShell и выполните:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File ".\tools\update_tipbot.ps1"
   ```

Скрипт сам:

- сделает полный backup;
- скопирует новые DLL/assets;
- обновит центральный код и wrappers без Import;
- сохранит пять привязок, actions, triggers, queues, commands и DonationAlerts;
- запустит Streamer.bot после проверки.

Python и повторный Import не нужны. После скрипта останется только повторно заменить свою `rakiyana_avatar_icon.png`, проверить лог и при необходимости перезапустить OBS после запуска Streamer.bot.

Если скрипт сообщил об ошибке, не продолжайте вручную, пока не прочитали причину. Backup будет сохранён под `C:\TipStreamers.bot\backups`.

---

## Ручной вариант, если вы предпочитаете Import

## 1. Сделать backup

1. Полностью закройте Streamer.bot.
2. В отдельное приватное место скопируйте:
   - `C:\TipStreamers.bot\app\data`;
   - `C:\TipStreamers.bot\app\TipBot`.

Backup содержит токены и личные данные. Не отправляйте его никому и не добавляйте в общий ZIP.

## 2. Распаковать новую версию

1. Скачайте новый `TipBot-vX.Y.Z-friend-release.zip`.
2. Распакуйте его в **новую отдельную папку**, например `TipBot-update`.
3. Не удаляйте старую распакованную папку до завершения проверки.
4. Не распаковывайте ZIP поверх `C:\TipStreamers.bot`.

## 3. Скопировать новые файлы

В адресной строке проводника внутри новой папки `TipBot` введите `powershell`, затем выполните:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File ".\tools\deploy_tipbot.ps1" -SkipBuild
```

Дождитесь:

```text
TipBot deployed to C:\TipStreamers.bot\app\TipBot
```

Python, Visual Studio и компилятор не нужны.

## 4. Обновить TipBot actions через Import

1. Запустите Streamer.bot.
2. Нажмите **Import**.
3. Перетащите новый `streamerbot\tipbot.sb` в **Import String**.
4. Оставьте **Overwrite** включённым для TipBot actions и завершите импорт.

По умолчанию Streamer.bot перезаписывает элементы с тем же именем. Повторно импортировать `install.patched.sb` **не нужно**: DonationAlerts OAuth и его текущая интеграция остаются на месте.

Если вы меняли TipBot C# или subActions вручную, сначала сохраните свои изменения отдельно: импорт перезапишет их новой версией.

## 5. Проверить пять ручных привязок

После overwrite импорта проверьте, что привязки на месте. Если какая-то исчезла — создайте её повторно:

| Объект | Привязка |
|---|---|
| `TipBot Chat Message` | Twitch → Chat → Chat Message |
| `TipBot Donation` | Custom → Code Event → `DA: Any donation` |
| `TipBot Startup` | Core → Streamer.bot Started |
| Timer `TipBot Outbox Retry` | Enabled, Repeat, 30 секунд, Lines 0, Action `TipBot Outbox Retry` |
| Timer `TipBot Online Backup` | Enabled, Repeat, 21600 секунд, Lines 0, Action `TipBot Online Backup` |

Проверьте также:

- TipBot actions используют `TipBot State`, Concurrent выключен;
- семь TipBot-команд включены: `!tip`, `!тип`, `!t`, `!скокатипов`, `!датьтипы`, `!остудить`, `!помиловать`;
- `!da_connect` и `!da_start` доступны только Broadcaster, User Permissions пусто;
- `!датьтипы`, `!остудить` и `!помиловать` доступны только Broadcaster и Moderator.

## 6. Проверить персонализацию и OBS

1. Откройте `C:\TipStreamers.bot\app\TipBot\config\settings.json`: ваш `streamerName` должен сохраниться.
2. Повторно замените `C:\TipStreamers.bot\app\TipBot\assets\rakiyana_avatar_icon.png` своей картинкой.
3. Перезапустите Streamer.bot.
4. Проверьте:
   - Browser Source `Донат` — ваша DonationAlerts Group 1 URL;
   - Browser Source `Типы` — `http://127.0.0.1:<port>/overlay`, 620×804;
   - Dock `TipBot` — `http://127.0.0.1:<port>/admin`.
5. Если dock показывает старую страницу, полностью перезапустите OBS после запуска Streamer.bot.

## 7. Проверить обновление

В логах должны быть:

```text
TipBot local overlay: http://127.0.0.1:<port>/overlay
TipBot initialized from its fixed runtime root
```

Проверьте:

- `!скокатипов` — старый баланс сохранился;
- один контрольный `!tip`;
- `!датьтипы` для известного пользователя;
- pause и resume;
- донатную очередь и статистику;
- вкладку «Настройки» — ваши значения из SQLite сохранились;
- backup action создаёт копию под `C:\TipStreamers.bot\backups\sqlite`.

Если обновление включает новую схему БД, она применяется автоматически при startup. Не открывайте мигрированную БД старой DLL: для отката восстанавливайте и программу, и соответствующий backup БД.

## Размер и расположение TipBot Dock

OBS сохраняет размер и позицию dock **на каждом компьютере отдельно** через Qt DockState. В `ExtraBrowserDocks` нет поддерживаемых полей width/height или X/Y, поэтому переносить чужой DockState не нужно: он зависит от мониторов и остальной раскладки.

Чтобы задать стандартный размер на компьютере:

1. Откройте TipBot Dock.
2. Измените его размер и положение мышью.
3. Корректно закройте OBS, чтобы DockState сохранился.
4. При следующем запуске OBS восстановит эти размер и позицию.

Для переноса настроек между разными компьютерами ручное изменение один раз — самый безопасный способ.

## Результат обновления в админке

Начиная с v2.0.1 после перезапуска админка показывает результат последнего updater:

- успешная установка с номером версии;
- ошибка до установки;
- ошибка с восстановлением предыдущей версии;
- критическая ошибка обновления и rollback.

Технические details остаются в `C:\TipStreamers.bot\logs`. Уведомление показывается один раз для каждого результата, без повторов при каждом snapshot.
