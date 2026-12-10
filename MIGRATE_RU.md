# Миграция на TipStreamers.bot v2.0.0 для друга

Этот файл нужен, если у вас уже установлена старая версия TipBot из `TipBot-friend-release.zip` и всё настроено.

Заново подключать Twitch, DonationAlerts, OBS и выдавать права не нужно. Миграция сохранит профиль, БД, балансы, авторизацию, команды, triggers, timers, настройки и аватарки.

## Что получится

Новая структура:

```text
C:\TipStreamers.bot\
├── app\           Streamer.bot и TipBot
├── updater\       внешний updater
├── backups\       backups для восстановления
├── updates\       временные файлы обновлений
└── logs\          журналы updater
```

Старый `C:\Streamer.bot` останется нетронутым и закрытым. Не удаляйте его до проверки новой установки.

## 1. Закрыть старый Streamer.bot

Полностью закройте Streamer.bot. Не запускайте его во время миграции.

OBS желательно тоже закрыть. После миграции сначала запускается новый Streamer.bot, затем OBS.

## 2. Распаковать новый ZIP

Распакуйте `TipBot-v2.0.0-friend-release.zip` на рабочий стол или в другую отдельную папку.

Внутри будет папка `TipBot` с `tools`, `bin`, `assets`, `streamerbot` и другими файлами.

Не распаковывайте ZIP внутрь `C:\Streamer.bot` или `C:\TipStreamers.bot`.

## 3. Запустить одну команду

1. Откройте распакованную папку `TipBot`.
2. В адресной строке проводника введите `powershell` и нажмите Enter.
3. Выполните:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File ".\tools\update_tipbot.ps1" -Migrate
   ```

Python, Visual Studio и повторный Import не нужны.

## Что сделает скрипт

- проверит старую установку и отсутствие работающего host;
- создаст staging рядом с новой папкой;
- скопирует старый host в новую `app`;
- сделает backup;
- сохранит `auth.db`, БД, settings, балансы, commands/triggers/timers и аватарки;
- установит новые DLL/admin/updater;
- обновит только разрешённые поля central/wrappers;
- проверит SQLite и отсутствие изменений в старом host;
- атомарно создаст `C:\TipStreamers.bot`;
- запустит новый Streamer.bot.

Дождитесь строк:

```text
Migration verified
Legacy host left untouched
```

Если появилось `UPDATE FAILED`, не запускайте старую и новую копию одновременно. Сохраните текст ошибки и backup.

## 4. Проверить новую установку

1. Убедитесь, что запущен именно:
   ```text
   C:\TipStreamers.bot\app\Streamer.bot.exe
   ```
2. Запустите OBS.
3. Проверьте:
   - Twitch broadcaster/bot подключены;
   - DonationAlerts подключён;
   - `!скокатипов` показывает прежний баланс;
   - `!tip` работает;
   - `Донат` и `Типы` отображаются;
   - `http://127.0.0.1:18765/admin` открывается и показывает v2.0.0;
   - цена, pause и донатный журнал сохранились.

Если OBS показывает старую админку, полностью перезапустите его после запуска нового Streamer.bot.

## 5. Backups

Новые backups находятся в:

```text
C:\TipStreamers.bot\backups\
├── updates\   последние 5 перед автообновлениями
├── sqlite\    последние 10 копий БД
└── manual\    ручные/migration backups, без автоудаления
```

Старый `C:\Streamer.bot` — дополнительный полный откат. После нескольких дней успешной работы его можно удалить вручную, но не во время первоначальной проверки.
