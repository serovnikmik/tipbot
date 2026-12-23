# TipBot для Twitch + Streamer.bot + DonationAlerts

> **Для передачи другу и чистой установки начните с `START_HERE_RU.md`.** Для обновления старой установки используйте `UPDATE_RU.md`. Изменения каждой версии записываются в **`CHANGELOG_RU.md`**. Этот файл содержит подробную техническую документацию.

Локальный Windows-бот начисляет зрителям бесплатные и платные «типы», списывает их командами чата и показывает **`ник_пользователя типнул RAKIYANA`** в собственном loopback HTML-оверлее OBS. Донаты DonationAlerts остаются в прежней интеграции. Имя стримера и правила начисления настраиваются.

> На основном компьютере локальный overlay уже развёрнут в `C:\TipStreamers.bot\app` и назначен источнику OBS **`Типы`**. Для нового компьютера само наличие ZIP не означает, что импорт, OAuth или OBS уже настроены. Не запускайте развёртывание поверх работающего Streamer.bot и не переносите другу `auth.db`, токены или личный профиль.

## Графический установщик 2.0.35

`src/TipBotInstaller` — framework-only WinForms/net48 x64 мастер **`TipStreamersSetup.exe`** для чистой установки. Он содержит friend ZIP как embedded resource, скачивает официальный Streamer.bot **1.0.7** по версионному HTTPS URL и проверяет pinned size **28 304 542 bytes** + SHA256 `47a4e56f7a8a3e5f09ec16a5ba14c50e034dd98d67d2dc1ec89a671994c1f5c5`. Пользователь выбирает fixed drive; InstallRoot создаётся как `<диск>:\TipStreamers.bot`, все AppRoot/TipBot/updater/backups/logs пути выводятся из него. Существующий InstallRoot не перезаписывается. Вложенные произвольные каталоги не предлагаются из-за фиксированных относительных framework-reference путей Streamer.bot.

Имя канала валидируется до скачивания и любых записей. Preflight/error logging не создаёт InstallRoot или `logs`: журнал разрешён только после того, как установщик сам создал root либо начал установку. Пустая первая попытка поэтому не приводит к ложному «InstallRoot already exists» при повторном запуске.

Мастер создаёт профиль Streamer.bot 1.0.7 из двух проверенных `.sb`: 15 Actions, 2 queues, 2 Broadcaster-only DA commands, 3 host triggers и 2 Timed Action. Перед записью сохраняются `actions.json`, `commands.json`, `settings.json`, `obs.json`; запись атомарна и при ошибке восстанавливает исходные байты. `websockets.autoStart` включается только на `127.0.0.1:8080`; HTTP server не требуется. OBS connection 0 записывается с `obsVersion=1`, auto-connect/reconnect/default.

Twitch вход выполняется официальным **Login** в окне Streamer.bot; мастер использует `GetBroadcaster` только для проверки аккаунтов и не получает OAuth-токены. Поддерживается фактический response `platforms.twitch` с `broadcastUserId`/`botUserId` и списками `connected`/`disconnected`. Для теста разрешён один аккаунт в Broadcaster и Bot Account (`UsesSameAccount`); отдельный бот остаётся рекомендацией для постоянной работы. Поле имени уточняет «просто ник», а кнопка называется **«Проверить подключение к Twitch»**. DonationAlerts запускается через WebSocket `DoAction` на `-- DonationAlerts Autorization`. Готовность проверяется по non-secret persisted `da.donation.reconciliation.baseline.v1=1`: обычный OAuth не сохраняет `daUserId`, поэтому прежняя проверка была ложной. Access/refresh/socket tokens не читаются. OAuth page объясняет callback и отсутствие связи с Group1, позволяет получить fresh link после125s без parallel listeners и открыть `app\logs`. OBS использует отдельный obs-websocket v5 handshake и создаёт `Типы` 620×804 с `reroute_audio` + Monitor and Output, а также optional `Донат` из личной Group 1 URL. При частичном сбое созданные мастером inputs удаляются.

OBS password и Group 1 имеют collapsible **«Где взять?»** с текстом и embedded images. OBS использует трёхстраничную галерею реальных screenshots из `src/TipBotInstaller/HelpImages` с `<`/`>` и подписями шагов; assets можно редактировать и пересобрать. Connect Info sanitized: password и весь QR перекрыты. DA пока использует generated bitmap схему. Страница использует AutoScroll. Group 1 пустая по умолчанию: без неё типы/OAuth работают, а `Донат` не создаётся. `SetupValidation.DonationAlertsUrl` удаляет zero-width formatting chars, разрешает empty и выдаёт отдельные sanitized ошибки для whitespace, length и формата без вывода token. `--ui-smoke` проверяет nickname label, Twitch button, expanded cards, все три OBS gallery pages/images/scrolling и сохраняет screenshots в `tools/obj`.

`HostController` восстанавливает существующее скрытое/свёрнутое окно при **«Открыть Streamer.bot»**: перечисляет top-level windows точного PID, выполняет `ShowWindowAsync(SW_RESTORE)` и `SetForegroundWindow`; при tray-only состоянии повторно запускает exe для штатной single-instance активации. Перед graceful close окно также восстанавливается, а close confirmation обрабатывается через Windows UI Automation (`OkButton`/`Yes`). Принудительный kill не используется. Журнал `InstallRoot/logs/TipStreamersSetup.log` не содержит OBS password, DonationAlerts URL или OAuth-токены.

Сборка и проверки:

```bash
python tools/package_friend_release.py
python tools/package_friend_release.py --verify
python tools/package_tipstreamers_setup.py
dotnet run --project tests/TipBotInstaller.Tests/TipBotInstaller.Tests.csproj -c Release -p:Platform=x64
dotnet run --project tests/TipBotInstaller.Tests/TipBotInstaller.Tests.csproj -c Release -p:Platform=x64 -- --host-smoke
./deploy/TipStreamersSetup-v2.0.35.exe --verify-payload
./deploy/TipStreamersSetup-v2.0.35.exe --verify-host-download
```

`--host-smoke` создаёт disposable official host, первый профиль, включает loopback API, применяет installer profile, запускает реальные TipBot DLL/SQLite/admin/overlay и проверяет WebSocket GetActions/GetBroadcaster + контрольный DoAction tip. Глубокий test path требует временные framework-reference copies из-за относительных reference paths Streamer.bot; production `C:\TipStreamers.bot\app` этого workaround не использует. Live установка и аккаунты не затрагиваются. Полный OAuth/OBS сценарий проверяется отдельно в Windows VM.

## 1. Назначение и архитектура

Поток событий:

```text
Twitch Chat Message / команды ─┐
                               ├─> тонкие C# actions Streamer.bot
DonationAlerts socket/events ──┘          │
                                          ├─> TipBot.dll ─> SQLite data/tipbot.db
OBS connection 0 (признак эфира) ─────────┘          │
                                                     └─> persistent outbox
                                                            │
                                                            v
                                      LocalOverlayService (127.0.0.1)
                                                            │
                                                            v
                                  отдельный Типы Browser Source в OBS
```

- **Streamer.bot 1.0.7** принимает сообщения, команды и события DonationAlerts. Блокирующая очередь **TipBot State** последовательно выполняет все одиннадцать TipBot actions.
- **TipBot.dll + SQLite** атомарно хранят пользователей по Twitch user ID, балансы, ежедневные начисления, дедупликацию `msgId`/`daId` и outbox. Это не отдельный сервис: адаптеры не создают процессы, worker threads или собственные таймеры. Центральный named method не имеет compile-time ссылок/типов TipBot/System.Data.SQLite: в собственном AppDomain он загружает native `e_sqlite3.dll`, затем явно `Assembly.LoadFrom(System.Data.SQLite.dll)` и `Assembly.LoadFrom(TipBot.dll)`, а engine/DTO/results вызывает через reflection. Десять wrappers содержат только один `CPH.ExecuteMethod`, после которого всегда возвращают `true`; `false` обработанного C# больше не подавляет native-ответ.
- По умолчанию новый зритель получает **3 ежедневных и 3 дополнительных типа** одной атомарной initial-записью. Начиная с2.0.10 initial free/paid настраиваются в админке только для будущих пользователей. В следующие локальные календарные дни — ещё 1 daily за первое сообщение **во время эфира**, с настраиваемым максимумом (default3). Существующие пользователи не получают backfill. Эфир определяется через `CPH.ObsIsStreaming(0)`; ошибка OBS трактуется как «не в эфире».
- `!tip`, `!тип`, `!t` списывают сначала бесплатный, затем платный тип. `!скокатипов` отвечает **`@ник: x/3, дополнительных: y`**. Сопоставление этих команд Basic/Exact, поэтому `!test` не является `!t`.
- `!датьтипы имя_пользователя x` — отдельная native Basic/**Start** команда только для broadcaster/moderator. Она принимает ровно два аргумента после фразы, допускает `@` перед именем и целое `x` от 1 до 1 000 000. Цель ищется по точному normalized login/display name среди уже существующих пользователей; lurker не создаётся. Начисляются только дополнительные/платные типы, без списания типа, alert/outbox или повторного начисления по тому же `msgId`. Подтверждение: **`@ник: начислено N дополнительных типов. теперь x/3 + y типов`**.
- `!остудить @ник` и `!помиловать @ник` — отдельные native Basic/**Start** команды Broadcaster/Moderator для локального запрета/разрешения новых типов. Они не являются Twitch timeout/ban, не меняют баланс и работают только с существующим пользователем. Заблокированная попытка `!tip` получает **`ты типать не можешь`**, без списания/ledger/outbox; daily, донаты и старая очередь продолжаются.
- Текстовый донат известного боту зрителя с отдельным ключевым словом даёт `3 * floor(сумма_RUB / 50)` платных типов. Неизвестный/неоднозначный ник, audio-донат, отсутствие слова или сумма менее 50 ₽ не дают начисления. Повторный `daId` не начисляется повторно.
- После успешного списания claimed outbox передаётся в `LocalOverlayService`. Enqueue **не делает ack**: строка сохраняет исходный claim token и остаётся claimed, пока браузер после exit-анимации не вызовет `/complete`. Entry/hold/exit дополнительно имеют timer fallback, поэтому пропущенное `animationend` не оставляет alert зависшим. Создание lifecycle предшествует изолированному запуску аудио. Reload/crash не подтверждает показ; существующий claim lease и 30-секундный host timer восстанавливают элемент с теми же ID, цветом и palette index. Ошибка enqueue имеет прежние retry/dead-letter правила. После startup адаптер через существующий OBS connection 0 один раз запрашивает `refreshnocache` для `Типы`; при disconnect повторяет перед следующим outbox dispatch.
- Типы больше **не вызывают DonationAlerts Custom Alerts**. DonationAlerts donation events, донатный Browser Source и начисление платных типов не изменены. Локальный renderer повторяет claimed alert после lease, поэтому crash между фактическим показом и `/complete` может дать повторный показ: exactly-once при падении браузера невозможно гарантировать.

## 2. Требования

На компьютере оператора нужны:

1. Windows x64, **.NET Framework 4.8**, **Streamer.bot 1.0.7**, OBS Studio.
2. Streamer.bot, развёрнутый в записываемой локальной папке **`C:\TipStreamers.bot\app`** (не синхронизируемый сетевой/облачный каталог). Адаптер выводит пути относительно `app`: TipBot находится в `app\TipBot`, backups — в соседнем `backups`, updater — в `updater`.
3. Подключённые в Streamer.bot Twitch **broadcaster** и **Bot Account**. Перед установкой аргумента `%tipBotResponse%` C# вызывает `CPH.TwitchGetBot()` и `CPH.TwitchGetBroadcaster()` и пишет в Info sanitized `TipBot response diagnostic: bot-ready=true/false` и `broadcaster-ready=true/false` (login только при доступной identity), чтобы сопоставить каждый native response с точным guard state; отправку выполняют native **Twitch → Chat → Send Message to Channel** subactions (`type=10`) с `useBot=true`, `fallback=false`, без pin. Перед проверкой переаутентифицируйте Bot Account и убедитесь, что его авторизация актуальна и содержит scope **`user:write:chat`**. Офлайн-проверка подтверждает только deterministic native-схему и guard: фактическую отправку от bot нужно проверить отдельным live-тестом. При startup до outbox recovery адаптер вызывает `CPH.TwitchGetBot()` и пишет sanitized `bot-ready`/`login`: `false` означает, что bot-only sends завершатся до Helix; `true` подтверждает лишь доступность identity/login, но не token/scope/Helix/native send. `broadcaster-ready=false` также означает ранний выход native send даже при отправке от bot; `true` подтверждает только доступность broadcaster identity/login. Эти флаги не описывают **EventSub**: подключение, subscriptions и доставка событий независимы и могут работать при `false` либо быть неисправны при `true`. Диагностика не отправляет сообщения/токены и логирует исключения только по типу.
4. OBS WebSocket, настроенный как соединение **0** в Streamer.bot, и запущенный OBS во время начисления ежедневных типов.
5. DonationAlerts с основной валютой аккаунта **RUB** и его Alerts Browser Source в OBS для донатов. Для типов создаётся отдельный локальный Browser Source (раздел 8); Custom Alerts variation для типов больше не используется.
6. Для установки из готового friend ZIP — Windows PowerShell 5.1+; компилятор на компьютере друга не нужен. Python 3.10+ нужен только для необязательных `patch_live_commands_and_chat.py` / `patch_live_central_reflection.py` / `patch_live_admin_grant.py` / `patch_live_da_oauth.py` / `patch_live_roles_bot_alert.py` / `patch_live_native_chat.py` над уже импортированным профилем.
7. Только для сборки из исходников: .NET SDK, поддерживающий `net48` reference assemblies, и Python 3.10+. Сборка и тесты выполняются локально, без запуска live host.

Фиксированные runtime-пути:

| Назначение | Путь |
|---|---|
| DLL | `C:\TipStreamers.bot\app\TipBot\bin`: `TipBot.dll`, `System.Data.SQLite.dll`, `e_sqlite3.dll`, `System.Net.WebSockets.Client.dll`, `System.Net.WebSockets.dll`, `System.Runtime.Serialization.dll`, `System.Runtime.Serialization.Formatters.dll`, `System.Runtime.Serialization.Json.dll`, `System.Runtime.Serialization.Primitives.dll`, `System.Runtime.Serialization.Xml.dll` |
| Настройки | `C:\TipStreamers.bot\app\TipBot\config\settings.json`; публичный шаблон `config\extension.local.example.json` |
| БД | `C:\TipStreamers.bot\app\TipBot\data\tipbot.db` |
| Online backups | `C:\TipStreamers.bot\backups\sqlite` |
| Overlay/assets | `C:\TipStreamers.bot\app\TipBot\overlay`, `C:\TipStreamers.bot\app\TipBot\assets` |
| Admin panel | `C:\TipStreamers.bot\app\TipBot\admin\index.html`, URL `/admin` на том же loopback port |
| Avatar cache | `C:\TipStreamers.bot\app\TipBot\data\avatars\<twitchUserId>.png` |
| Root updater | `C:\TipStreamers.bot\updater\TipBotUpdater.exe` |
| Update/manual backups | `C:\TipStreamers.bot\backups\updates`, `backups\manual` |
| Update work/logs | `C:\TipStreamers.bot\updates`, `C:\TipStreamers.bot\logs` |

Общий корень `C:\TipStreamers.bot` содержит соседние `app`, `updater`, `backups`, `updates` и `logs`. Обычный update меняет только `app`; root updater и backups не перезаписываются. Update backups хранят последние 5, SQLite — последние 10, manual не удаляются автоматически.

`e_sqlite3.dll` — нативная x64 библиотека: она копируется в `bin`, но не добавляется как managed reference. Все десять runtime DLL находятся только в изолированном `C:\TipStreamers.bot\app\TipBot\bin`. Центральный адаптер загружает native SQLite → managed SQLite → TipBot по абсолютным путям и использует только reflection; wrappers assemblies не загружают. **Копии в `C:\TipStreamers.bot\app` или `C:\TipStreamers.bot\app\dlls` не нужны и не входят в deployment.**

## 3. Что находится в friend ZIP

ZIP раскрывается в папку `TipBot`:

```text
TipBot/
  README.md, THIRD_PARTY_NOTICES.md, MANIFEST.sha256
  bin/                 десять runtime DLL, без packages/obj и test output
  config/settings.json
  config/extension.local.example.json   публичный выключенный шаблон без секретов
  overlay/index.html
  admin/index.html   панель пользователей, очереди, статистики и pause
  assets/          frame/icons, Radiance Light, Ui_coins.mp3
  streamerbot/         install.patched.sb, затем tipbot.sb, и их .sha256
  tools/deploy_tipbot.ps1
  tools/update_tipbot.ps1   одна команда обновления без Python/Import
  tools/patch_live_commands_and_chat.py
  tools/patch_live_admin_grant.py
  tools/patch_live_central_reflection.py
  tools/patch_live_da_oauth.py
  tools/patch_live_roles_bot_alert.py
  tools/patch_live_native_chat.py
  tools/native_chat_schema.py
  tools/adapter_isolation.py
  docs/                CPH contract, validation, upstream/provenance
  licenses/            MIT и Public Domain notices
```

В ZIP нет исходников, тестовых caches, `.git`, NuGet packages, `auth.db`, токенов, `data/*.db`, backups, logs и personal global variables. Включён только публичный `config/extension.local.example.json`; реальный `config/extension.local.json` с credentials не копируется и не входит в пакет. `MANIFEST.sha256` покрывает каждый файл пакета; рядом с ZIP создаётся SHA256 всего архива.

## 4. Офлайн-сборка, тесты и воспроизводимый ZIP

Эти команды выполняются **в корне исходного проекта**, не внутри распакованного runtime ZIP. Они не обращаются к работающему Streamer.bot, Twitch, DonationAlerts или OBS.

### Git Bash

```bash
export DOTNET_CLI_HOME="$PWD/.dotnet-home"
export NUGET_PACKAGES="$PWD/.nuget/packages"
export DOTNET_CLI_TELEMETRY_OPTOUT=1

dotnet build src/TipBot/TipBot.csproj -c Release --nologo -p:Platform=x64
python tools/prepare_syntax_validation.py
dotnet build tools/SyntaxValidation.csproj -c Release --nologo
python tools/run_oauth_listener_regression.py
dotnet build tools/AdapterSyntaxValidation.csproj -c Release --nologo -p:Platform=x64
dotnet build tools/WrapperSyntaxValidation.csproj -c Release --nologo -p:Platform=x64
python tools/build_patched_sb.py
python tools/build_tipbot_sb.py
python tools/validate_tipbot_contract.py
python tools/test_da_oauth_patch.py
python tools/test_central_reflection_patch.py
python tools/test_commands_and_chat_patch.py
python tools/test_admin_grant_patch.py
python tools/test_roles_bot_alert_patch.py
python tools/test_native_chat_patch.py
python tools/run_host_loader_smoke.py
dotnet test TipBot.sln -c Release --nologo -p:Platform=x64
python tools/package_friend_release.py
python tools/package_friend_release.py --verify
```

После первого успешного restore все `dotnet build/test` можно запускать с `--no-restore`, чтобы не обращаться за пакетами. `prepare_syntax_validation.py` создаёт только compile-only копии в `tools/obj`; исходники core/adapters/integration не изменяются.

`build_patched_sb.py` проверяет approved SHA256 исходного релиза и локального `integration.cs`, затем детерминированно строит patch. `build_tipbot_sb.py` проверяет SHA256 patch, схему импорта, fixed IDs, команды, framework-only references, встроенный C#, deterministic indexes/fields трёх native type-10 responses и empty-guards, отсутствие TipBot/SQLite compile types и центральный порядок native SQLite → managed SQLite → TipBot. `AdapterSyntaxValidation.csproj` и `WrapperSyntaxValidation.csproj` компилируют центральный адаптер и wrappers без references на TipBot/System.Data.SQLite. `run_host_loader_smoke.py` выполняет центральный код в отдельном net48 AppDomain с реальными Release DLL/config и временной БД, а CPH stubs не делают network calls. Скрипт упаковки использует строгий allowlist и отказывается при лишних/запрещённых файлах.

Проверить существующий пакет без пересборки:

```bash
python tools/package_friend_release.py --verify
```

Для проверки воспроизводимости запустите упаковку дважды при неизменных входах: имя, байты ZIP и SHA256 должны совпасть. Timestamps ZIP фиксированы, порядок entries и `MANIFEST.sha256` отсортированы.

## 5. Безопасное развёртывание в `C:\TipStreamers.bot\app`

### Из исходного проекта

1. Сделайте резервную копию профиля Streamer.bot штатным **Backup** и дополнительно сохраните его `data` при закрытой программе. Отдельно сохраните существующие `C:\TipStreamers.bot\app\TipBot\config` и `data`, если они есть.
2. **Оператор сам полностью закрывает Streamer.bot** и проверяет, что окно/host завершён. Скрипт никогда не останавливает и не запускает host; при обнаружении процесса он завершится с ошибкой.
3. Из корня проекта выполните:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File tools/deploy_tipbot.ps1
   ```

   Скрипт собирает Release/x64, создаёт `bin`, `data/avatars`, `config`, `backups`, копирует DLL, `overlay/index.html` и whitelist assets. Существующий `settings.json` не перезаписывается. Кешированные аватары и БД не удаляются.

### Из friend ZIP

1. Проверьте SHA256 ZIP, распакуйте его, откройте PowerShell в полученной папке `TipBot`.
2. Сделайте backup; **оператор закрывает Streamer.bot**.
3. Разверните готовые бинарники без сборки:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\deploy_tipbot.ps1 -SkipBuild
   ```

`-SkipBuild` в friend ZIP использует его локальный `bin`. В исходном проекте тот же флаг использует предыдущий Release/x64 output. Не копируйте DLL вручную поверх запущенного host.

## 6. Импорт: строго два отдельных шага

1. Запустите Streamer.bot после завершения deploy.
2. Нажмите **Import**, перетащите `streamerbot\install.patched.sb` в **Import String** (или вставьте его содержимое) и подтвердите **Import**. Дождитесь завершения.
3. Только затем тем же способом отдельно импортируйте **`streamerbot\tipbot.sb`**. Порядок нельзя менять: TipBot вызывает методы patched DonationAlerts integration.
4. Не заменяйте первый файл оригинальным `install.sb`: нужен patch с `oauth-custom_alert-store`, `daId`, `daCreatedAt` и `SendCustomAlert`.
5. Откройте C# в **`-- DonationAlerts Code` → `DonationAlert Method Collection`** и **`TipBot Code` → `TipBot Method Collection`**, скомпилируйте/сохраните. У обоих должно быть включено **Precompile on Application start**. Не переименовывайте actions/code blocks и не добавляйте им executable triggers: `TipBot Code` сам по себе не является событием.
6. В **Commands** включите upstream **`!da_connect`** и **`!da_start`**: в release-импорте обе выключены. Для каждой сохраните разрешение **только группе `Broadcaster`**, удалите унаследованные индивидуальные `Permitted Users` и не добавляйте `Everyone`/всех зрителей. Иначе любой пользователь чата сможет инициировать OAuth/watcher. Проверьте, что семь TipBot native commands **`TipBot !tip`**, **`TipBot !тип`**, **`TipBot !t`**, **`TipBot !скокатипов`**, **`TipBot !датьтипы`**, **`TipBot !остудить`** и **`TipBot !помиловать`** enabled. Каждая содержит ровно один alias; первые три связаны с `TipBot Tip Command` тремя type-401 triggers. У `!датьтипы`, `!остудить` и `!помиловать` Mode = Basic, Location = Start, Grant Type = Allow, Permitted Groups = только `Broadcaster` и `Moderator`, Permitted Users пуст. У четырёх остальных TipBot команд Location = Exact.

Перед импортом можно сверить `.sb` с приложенными `.sha256`:

```powershell
Get-FileHash .\streamerbot\install.patched.sb -Algorithm SHA256
Get-FileHash .\streamerbot\tipbot.sb -Algorithm SHA256
Get-Content .\streamerbot\install.patched.sb.sha256, .\streamerbot\tipbot.sb.sha256
```

### Offline-patch подтверждённых chat/command fixes

Для уже импортированного профиля со старой multi-alias командой `TipBot !tip` **полностью закройте Streamer.bot** и выполните из корня исходного проекта или распакованного friend ZIP:

```bash
python tools/patch_live_commands_and_chat.py
```

Скрипт дважды проверяет закрытый host, SHA256 `tipbot.sb` и точные текущие deterministic IDs. Он создаёт byte-копии `actions.json` и `commands.json` с суффиксом `.pre-tipbot-commands-chat-<timestamp>.bak`, сокращает существующую команду до `!tip`, добавляет deterministic `TipBot !тип` и `TipBot !t`, задаёт ровно три type-401 bindings на `TipBot Tip Command`, обновляет central `byteCode`/`references` и семь wrappers из последнего `tipbot.sb`. Оба JSON атомарно записываются с UTF-8 BOM и проверяются после записи. Chat/Donation/Startup/timer triggers, `!скокатипов`, весь DonationAlerts code/commands, queues и остальные настройки сохраняются. Повторный запуск на уже обновлённом профиле допускается. Не запускайте patch при работающем host.

### Closed-host patch `!датьтипы` для уже настроенного профиля

Если четыре текущие TipBot команды и host bindings уже настроены, повторный импорт не нужен. **Полностью закройте Streamer.bot**, затем из корня исходного проекта или распакованного friend ZIP выполните:

```bash
python tools/patch_live_admin_grant.py
```

Скрипт дважды требует закрытый host, проверяет SHA256 `tipbot.sb`, текущие deterministic action/command/subAction/trigger IDs и blocking **TipBot State**. Он создаёт byte-копии `actions.json` и `commands.json` с суффиксом `.pre-tipbot-admin-grant-<timestamp>.bak`, обновляет central и семь существующих wrappers из последнего import, добавляет ровно один deterministic **`TipBot Admin Grant`** action и одну **`TipBot !датьтипы`** команду (либо идемпотентно обновляет уже добавленный action). Команда имеет Basic/**Start**, Twitch-only, Allow **`Broadcaster` + `Moderator`**, пустой Permitted Users; action получает один type-401 trigger и ту же blocking queue. Оба JSON атомарно записываются с UTF-8 BOM и полностью сверяются после записи. Все существующие triggers/timers/queues, DonationAlerts code/commands/settings и остальные команды сохраняются. При host lock или работающем `Streamer.bot.exe` patch отказывается до записи; сам host он не останавливает и не запускает.

### Offline-patch центрального reflection adapter и wrappers без повторного импорта

Если старая версия `tipbot.sb` уже импортирована, ручные triggers настроены и схема пяти single-alias commands (включая `!датьтипы`) уже актуальна, новый импорт не обязателен. **Полностью закройте Streamer.bot**, затем из корня исходного проекта или распакованного friend ZIP выполните:

```bash
python tools/patch_live_central_reflection.py
```

Скрипт дважды проверяет отсутствие `Streamer.bot.exe` и lock file, сверяет SHA256 нового `tipbot.sb`, схему `C:\TipStreamers.bot\app\data\actions.json`, точные deterministic IDs/names девяти TipBot actions и central subAction, command triggers (включая `TipBot Admin Grant`), а также наличие существующих host triggers на Chat Message/Donation/Startup. Он сохраняет byte-копию `actions.json.pre-tipbot-central-reflection-<timestamp>.bak`, меняет **только `byteCode` и `references` центрального `TipBot Code` плюс `byteCode` всех восьми wrappers**, атомарно пишет JSON с UTF-8 BOM и повторно проверяет все поля и неизменные counts actions/queues/triggers. Disposable fixture подтверждает поддержку текущего профиля с **15 actions/15 triggers**: admin action/command metadata, оба exact diagnostic actions/subactions/triggers, существующий DonationAlerts native response, все три TipBot native type-10 response subactions и empty guards, commands, timers, queues и вся текущая конфигурация сохраняются byte-for-byte. Сам patch не изменяет `commands.json`, triggers, queues, timers или центральный DonationAlerts code. Уже обновлённый код допускается (идемпотентный повтор). После успешного patch запустите host и выполните smoke-тест; DLL остаются только в изолированном `TipBot\bin`. Не запускайте patch при работающем host.

### Offline-patch только DonationAlerts OAuth listener

Если patched DonationAlerts уже импортирован и настроены triggers, для исправления OAuth listener повторный import не нужен. **Полностью закройте Streamer.bot** и выполните:

```bash
python tools/patch_live_da_oauth.py
```

Скрипт дважды требует закрытый host, проверяет SHA256 `install.patched.sb`, схему и точные IDs `-- DonationAlerts Code` / `DonationAlert Method Collection`. Он создаёт `actions.json.pre-da-oauth-<timestamp>.bak` и заменяет **только central `byteCode`**. `precompile`, `references`, Update Checker, каждый action/subAction ID, triggers, queues, commands, timers и весь TipBot code сохраняются; запись атомарна и проверяется после завершения. Не запускайте скрипт при работающем host.

### Combined closed-host patch: admin roles + Bot Account + pending custom alert

Для текущего профиля с уже добавленным `!датьтипы` полностью закройте Streamer.bot и выполните:

```bash
python tools/patch_live_roles_bot_alert.py
```

Скрипт дважды проверяет закрытый host, SHA256 обоих deterministic imports и точные IDs. Он создаёт `actions.json.pre-tipbot-roles-bot-alert-<timestamp>.bak`, обновляет TipBot central `byteCode`/`references`, **все восемь** TipBot wrapper `byteCode` и DonationAlerts central `byteCode`. Больше ничего не меняется: каждый ID, trigger, command, native permission, timer, queue и unrelated field сохраняются, `commands.json` не открывается для записи. Запись атомарна (UTF-8 BOM), полностью проверяется после завершения; повторный запуск идемпотентен. Тест `tools/test_roles_bot_alert_patch.py` выполняется только на disposable fixture, не на live `C:\TipStreamers.bot\app`.

После patch всё равно нужны live-проверки: broadcaster/moderator/viewer для `!датьтипы`, переаутентифицированный Bot Account с `user:write:chat` и видимый ответ, а также реальный pending custom alert в OBS/Last alerts.

### Closed-host patch native chat responses

Для текущего профиля ровно с **13 actions/13 triggers** полностью закройте Streamer.bot и выполните `python tools/patch_live_native_chat.py`. Скрипт создаёт `actions.json.pre-tipbot-native-chat-<timestamp>.bak`, проверяет текущий профиль/checksum/IDs, обновляет central и все восемь wrappers, а на **`TipBot Tip Command`**, **`TipBot Balance Command`** и **`TipBot Admin Grant`** добавляет или идемпотентно заменяет ровно один deterministic native `type=10` response после C# wrapper. Поля: `text=%tipBotResponse%`, `useBot=true`, `fallback=false`, оба pin=`false`. Перед response находится documented native **If/Else → Is Null or Empty → True: Break** guard, поэтому успешный tip и duplicate admin grant не вызывают Twitch API с пустым текстом. Остальные TipBot actions остаются code-only; существующий native response DonationAlerts, все triggers/commands/timers/queues и unrelated данные сохраняются. Запись атомарна (UTF-8 BOM) и полностью проверяется после записи. Тест `tools/test_native_chat_patch.py` использует только disposable fixture; live patch в этой задаче не запускался.

## 7. Ровно пять ручных trigger/timer bindings

Native command bindings уже находятся в `tipbot.sb`. Следующие пять привязок создаются вручную, потому что их payload не выдумывался офлайн. Для actions: **Actions → выбрать action → Triggers → Add**; включите trigger и сохраните.

| № | Где | Точная настройка |
|---|---|---|
| 1 | Action **`TipBot Chat Message`** | **Twitch → Chat → Chat Message**, Enabled. Только один generic chat binding. Action лишь создаёт пользователя/начисляет daily; он не исполняет команды. Не добавляйте второй generic action для `!tip` или `!скокатипов`. |
| 2 | Action **`TipBot Donation`** | **Custom → Code Event**, код **`DA: Any donation`** (после регистрации patched integration он отображается под Custom/DonationAlerts/Donations). Не привязывайте это mutation action одновременно к exact/range events. |
| 3 | Action **`TipBot Startup`** | **Core → Streamer.bot Started**, Enabled. Инициализирует DLL/settings/БД и один раз восстанавливает outbox при запуске host. |
| 4 | **Services → Timers**, создать **`TipBot Outbox Retry`** | Enabled; **Repeat**; non-random; **Interval = `30` seconds**; **Lines = `0`**; Action = **`TipBot Outbox Retry`**. |
| 5 | **Services → Timers**, создать **`TipBot Online Backup`** | Enabled; **Repeat**; non-random; **Interval = `21600` seconds (6 часов)**; **Lines = `0`**; Action = **`TipBot Online Backup`**. |

Таймеры не отправляют сообщения в чат. Native `type=10` responses импортируются только на Tip/Balance/Admin Grant; ничего дополнительно привязывать к ним не нужно. Не назначайте timer/trigger на **`TipBot Code`**. Проверьте, что все TipBot actions используют blocking **`TipBot State`**, `Concurrent` выключен, а OBS connection **0** указывает на нужный OBS.

## 8. Локальный OBS overlay типов

1. Разверните новые DLL/assets и запустите `TipBot Startup`. В логе будет точный URL. По умолчанию production URL — **`http://127.0.0.1:18765/overlay`**; если порт занят, сервис выбирает следующий свободный из 100 высоких портов и пишет фактический URL в лог. Listener привязан только к `127.0.0.1`; не пробрасывайте его в интернет.
2. В OBS замените URL существующего источника **`Типы`** на фактический `/overlay` (это ручной шаг, скрипты не меняют OBS). Задайте viewport **620×804** — по размеру всей четырёхслотовой overlay-области. Включите **Control Audio via OBS** и выберите Audio Monitoring → **Monitor and Output**, чтобы звук одновременно слышал оператор и попадал в эфир/запись. Настройте отдельную громкость. Источник **`Донат`** и DonationAlerts Alerts widget не меняйте.
3. `/overlay` использует четыре фиксированных слота 620×192, pending FIFO, 9 s hold, entry/exit вправо и сдвиг нижних блоков вверх. `/queue.json` отдаёт active/pending без claim tokens. `/complete?id=...` принимает только POST и является единственным ack boundary после exit. `/assets/...` ограничен whitelist frame/icons/font/sound и числовых cached avatar IDs.
4. Визуальный demo-режим с фейковыми пользователями доступен только при явном **`/overlay?demo=1`**. Он не читает production outbox и не вызывает `/complete`. Обычный `/overlay` никогда не создаёт demo-события.
5. Аватар запрашивается через `CPH.TwitchGetExtendedUserInfoById`, при пустом результате/ошибке — через login fallback. Успешная HTTPS-картинка до 5 MiB сохраняется в `data\avatars\<twitchUserId>.png`; ошибка/timeout/отсутствие URL даёт `twitch-profile-icon.png`. Очередь не падает из-за аватара, URL/tokens не логируются. Удалите конкретный cache-файл при закрытом host, если нужно принудительно обновить аватар.
6. Цвет берётся из официального chat `color` только в формате `#RRGGBB`; snapshot нормализуется в uppercase. Иначе выбирается сохранённый transactional цикл из восьми цветов. SQLite migration **v2** добавляет nullable metadata и сохраняет v1 rows.
7. Проверьте один блок, четыре активных, ожидание пятого, 9 s, exit, сдвиг и звук. Затем перезагрузите Browser Source: незавершённые элементы не ack и возвращаются по claim lease. Кратковременный повтор после crash между показом и completion является известным ограничением exactly-once.
8. `assets/tip-frame-empty.png` создаётся из оригинального `tip-frame.png`: очищаются только interiors портретов и полосы старых ников, а `TIPPED`, осколки/`50`, фон и тонкие рамки сохраняются. Для повторной генерации из исходников используется `python tools/build_tip_frame_empty.py`.

Сервис находится внутри `TipBot.dll` и использует `HttpListener` async callbacks: отдельного процесса, dedicated thread, timer или OBS plugin нет. `Dispose` и AppDomain unload закрывают listener; очередь в памяти не заменяет SQLite outbox.

### OBS TipButton marker и синхронизация с Extension 0.0.2

Добавьте отдельный Browser Source с именем **`TipButton`**:

- URL: `http://127.0.0.1:18765/extension/marker`;
- viewport: **112×50**;
- начальная позиция на canvas1920×1080: **X=40, Y=6**;
- Positional Alignment: **Top Left**;
- rotation 0, crop 0, Bounds Type: None.

Marker использует тот же PNG и `opacity:.85`, что и Extension. При включённом Extension bridge TipBot читает `GetVideoSettings`, `GetCurrentProgramScene`, `GetSceneItemList` и `GetSceneItemTransform` через существующий `CPH.ObsSendRaw(...,0)`, без отдельного OBS password/connection. Раз в секунду позиция и rendered width/height нормализуются к base canvas и передаются локальным WSS в EBS. `GET /api/layout` даёт initial state новым viewers, Twitch PubSub обновляет уже открытые overlays. Изменение X/Y/W/H в OBS меняет percentage `left/top/width/height` кнопки в Extension0.0.2.

Поддерживается только direct Program Scene browser source с alignment Top Left, rotation0, crop0 и Bounds None. При missing/invalid source или disconnect сохраняется последний валидный layout, а tipping продолжается. Текущий `Типы` alert source не затрагивается.

## 8.1. Admin-панель типов

Начиная с2.0.26 все TipBot chat commands проходят через один generic `TipBot Chat Message` dispatcher. Aliases и ответы хранятся в SQLite `app_state` и редактируются через **«Настройки» → «Настройка команд»** без Import и новых native commands. Полный актуальный список находится в `COMMANDS_RU.md`.

## 8.1. Admin-панель типов

Откройте `http://127.0.0.1:<port>/admin` в браузере либо добавьте тот же URL через **OBS → Docks → Custom Browser Docks**. Это операторская страница, а не Browser Source: она не попадает в эфир. Listener остаётся loopback-only; не пробрасывайте его наружу.

- **Пользователи:** avatar thumbnail + modal, forced cache refresh, daily и additional. Компактные `− / +` меняют ровно один additional через SQLite transaction, не создают alert/outbox и не опускают баланс ниже нуля. Начиная с2.0.13 отдельный такой же stepper меняет daily на1: не ниже0 и не выше текущего runtime cap. Оба используют requestId, retry и canonical user response. В2.0.14 длинные ники занимают максимум12ch с мягким fade; клик открывает полный ник во fixed popover поверх таблицы, повторный клик закрывает его. При значении больше `100000` UI показывает `>100000`, core `long` balance не ограничивается. Карандаш слева от аватарки открывает приватную заметку: просмотр, редактирование с подсветкой, сохранение/отмена icon-only кнопками. Заметка до 1000 символов хранится в `users.admin_note` (schema v5), переживает restart и не попадает в overlay, чат или Extension. Lock слева-сверху меняет `users.tip_blocked` (schema v6): заблокированные avatar/nick помечаются красным с badge «Типы заблокированы» под ником; баланс и существующая очередь не меняются. В Users показывается только displayName, а `@login` отображается сверху окна заметки. Начиная с2.0.15 пользователи отсортированы по `MAX(ledger_id)` последнего успешного типа: последний типнувший выше, никогда не типнувшие расположены внизу по нику. В2.0.16 клик по балансу открывает подсвеченное numeric-only поле с полностью выделенным raw value: Enter/blur сохраняет валидное absolute value, Escape отменяет, а локальные −/+ работают и во время редактирования. Daily ограничен runtime cap, paid допускает `0..Int64.MaxValue`; snapshots не затирают draft. Snapshot и ответ сохранения настроек используют один ordered reader; неудачные попытки и другие ledger events порядок не меняют.
- **Очередь типов:** последние 50 успешных tip activations из ledger, ник, локальное время и короткий статус из outbox: **Очередь / Готово / Ошибка** (для missing — `—`). Статус read-only и не меняет очередь.
- **Очередь донатов:** последние 50 валидных donation events с суммой, временем и исходом. Кнопка **«Тестовый»** исключает донат только из статистики, не меняя уже выданные типы, balances или ledger.
- **Статистика:** сумма положительных `paid_delta` только от donation events с `is_test=0`, без daily/admin grants/spends, а также `donationRevenueRub` — сумма RUB только для journal `Credited` с `is_test=0`, посчитанная в C# `decimal`.
- **Настройки** (до2.0.9 — «Цена»): с2.0.18 три карточки с формулами и динамическими примерами — донатная награда `Y ₽ → X типов`, ежедневное пополнение/максимум и стартовые free/additional для новых пользователей. Есть live summary, dirty indicator и общее сохранение. Цена сохраняется в `app_state` и применяется к будущим донатам; `/admin/api/donation-rate` сохранён. Общий `POST /admin/api/settings` с requestId атомарно обновляет X/Y, cap и initial values. Cap increase не делает backfill; cap decrease переносит free excess в paid с сохранением total и ledger reason `daily-cap-decrease`. Initial values влияют только на новых пользователей. Users и chat balance используют runtime `DailyCap`. Начиная с2.0.11 `dailyGrant` настраивает размер ежедневного начисления (default1, 0 отключает), а фактический grant ограничивается `min(dailyGrant, dailyCap-free)`. В2.0.21 отдельная карточка **«Аватарка стримера»** хранит полный original и позволяет обрезать его в редакторе; сервер создаёт412×234 PNG, а overlay получает актуальный `streamerAvatarUrl`.
- **On/off:** persisted `app_state.tips_paused` (schema v3). Во время pause новые `!tip`/`!тип`/`!t` получают ответ и не меняют balance/ledger/outbox; старая очередь продолжает completion, а daily, donations и admin grants продолжают работать. Состояние сохраняется после restart.

`GET /admin/api/snapshot` возвращает version/users/recent/donations/pause/stats/pricing/dailyCap/initialFree/initialPaid; каждый user содержит приватную `note` и `tipBlocked`. Пять компактных вкладок рассчитаны на dock 720×540 без горизонтального скролла в donations. `/admin/api/pause`, `/admin/api/paid` с Twitch ID, `delta=±1` и UUID `requestId`, а также `/admin/api/avatar` используют POST query parameters. `POST /admin/api/user/note` принимает Twitch ID и UUID `requestId` в query, а заметку — в strict UTF-8 `text/plain` body до 4000 bytes. Начиная с2.0.16 `/admin/api/daily` и `/admin/api/paid` принимают либо legacy `delta=1|-1`, либо absolute unsigned decimal `value`; одновременная передача запрещена. Value использует тот же requestId dedupe, пишет только фактическую разницу в ledger и не создаёт zero-delta запись. Paid, note и `POST /admin/api/user/tip-block?userId&blocked=0|1&requestId=UUID` operations идемпотентны по `requestId`. Все admin POST требуют `X-TipBot-Local: 1`, фактический loopback Host и same-origin Origin/Sec-Fetch-Site, если эти headers присутствуют; CORS не разрешается. Avatar refresh сохраняет старый cache при ошибке и возвращает versioned URL. В активной stream session аватар обновляется один раз для каждого пользователя при его первом типе; повторные типы используют cache, OBS errors не сбрасывают session.

## 8.2. Обновления из GitHub Releases

Под заголовком `TipBot` отображается текущая assembly informational version. Иконка слева от pause проверяет публичный `serovnikmik/tipbot` latest stable release при открытии панели и раз в 6 часов, пока панель открыта. Она активна только при более новом `vX.Y.Z` с exact ZIP+SHA256 assets.

После подтверждения `POST /admin/api/update/apply` запускает только canonical `TipBotUpdater.exe`. `GET /admin/api/update/status` читает newest sanitized status из InstallRoot/logs; админка один раз показывает toast об успешном обновлении, ошибке или rollback после перезапуска. Внешний updater сам повторно проверяет GitHub candidate, SHA256/MANIFEST/ZIP allowlist, gracefully закрывает host, выполняет backup/deploy/actions patch, сохраняет персональную аватарку, запускает host и проверяет health. При ошибке после записи восстанавливает data+TipBot вместе. Постоянного updater process/timer нет.

Первая версия с этой механикой — v1.4.0, её нужно один раз установить через `update_tipbot.ps1`. Публикация releases описана в `GITHUB_RELEASE_RU.md`. SHA256/MANIFEST — integrity checks, не независимая подпись издателя.

## 8.3. Статический макет

`mockups/tipbot-admin.html` остаётся отдельной демонстрационной страницей без production API. Production использует `admin/index.html`.

## 9. DonationAlerts: OAuth и донатные алерты

### OAuth через `!da_connect`

1. Убедитесь, что импортирован именно `install.patched.sb`, C# скомпилирован, а `!da_connect` и `!da_start` enabled **только для `Broadcaster`**, без индивидуальных разрешённых пользователей и без доступа всех зрителей.
2. **Владелец DonationAlerts сам** пишет `!da_connect` **один раз** в чате своего канала и подтверждает доступ в открывшемся браузере. На подтверждение отводится **до 2 минут (120 секунд)**; не повторяйте команду, пока текущая авторизация ожидает callback. Для stock setup отдельное DA application создавать не нужно: используется registered client интеграции.
3. Повторите авторизацию при переходе со старой stock интеграции: прежний token мог не содержать новый scope.
4. Ожидаемый набор scopes: **`oauth-donation-index`**, **`oauth-user-show`**, **`oauth-donation-subscribe`**, **`oauth-goal-subscribe`** и обязательный **`oauth-custom_alert-store`**.
5. Loopback redirect: **`http://127.0.0.1:8554/donationAlertsRedirectUri/`**. Не пробрасывайте порт 8554 в интернет и не открывайте его наружу.
6. Если двухминутное ожидание истекло без callback, завершите ожидание и только затем при необходимости запустите новую авторизацию одной командой `!da_connect`. Если автозапуск не произошёл после успешной авторизации, используйте `!da_start`. В Debug logs успешное подключение подтверждают `Authorized successfully`, `Subscribed to the channel`, `Waiting for a message`; один только `Background Watcher started` недостаточен. Отсутствие постоянного watcher в Pending Actions нормально.

Ошибка **`invalid_scope`** означает, что registered DonationAlerts application не разрешает `oauth-custom_alert-store`; это вопрос регистрации приложения, а не настройки TipBot/settings.json.

### Донатный Alerts widget

Обычные donation events по-прежнему используют настроенный DonationAlerts Alerts Browser Source и прежние groups/variations. Не заменяйте его URL локальным оверлеем. Старый `SendCustomAlert` сохранён в patched DonationAlerts integration для совместимости, но production `DispatchOne` его больше не вызывает.

### `Ui_coins.mp3`

Локальный overlay сам проигрывает `/assets/Ui_coins.mp3` при появлении блока. Вкладка **«Настройки» → «Звук уведомления»** позволяет изменить громкость, прослушать текущий файл и заменить его на собственный MP3/WAV/OGG до16 MiB через кнопку или drag-and-drop. Пользовательский файл и громкость сохраняются при обновлениях; **«По умолчанию»** возвращает исходный MP3 и громкость50%. Стандартная громкость —50%. Она задаётся как `HTMLAudioElement.volume` внутри overlay, а не как громкость файла или OBS mixer. Начиная с2.0.35 host сам запрашивает **«Обновить кэш текущей страницы»** для Browser Source **`Типы`** после подключения к OBS. Включите звук именно Browser Source **`Типы`**, проверьте mixer track и громкость. Загрузка файла в DonationAlerts variation для типов больше не нужна. Исходный MP3 проверен: 1,59 с, 44,1 kHz, mono, 128 kbps.

## 10. `settings.json`

По умолчанию:

```json
{
  "targetCurrency": "RUB",
  "donationUnitRub": 50,
  "paidTipsPerUnit": 3,
  "freeBalanceCap": 3,
  "streamerName": "RAKIYANA",
  "keywords": [ "тип", "типы", "типов" ],
  "busyTimeoutMilliseconds": 5000
}
```

| Поле | Смысл |
|---|---|
| `targetCurrency` | Только `RUB`; сумма берётся из `daAmountConverted`, локальная валютная конвертация не выполняется. |
| `donationUnitRub` | Bootstrap-шаг доната, по умолчанию 50 ₽. Вкладка «Цена» может сохранить runtime override в SQLite; старые начисления не пересчитываются. |
| `paidTipsPerUnit` | Bootstrap-количество дополнительных типов за шаг, по умолчанию 3. Вкладка «Цена» может сохранить runtime override в SQLite. |
| `freeBalanceCap` | Потолок ежедневных типов, по умолчанию 3; стартовый баланс нового зрителя — 3 daily + 3 additional. |
| `streamerName` | Имя в алерте; друг должен заменить `RAKIYANA` на своё. |
| `keywords` | Регистронезависимые отдельные whitespace-delimited токены. `тип` подходит, `типография` и `тип,` — нет. Каждый элемент — одно слово без пробелов. |
| `busyTimeoutMilliseconds` | SQLite busy timeout, по умолчанию 5000 мс. |

Файл читается один раз при инициализации. После изменения `C:\TipStreamers.bot\app\TipBot\config\settings.json` **перезапустите Streamer.bot**. Не храните в этом JSON пароли, access/refresh tokens или OAuth client secrets.

## 11. Backup и восстановление

### Что создаётся автоматически

- Timer `TipBot Online Backup` каждые 6 часов вызывает SQLite online backup в `C:\TipStreamers.bot\backups\sqlite`.
- Каждый `tipbot-*.db` проходит `PRAGMA integrity_check` и `PRAGMA foreign_key_check`; хранятся последние **10** копий. Не копируйте активную БД простым файловым копированием вместо этого механизма.
- Эти копии содержат балансы и историю, но **не заменяют backup профиля Streamer.bot** и не содержат его OAuth `auth.db`.

### Перед обновлением

При закрытом Streamer.bot скопируйте в отдельное защищённое место его профиль `C:\TipStreamers.bot\app\data`, а также `C:\TipStreamers.bot\app\TipBot\data\tipbot.db` и `config\settings.json`. Дополнительно оставьте последний проверенный online backup. Не помещайте эти копии в friend ZIP.

### Восстановить балансы TipBot

1. Полностью закройте Streamer.bot.
2. Сохраните текущую `data\tipbot.db` под другим именем, чтобы не потерять более новые данные.
3. Выберите проверенный `backups\tipbot-....db`, скопируйте его как **`data\tipbot.db`**. Если рядом остались старые `tipbot.db-wal`, `tipbot.db-shm` или journal, не смешивайте их с восстановленной копией: при закрытом host переместите sidecars вместе со старой БД.
4. Восстановите отдельно нужный `settings.json`, запустите host и проверьте startup logs, балансы и новый online backup.

Восстановление всего профиля Streamer.bot делайте его штатной процедурой и только на том же владельце/установке. Не восстанавливайте чужие `auth.db`, token/global variables на компьютере друга.

## 12. Проверка после установки

Сначала используйте отдельный/забэкапленный профиль и контролируемые тестовые события:

1. **Чат и daily:** сообщение вне эфира создаёт нового пользователя с 3 daily + 3 additional без второго daily; сообщение в эфире в следующий локальный день добавляет только 1, не выше 3. Проверьте сохранение после restart.
2. **Команды:** все алиасы `!tip`, `!тип`, `!t` через три отдельные native commands; бесплатные расходуются первыми; `!скокатипов` использует формат `@ник: x/3, дополнительных: y`, а ручная выдача — `@ник: начислено N дополнительных типов. теперь x/3 + y типов`. `!test` не должен срабатывать, одно сообщение не должно вызывать команду дважды. Быстрые параллельные команды не дают отрицательного баланса. Успешный tip не должен создавать пустое/служебное chat-сообщение. Перед приёмкой ответов переаутентифицируйте Bot Account с актуальным `user:write:chat` и подтвердите видимое live-сообщение именно от bot без broadcaster fallback.
3. **Донаты:** известный заранее написавший в чат Twitch user, ник DonationAlerts точно совпадает; текст содержит отдельное `тип`. Проверьте 49 ₽ → 0, 50 ₽ → 3, 99 ₽ → 3, 149 ₽ → 6, 150 ₽ → 9 и 49,99/99,99/149,99 ₽ по значению invariant `49.99`/`99.99`/`149.99`. Затем unknown donor, отсутствие слова, `тип,`, audio и повтор того же `daId`. При Windows-культурах de-DE/ru-RU точечные значения должны распознаваться неизменно, а `49,99` и grouped `1.234,56`/`1,234.56` — отклоняться, а не становиться 4999.
4. **Converted amount:** основная валюта DA — RUB. В безопасном argument inspection проверьте реальное `daAmountConverted` (`amount_in_user_currency`), не выводя tokens/полные payload. Producer передаёт numeric `double` в invariant round-trip формате; adapter принимает только invariant decimal без group separators. Для другой валюты используется конвертация DonationAlerts, а не расчёт TipBot.
5. **Алерт:** после успешного типа в источнике `Типы` виден локальный блок с нужными никами/цветами/аватарами и слышен `Ui_coins.mp3`. Проверьте entry, ровно 9 s hold, exit и `/complete` только после анимации. В БД до completion статус остаётся `claimed`; DonationAlerts Last alerts новый тип не должен содержать. При reload до lease остаётся claim, затем retry сохраняет metadata. Adapter делает `ClaimOutbox(Limit=1)` непосредственно перед enqueue: crash не расходует attempts остальных items.
6. **Recovery/timers:** оставьте pending outbox, перезапустите host, проверьте startup recovery и 30-секундный timer. Проверьте six-hour backup вручную запуском action и integrity сообщение в логе.
7. **OBS queue:** проверьте 1–4 блока, FIFO pending, появление пятого после completion и сдвиг вверх. Donation → tip и tip → donation используют независимые Browser Sources; их общий FIFO не гарантируется. Проверьте отсутствие дубля типов в DonationAlerts.
8. **Admin grant:** broadcaster и moderator могут выполнить `!датьтипы @KnownUser 5` при любом поддерживаемом documented представлении (bool/string `isBroadcaster`/`isModerator`, int/string role, broadcaster ID match); viewer и отсутствие валидных authorization args отклоняются. Полный `message`, если он есть, обязан быть ровно `!датьтипы target amount`; иначе `rawInput` принимает как `target amount`, так и `!датьтипы target amount`, а `input0` игнорируется. `!датьтипыfake` в любом источнике отклоняется. 0, отрицательные, дробные, лишние аргументы и `x > 1000000` также отклоняются без начисления. Unknown/lurker получает понятный ответ и не создаётся. Повтор того же `msgId`, регистр имени, restart, paid-only/free-unchanged, отсутствие alert/outbox и корректный новый paid balance проверяются отдельно. Старые exact `!tip`/`!тип`/`!t` не затрагиваются Start-командой.
9. **Reconnect/init:** разорвите/восстановите DA socket. Recovery выполняется до subscribe и повторно после subscribe до чтения buffered live events; при неудаче первого baseline subscribe отменяется до reconnect, чтобы свежий buffered event не поглотила история. Первый проход лишь задаёт baseline/cutoff без credit старой истории, а новый донат во время инициализации должен dispatch ровно один раз. Затем history читается до конца (defensive cap **100 pages** с сохранённым API rate limit). При cap/ошибке pagination сохраняется `da.donation.reconciliation.gap.v1=1` и выводится prominent **ATTENTION / INCOMPLETE**: это не normal complete recovery. Live/backfill text donation без валидного converted amount не помечается seen и повторяется при следующем recovery; ноль не подставляется. Другие donation types и goal/media handlers сохраняют прежнюю семантику; после mark-seen их trigger/adapter ошибки не являются автоматически retryable, поэтому проверяйте логи. SQLite остаётся постоянной защитой от повторного credit.

Офлайн regression suite: **133 passed, 0 failed, 0 skipped (net48)** плюс отдельные **12 updater checks**. на момент текущей validation. Отдельный net48 loopback harness проверяет one-shot/disposal OAuth timer, единственный in-flight flow и защиту нового listener от stale callback; disposable fixture проверяет closed-host patch. Roslyn compile-only проверки не заменяют компиляцию и приёмку в реальном Streamer.bot.

## 13. Troubleshooting

| Симптом | Что проверить |
|---|---|
| Host запущен, deploy отказывается | Это защита. Оператор закрывает Streamer.bot сам; не завершайте процесс скриптом принудительно. |
| Центральный C# не компилируется | У `TipBot Code` только framework references `mscorlib`/`System`/`System.Core`, без TipBot/System.Data.SQLite/Microsoft.CSharp; исходник reflection-only. Десять runtime DLL лежат в `C:\TipStreamers.bot\app\TipBot\bin`, платформа x64/.NET Framework 4.8. У wrappers только `mscorlib` и один named-method dispatch. |
| `FileNotFoundException` для TipBot/SQLite при named-method `CPH.ExecuteMethod` | Обновите центральный code/references и восемь wrappers из нового `tipbot.sb` либо при закрытом host запустите `python tools/patch_live_central_reflection.py`. Центральный адаптер сам загружает absolute native `e_sqlite3.dll` → `System.Data.SQLite.dll` → `TipBot.dll` в своём AppDomain; wrapper `LoadFrom` больше не используется. Копирование DLL в корень/`dlls` не требуется; после исправления перезапустите host. |
| Нет startup/БД | Binding **Core → Streamer.bot Started** на `TipBot Startup`; settings существует и валиден; каталоги `data`/`backups` доступны на запись. |
| Нет видимого ответа на `!скокатипов`/`!tip` | Центральный `SendChat` должен перед установкой `tipBotResponse` писать Info `TipBot response diagnostic` с bot-ready/broadcaster-ready и login только для nonnull identity; на Tip/Balance/Admin Grant после wrapper должны стоять native empty-guard и `type=10` с `%tipBotResponse%`, `useBot=true`, `fallback=false`. Примените `patch_live_native_chat.py` при закрытом host. Переаутентифицируйте configured **Bot Account**, проверьте актуальный scope `user:write:chat` и подключение. `broadcaster-ready=false` также блокирует native send до Helix даже для bot. Успешный tip намеренно не отправляет chat response. |
| Ни один из трёх tip-алиасов не срабатывает | Не используйте одну multi-alias команду. Должны быть три отдельные enabled Basic/Exact Twitch-only native commands и три type-401 triggers; примените `patch_live_commands_and_chat.py` к старому профилю при закрытом host. |
| `!t` ловит `!test` или команды дублируются | Каждая команда Basic/Exact с одним alias; на action ровно три Command Triggered для tip; generic Chat Message не исполняет команды; нет второго самодельного command action. |
| Нет ежедневного начисления | OBS connection 0 активен и реально streaming; новый день — локальная дата ПК; cap = 3; сообщение пришло после запуска/подключения triggers. |
| Нет начисления за донат | Только `DA: Any donation` на `TipBot Donation`; тип `text`; известный точный ник; отдельное keyword; сумма из `daAmountConverted`; `daId` не был обработан ранее. |
| `invalid_scope` после `!da_connect` | Registered DA app должен разрешить `oauth-custom_alert-store`; patch импортирован первым; авторизацию инициирует владелец повторно. |
| OAuth listener закрылся без callback | Одна попытка ждёт до 120 секунд; дождитесь завершения и лишь потом при необходимости выполните `!da_connect` ещё раз. Не запускайте параллельные попытки. Для старого импорта примените `patch_live_da_oauth.py` при закрытом host. |
| Типы не видны в OBS | Проверьте startup log с фактическим `http://127.0.0.1:<port>/overlay`, URL/видимость источника `Типы`, наличие `overlay/index.html` и assets, а также `/queue.json` на том же ПК. Claimed rows ждут browser `/complete`; expired lease возвращает их retry. Донатный источник этот URL не использует. |
| Тип повторился после reload/crash | До завершения exit нет ack; это ожидаемая at-least-once recovery по claim lease. Не подтверждайте запись вручную. Для обычного завершения проверьте POST `/complete` и отсутствие потери связи. |
| `!датьтипы` не начисляет | Команда enabled, Basic/**Start**, один type-401 trigger на `TipBot Admin Grant`, native Allow только Broadcaster/Moderator, action в blocking TipBot State. Код принимает независимые documented host-признаки: `isBroadcaster`/`isModerator` как bool или строку `true`, `role` как int/string (`4` broadcaster, `3` moderator), либо совпадение `userId` с `broadcastUserId`; отсутствие всех валидных признаков и viewer отклоняются. Если доступен полный `message`, требуется ровно `!датьтипы имя_пользователя x`; иначе `rawInput` может содержать `имя_пользователя x` или полную команду. `input0` не используется; `x=1..1000000`; цель должна уже существовать в локальной БД. |
| Нет звука | Доступен `/assets/Ui_coins.mp3`; Browser Source `Типы` не muted, включён **Control Audio via OBS**, mixer track активен. Для локального прослушивания и эфира выберите Audio Monitoring → **Monitor and Output** (при `Monitoring Off` оператор звук не услышит). Autoplay/громкость проверяются на реальном OBS. |
| Дубли донатов/алертов | `DA: Any donation` теперь всегда emit для каждого валидного доната, а exact/range — дополнительно. Держите mutation action только на Any, чтобы не делать лишние submissions; если ошибочно привязать его и к exact/range, SQLite всё равно дедуплицирует `daId`. Проверьте лишние variations/Browser Sources. |
| Backup не создан | Права на `backups`, свободное место, timer Repeat/21600/Lines 0 и action name; смотрите ошибку без публикации приватных данных. |

Для DA Debug ориентируйтесь на `-- Donation Alerts:` messages. Для TipBot логи содержат operation/argument/outbox ID/exception type, но не должны содержать OAuth tokens, donation text, converted amount или полные sensitive payloads.

## 14. Безопасность и передача другу

- Передавайте **только сгенерированный `deploy\TipBot-friend-release.zip`** и его SHA256, желательно checksum по независимому каналу. Не архивируйте `C:\TipStreamers.bot\app\data` или весь live profile.
- Никогда не передавайте `auth.db`, access/refresh tokens, OAuth codes, личные global variables, `tipbot.db`, backups и logs. Не публикуйте их в чате, screenshots или issue. Token в upstream/patch используется интеграцией внутри host и не помещается в TipBot settings.
- Друг распаковывает чистый ZIP, меняет `streamerName` в `config\settings.json`, развёртывает с `-SkipBuild`, импортирует оба `.sb` в заданном порядке и создаёт пять bindings. Затем включает `!da_connect`/`!da_start` **только для Broadcaster**, **сам подключает свои Twitch broadcaster/bot accounts и сам выполняет `!da_connect` для своего DonationAlerts**. Авторизация на компьютере владельца не переносится.
- На компьютере друга должны быть его OBS connection 0, его RUB DonationAlerts и отдельный Browser Source для обычных донатных alerts. Типы используют локальный `Типы` Browser Source; Custom Alerts variation и загрузка звука типов в DonationAlerts больше не нужны. Часовой пояс настраивать в JSON не нужно: используется локальная дата его Windows.
- Чистый friend transfer не переносит балансы. Если балансы нужно намеренно мигрировать, это отдельная операция: оба host закрыты, передаётся только нужный `tipbot.db`/проверенный backup по защищённому каналу, а не в общем ZIP; `auth.db` и tokens по-прежнему не переносятся.
- Права на `Ui_coins.mp3` для публичной redistribution подтверждаются отдельно; см. `THIRD_PARTY_NOTICES.md`.

Дополнительные офлайн-документы в пакете: `docs\CPH_API.md` (аргументы/методы), `docs\VALIDATION.md` (границы проверок), `docs\DonationAlerts-Upstream.md` и `docs\PROVENANCE.md` (upstream). Официальные ссылки сохранены внутри этих документов.
