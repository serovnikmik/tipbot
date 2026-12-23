# Журнал версий TipBot

Здесь фиксируются пользовательские изменения каждой версии. Новые версии добавляются сверху. Перед публикацией Release обновить статус версии и проверить, что `VERSION`, журнал и GitHub Release совпадают.

## 2.0.35 — стабильный GitHub Release

### Добавлено

- Новый самодостаточный **`TipStreamersSetup.exe`** для чистой Windows x64 установки: встроенный проверенный TipBot package, скачивание официального Streamer.bot **1.0.7** с pinned size/SHA256 и установка root updater.
- На первом экране выбирается диск установки: `<диск>:\TipStreamers.bot`. Все производные пути обновляются вместе с InstallRoot. Имя канала проверяется до скачивания/записей; preflight/error logging больше не создаёт InstallRoot и не вызывает ложное «папка уже существует» при повторе.
- Графический мастер: имя канала, официальный Twitch **Login** для канала/бота в Streamer.bot, проверка OBS WebSocket, автоматический профиль, DonationAlerts OAuth через локальный `DoAction`, создание Browser Source **`Типы`** и необязательного **`Донат`**.
- Автоматически создаются 15 Actions, `TipBot State`, две Broadcaster-only DonationAlerts-команды, три Action Trigger, два Timed Action, OBS connection 0 и loopback Streamer.bot WebSocket `127.0.0.1:8080`. Ручные Import/Commands/Actions/Timers больше не нужны для чистой установки.
- Профиль записывается атомарно с manual backup и byte-exact rollback; существующая `C:\TipStreamers.bot` не перезаписывается. OBS sources получают cleanup при частичном сбое, OAuth/health можно повторить.
- На финальном экране доступны открытие админки и контрольный тип. Twitch access/refresh tokens установщик не получает; OBS password не пишется в журнал; DonationAlerts проверяется по `da.donation.reconciliation.baseline.v1=1`.
- **«Открыть Streamer.bot»** теперь восстанавливает существующее скрытое/свёрнутое окно через Win32 и выводит его на передний план вместо no-op. При tray-only состоянии используется повторный запуск для single-instance активации. Закрытие host тоже сначала восстанавливает окно и затем обрабатывает confirmation.
- **«Проверить Twitch»** использует фактические поля `platforms.twitch.broadcastUserId`/`botUserId` и `connected`/`disconnected`. Для теста можно войти одним аккаунтом в Broadcaster и Bot Account; отдельный бот остаётся рекомендацией для постоянной работы.
- Поле имени уточняет **«просто ник, без @ и ссылки»**, кнопка переименована в **«Проверить подключение к Twitch»**. OBS/DA получили collapsible **«Где взять?»** с текстом и визуальными схемами, AutoScroll и отдельными UI-smoke screenshots.
- Group 1 URL явно необязательна: пустое поле не мешает типам/OAuth, но `Донат` создаётся только при ссылке. Добавлены zero-width normalization, точные sanitized ошибки whitespace/формата и regression test фактического DonationAlerts widget URL.
- OBS help заменён на редактируемую трёхстраничную галерею реальных screenshots из `src/TipBotInstaller/HelpImages`: Enable WebSocket Server → Server Settings → Connect Info. Третий asset sanitized: plaintext password и весь QR полностью перекрыты. UI-smoke переключает все три страницы и сохраняет их screenshots.
- Исправлена ложная бесконечная проверка `daUserId`: обычный DA OAuth его не сохраняет. Readiness использует non-secret `da.donation.reconciliation.baseline.v1=1`. OAuth page объясняет callback и независимость от Group1, содержит fresh-link retry после125s без parallel auth и кнопку `app\logs`; финальный экран показывает «DonationAlerts: подключён».

### Исправлено

- **Overlay типов:** вход, удержание, выход и `/complete` теперь имеют timer fallback в дополнение к `animationend`. Пропущенное событие анимации в Chromium OBS больше не оставляет тип бесконечно в `claimed`.
- Создание карточки и её жизненный цикл устанавливаются **до** запуска звука. Синхронная ошибка `Audio`, отклонённый Promise и старый вариант `play()` без Promise изолированы и не могут прервать alert; выбранные URL/громкость сохраняются.
- После запуска host адаптер через существующий OBS connection 0 один раз вызывает `PressInputPropertiesButton` → `refreshnocache` для Browser Source **`Типы`**. При отсутствии подключения попытка повторяется перед следующим outbox dispatch, поэтому обновлённый HTML не остаётся заменённым старым cached JavaScript.
- В `TipStreamersSetup-v2.0.35.exe` встраивается именно финальный friend ZIP с этим исправлением; установщик не скачивает старую версию TipBot отдельно.

### Проверки

- Installer tests **7/7**: реальный friend payload/manifest/deploy, exact profile/bindings, rollback, OBS auth vector, Twitch response fixtures, ZIP traversal, official Streamer.bot release pin.
- Clean disposable host-smoke PASS: официальный Streamer.bot 1.0.7 → generated profile → реальные TipBot DLL/SQLite/admin/overlay → WebSocket `GetActions`/`GetBroadcaster` → контрольный `DoAction` tip и ledger → скрытие и восстановление окна через `HostController.Start`. Тест использует временную папку и не меняет live `C:\TipStreamers.bot`.
- Финальный friend ZIP: 47 entries, 2257106 bytes, SHA256 `4e8e24fa5f34f73b6491bb5ec06f3630250eefbb86e87b6b5ab48a7504a370c5`. `TipStreamersSetup-v2.0.35.exe`: 2387456 bytes, SHA256 `eddd86980eacac3aaa217b5a0d55065a9e6d71254fd61752036f58e8a5251c0c`; embedded payload побайтно содержит этот friend ZIP, embedded manifest/SB version и official host download PASS. UI-smoke OAuth: `tools/obj/setup-da-oauth-page.png`; OBS gallery: `setup-obs-help-step1.png`, `setup-obs-help-step2.png`, `setup-obs-help-step3.png`.
- Overlay regression PASS без `animationend`, при синхронном `Audio` exception и при `play()` без Promise: один alert дошёл до одного `/complete`. Полный pipeline: core **285**, updater **20**, installer **7**, EBS **46**, frontend **9**, static/adapter syntax/AppDomain/disposable update/package PASS.
- Live backup: `backups\manual\20261223-175822-pre-v2.0.35-overlay`; configured update backup `20261223-175931-1419167`. Live2.0.35/schema8/integrity/DLL/overlay PASS, users4, balances7+33, note1, blocked0 сохранены. Log подтверждает `TipBot OBS browser source refresh requested for Типы` через существующий OBS connection 0.
- Диагностика2.0.34: типы163/164 оставались active/claimed до открытия настоящего overlay в свежем Chromium, который завершил оба. После полного перезапуска OBS новый тип165 на неизменённом2.0.34 завершился `acknowledged`. Это подтверждает зависшую ранее загруженную OBS-страницу как общий сбой rollout; ручной звук и показ2.0.35 владельцем ещё не отмечены в checklist.
- Полная проверка графического мастера с реальными Twitch/DonationAlerts/OBS должна быть выполнена в **Windows 10/11 x64 VM**; Ubuntu VM для неё не подходит. Ручное подтверждение владельца ещё не получено.

## 2.0.34 — проблемный rollout; GitHub Release помечен prerelease

### Изменено

- **«По умолчанию»** в карточке звука теперь возвращает сразу и `Ui_coins.mp3`, и громкость **50%**. Ползунок и `/queue.json` обновляются одновременно.

### Проверки

- Полный release pipeline PASS: core **285/285**, updater **20/20**, EBS **46/46**, frontend **9/9**, static/AppDomain/disposable update/package. Финальный friend package: 47 entries, 2249577 bytes, SHA256 `4e9f28a66e9ba3021ce6ebbd79533ce2f9546ef61d2664a5364ab943f6448ed4`.
- Live backup: `backups\manual\20261219-225348-pre-v2.0.34-sound-reset-50`. Live2.0.34: после установки63% reset вернул `Ui_coins.mp3` и50%, `/queue.json` подтверждает50.
- 2026-12-20 владелец подтвердил ручное тестирование настроек звука (разделы28–30 чек-листа) перед публикацией стабильного Release v2.0.34.

## 2.0.33 — локальная версия; не опубликована

### Изменено

- Стандартная громкость типов теперь **50%** вместо80%: для новых установок и fallback в admin/overlay. Уже сохранённое значение пользователя не перезаписывается.
- Громкость действует как `HTMLAudioElement.volume` внутри Browser Source `Типы`: цифровой коэффициент перед аудиомикшером OBS. Сам звуковой файл, Windows и микшер не изменяются. Настройка применяется к preview и новым уведомлениям.

### Проверки

- Полный pipeline PASS: core **285/285**, updater **20/20**, EBS **46/46**, frontend **9/9**, static/AppDomain/disposable update/package. Package: 47 entries, 2248685 bytes, SHA256 `d0b7f637a1a30e31aaf8ff0700e87426983be816da867369da9bae29dcd7de1d`.
- Live backup: `backups\manual\20261219-223451-pre-v2.0.33-sound-volume-50`. Live2.0.33 и `/queue.json` содержат `tipSoundVolume:50`, served `/overlay` имеет dynamic URL/volume и fallback50.
- Диагностика пользовательского случая: admin и queue одинаково показывали36%, то есть настройка доходит до backend. Для сброса старого cached JS в Browser Source `Типы` нужно **«Обновить кэш текущей страницы»** в OBS; фактическую громкость следующего alert владельцу проверить вручную. Public GitHub остаётся2.0.17.

## 2.0.32 — локальная версия; не опубликована

### Добавлено

- Новая карточка **«Звук уведомления»**: фиолетовая иконка динамика, текущий файл с форматом/размером и кнопка **«Прослушать»**.
- Ползунок громкости 0–100% сохраняется в SQLite и применяется и к прослушиванию, и к новым уведомлениям в OBS.
- MP3/WAV/OGG до16 MiB можно заменить через file picker или широкий drag-and-drop. Проверяются сигнатуры; пользовательский файл атомарно хранится в `TipBot/data/tip-sound` и переживает updates/restart.
- Кнопка **«По умолчанию»** возвращает `Ui_coins.mp3` без изменения выбранной громкости. `/queue.json` содержит trailing `tipSoundUrl` и `tipSoundVolume`.

### Проверки

- Полный pipeline PASS: core **285/285**, updater **20/20**, EBS **46/46**, frontend **9/9**, JS syntax/static/AppDomain/disposable update/package. Package: 47 entries, 2248011 bytes, SHA256 `37d898e21faff14a35c8fa10888c670f1bc38cb0c00d1b0f155fc96fc652d36e`.
- Live backups: `backups\manual\20261219-210423-pre-v2.0.32-tip-sound` и `20261219-210842-pre-v2.0.32-sound-reset`. Live2.0.32/schema8/integrity/WSS PASS.
- Live Chrome PASS: drop 68px на всю ширину, volume35% в preview/queue, real drop WAV, served bytes, playback, persistence после host restart. Исходные `Ui_coins.mp3` и80% восстановлены штатным API. Screenshot `tools/obj/settings-v2032-sound.png`. Public GitHub остаётся2.0.17.

## 2.0.31 — локальная версия; не опубликована

### Изменено

- Для модератора выбран **T1**: в «Команды и aliases» используется официальный Twitch badge 72×72 — зелёная плашка с белым мечом. Самодельный outline SVG удалён.
- PNG добавлен как обязательный asset `assets/twitch-moderator-badge.png` в local route, deploy, updater payload и friend package. Иконка зрителя и остальные подсказки не изменены.

### Проверки

- Полный pipeline PASS: core **281/281**, updater **20/20**, EBS **46/46**, frontend **9/9**, JS/static/AppDomain/disposable update/package. Package: 47 entries, 2241360 bytes, SHA256 `d3c88e317c118769981b502fe7c3fb98a841af0c81b824e2fe16a389c1c33b1e`.
- Live backup: `backups\manual\20261219-185707-pre-v2.0.31-twitch-moderator`. Live2.0.31/schema8/integrity/WSS PASS. Served/live/source PNG побайтно совпадают.
- Live Chrome PASS: `naturalWidth/naturalHeight=72`, rendered 24×24, source `/assets/twitch-moderator-badge.png`; plus/help regression на521/320/240 сохраняется. Screenshot `tools/obj/settings-v2031-aliases.png`. Public GitHub остаётся2.0.17.

## 2.0.30 — локальная версия; не опубликована

### Добавлено

- Рядом с каждой из **34 ситуаций** появилась маленькая кнопка `>`. Она открывает поверх панели read-only описание простым языком: когда возникает ситуация, что делает бот и меняются ли баланс или блокировка.
- Подсказка закрывается повторным нажатием `>`, кликом снаружи и `Escape`; при закрытии фокус возвращается кнопке. Открытый popover защищён от пересоздания периодическим snapshot и остаётся внутри viewport на 521/320/240 px.

### Изменено

- Кнопка добавления alias увеличена до **38×38**, сам SVG `+` — до **22×22** с отключённым flex-сжатием и точным центрированием.
- Иконки зрителя и модератора получили светлый stroke вместо чёрной заливки, рамку и подсветку: голубую для зрителя и янтарную для модератора.

### Проверки

- Полный pipeline PASS: core **281/281**, updater **20/20**, EBS **46/46**, frontend **9/9**, JS syntax/static/AppDomain/disposable update/package. Все 34 response keys имеют описания.
- Generic friend package: 46 entries, 2239459 bytes, SHA256 `801e619f63c0e9a1c7d4c86737251893f43862d7deaf7645588077e3ebd7ffd7`.
- Live backup: `backups\manual\20261219-170628-pre-v2.0.30-command-help`. Live2.0.30/schema8/integrity/WSS PASS; source/live admin совпадают.
- Read-only live Chrome PASS: размеры/центрирование `+`, светлые role styles, 34/34 подсказки, snapshot persistence, повторный click/outside/Escape/focus и popover bounds на521/320/240. Screenshots `tools/obj/settings-v2030-aliases.png` и `settings-v2030-response-help.png`. Профиль команд не изменялся. Public GitHub остаётся2.0.17.

## 2.0.29 — локальная версия; не опубликована

### Изменено

- Общая кнопка **«Сохранить команды и ответы»** удалена. Каждый ответ редактируется отдельно: при фокусе поле получает обводку, а под ним появляются `✓` и `×`.
- `✓` сохраняет только это изменение через существующий transactional profile save. `×` возвращает текст, который был до фокуса. Save/cancel/reset используют актуальный response из последнего snapshot по `key`; активный draft защищён от пересоздания поля каждые 2 секунды.
- Добавление и удаление aliases сохраняется автоматически через тот же canonical save.
- **«Команды и aliases»** по умолчанию свёрнута; секция ответов свёрнута по умолчанию.
- Плюсик заменён на inline SVG `+`, геометрически отцентрованный внутри области.
- Выбран и реализован вариант **D2**: рядом с каждым ответом находятся иконка и подпись **«По умолчанию»**. Кнопка сохраняет авторитетный `defaultText`, который backend возвращает для каждого response и не разрешает подменить клиенту.
- На ширине 521 и 320 px ответы сохраняют таблицу **«СИТУАЦИЯ | ОТВЕТ БОТА»**. На экстремально узких 240 px заголовки находятся непосредственно внутри каждой пары ситуация→ответ; overflow отсутствует.

### Проверки

- Полный pipeline PASS: core **281/281**, updater **20/20**, EBS **46/46**, frontend **9/9**, JS syntax/static/AppDomain/disposable update/package.
- Generic friend package: 46 entries, 2236291 bytes, SHA256 `710cf232600d79d5cac25c7aea9c6d8fe3584fcd89e15020ec695f0c94903617`.
- Live backup: `backups\manual\20261219-160013-pre-v2.0.29-command-reset`. Live2.0.29/schema8/integrity/WSS PASS; source/live DLL совпадают.
- Live Chrome подтвердил сохранение `✓`, отмену `×`, сброс D2, snapshot-safe focus/draft и восстановление исходного ответа на 521/320/240 px. Screenshot `tools/obj/settings-v2029-inline-editor.png`; тестовый текст не остался в профиле. Public GitHub остаётся2.0.17.

## 2.0.28 — локальная версия; не опубликована

### Изменено

- Заголовок карточки теперь **«Стилизировать бота под себя (команды и ответы)»**.
- Кнопка добавления alias содержит только центрированный `+`, без текста `alias`.

### Проверки

- Полный pipeline PASS: core **280/280**, updater **20/20**, EBS **46/46**, frontend **9/9**, static/AppDomain/disposable update/package.
- Generic friend package: 2234674 bytes, SHA256 `2c10b2c53491cd325980297e4f37c42c2bc215223937896ef5c4f8e813895bec`. Public GitHub остаётся2.0.17.
- Live backups: `backups\manual\20261219-035950-pre-v2.0.28-command-editor` и updater `20261219-035950-7776913`. Live2.0.28/schema8/integrity/WSS PASS.
- Live Chrome подтвердил заголовок, `+` и compact collapsible layout. Screenshot `tools/obj/settings-v2028-command-editor.png`. Настройки не менялись; ручная OBS-проверка не подтверждена.

## 2.0.27 — локальная версия; не опубликована

### Изменено

- Карточка переименована в **«Стилизировать бота под себя (команды и ответы)»**.
- **«Команды и aliases»** теперь collapsible. Пояснение формата идёт под каждой командой, а вместо `+ alias` используется одна отцентрированная иконка `+`.
- Для различения добавлены небольшие иконки пользователя и меча модератора. Для баланса две строки: свой баланс и чужой баланс для модератора.
- **«Ответы бота»** стали collapsible-таблицей R4 с короткими названиями ситуаций и полем ответа.
- `!скокатипов @ник_пользователя` добавлен как read-only способ посмотреть баланс другого существующего пользователя для Broadcaster/Moderator. Неизвестный пользователь не создаётся.

### Проверки

- Добавлены target balance tests, moderator/unknown/ambiguous paths и generic smoke для `!скокатипов @Smoke_User`. Полный pipeline будут зафиксированы после выполнения.

## 2.0.26 — локальная версия; не опубликована

### Добавлено

- Новая карточка **«Настройка команд»** с alias editor и response templates в формате **триггер → ответ**.
- Все TipBot chat commands переведены на один generic dispatcher; aliases и ответы применяются без restart, Import и изменения `actions.json`/`commands.json`.
- Runtime command profile хранится в `app_state` с полной валидацией, атомарной заменой и dedupe через `admin-panel-command-profile`.
- Можно добавлять aliases вроде `!типнуть`, редактировать ответы под стиль канала и использовать placeholders `{user}`, `{target}`, `{amount}`, `{free}`, `{paid}`, `{dailyCap}`, `{command}`.
- Добавлен публичный `COMMANDS_RU.md` с командами для обычных пользователей, Broadcaster/Moderator и отдельным DA разделом.
- Подготовлены 10 SVG вариантов иконки в `design/admin-settings-variants/command-icon-options.html` и PNG.

### Миграция

- Configured updater удаляет старые native TipBot commands и type-401 triggers один раз, сохраняя unrelated profile и code-only wrappers. После этого новые aliases не требуют изменений профиля.
- Единственный generic `TipBot Chat Message` владеет command dispatch и native empty-response guard/send. Extension direct chat path не меняется.

### Проверки

- Полный pipeline PASS: core **278/278**, updater **20/20**, EBS **46/46**, frontend **9/9**, static/AppDomain/disposable update/package. Legacy one-off patch fixtures сохраняют свой pre-2.0.26 layout через `LEGACY_RESPONSE_ACTIONS`.
- Generic alias/template smoke: `!типнуть`, custom pause и balance responses применяются через generic dispatcher; `COMMANDS_RU.md` входит в пакет46 entries.
- Generic friend package: 2231932 bytes, SHA256 `269059e704cdf49000247c7adc3872f8d7e2663090790d8d5221da34ece52e21`. Public GitHub остаётся2.0.17.
- Live backups: `backups\manual\20261218-193147-pre-v2.0.26-command-profile` и `20261218-193421-pre-v2.0.26-command-profile-camelcase`. Live2.0.26/schema8/integrity/WSS PASS.
- Migration удалила 7 commands/7 type-401/5 tails: actions15, commands2 (только DA), triggers8, один generic response плюс отдельный DA response. Повторный update: 0/0/0, профиль byte-idempotent.
- Live UI: `!типнуть` и custom pause template сохранены и затем восстановлены к defaults; `commandProfile` camelCase подтверждён. Screenshot `tools/obj/settings-v2026-command-profile.png`. Ручная проверка владельцем в Twitch chat ещё не подтверждена.

## 2.0.25 — локальная версия; не опубликована

### Изменено

- Close button опущена так, чтобы разделительная линия проходила точно через её центр: `top:-19px` при высоте38px.
- Z-index увеличен до10, поэтому кнопка всегда находится поверх изображения и остальных элементов редактора.

### Проверки

- Полный pipeline PASS: core **273/273**, updater **20/20**, EBS **46/46**, frontend **9/9**, static/AppDomain/disposable update/package.
- Generic friend package: 45 entries, 2220222 bytes, SHA256 `21b07e00671bdcdfec9e1807c09ca1432432179eb07b1353205bcabdb2d77f2a`. Public GitHub остаётся2.0.17.
- Live backups: `backups\manual\20261217-214114-pre-v2.0.25-avatar-close-center` и updater `20261217-214114-5748555`. Live2.0.25/schema8/integrity/WSS PASS.
- Live Chrome: divider проходит через центр38px close button, кнопка поверх редактора и закрывает его без сохранения. Screenshot `tools/obj/settings-v2025-avatar-close-center.png`. Avatar/settings не менялись; ручная OBS-проверка не подтверждена.

## 2.0.24 — локальная версия; не опубликована

### Изменено

- Close button avatar editor перемещена в выбранную пользователем позицию **V3**: `right:-8px; top:-28px`, немного выше и правее разделительной линии.
- Unicode `×` заменён на inline SVG с геометрически центрированным перекрестием; flex-контейнер выравнивает SVG точно по центру кнопки.

### Проверки

- Полный pipeline PASS: core **273/273**, updater **20/20**, EBS **46/46**, frontend **9/9**, static/AppDomain/disposable update/package.
- Generic friend package: 45 entries, 2219982 bytes, SHA256 `129f5d939fc10e673415d18cb1635659c5e5ffa0a56c53532d1a7118d06add86`. Public GitHub остаётся2.0.17.
- Live backups: `backups\manual\20261217-213233-pre-v2.0.24-avatar-close-v3` и updater `20261217-213233-6559109`. Live2.0.24/schema8/integrity/WSS PASS.
- Live Chrome подтвердил позицию V3 и закрытие editor; SVG X визуально центрирован внутри кнопки. Screenshot `tools/obj/settings-v2024-avatar-close-v3.png`. Avatar/settings не менялись; ручная OBS-проверка не подтверждена.

## 2.0.23 — локальная версия; не опубликована

### Изменено

- Высота drag-and-drop зоны увеличена вдвое — до **68px**.
- В правом верхнем углу avatar editor добавлен большой крестик **×** для закрытия без сохранения.
- Кнопка **«Отмена»** перемещена к правому краю панели редактирования.

### Проверки

- Полный pipeline PASS: core **273/273**, updater **20/20**, EBS **46/46**, frontend **9/9**, static/AppDomain/disposable update/package.
- Generic friend package: 45 entries, 2219660 bytes, SHA256 `d9af033e05eee374d9ccbfbcc0fad9560218660cba0ae764686dc448c6e30170`. Public GitHub остаётся2.0.17.
- Live backups: `backups\manual\20261217-212045-pre-v2.0.23-avatar-close` и updater `20261217-212045-5395077`. Live2.0.23/schema8/integrity/WSS PASS.
- Live Chrome: drop height68px, close button38×38 справа сверху, Cancel у правого края, close скрывает editor без сохранения. Screenshot `tools/obj/settings-v2023-avatar-close.png`. Avatar/settings не менялись; ручная OBS-проверка не подтверждена.

## 2.0.22 — локальная версия; не опубликована

### Изменено

- Общая кнопка **«Сохранить изменения»** перемещена в самый низ настроек и связана с `rateForm` через атрибут `form`.
- Из описания аватарки удалён текст про отдельное сохранение исходника.
- **«По центру»** теперь центрирует текущий crop без изменения его размера/zoom.
- Рядом с заменой добавлена drag-and-drop зона: перетаскивание PNG/JPEG сразу открывает редактор, прежний file picker сохранён.
- Zoom range, Apply, `− / +` и nudge buttons используют amber accent цвета avatar card вместо зелёного.

### Проверки

- Полный pipeline PASS: core **273/273**, updater **20/20**, EBS **46/46**, frontend **9/9**, static/AppDomain/disposable update/package.
- Generic friend package: 45 entries, 2219253 bytes, SHA256 `397364db93810837002c9f5dce23b45b6ee413060a8fe50efe2d37c10fa188a7`. Public GitHub остаётся2.0.17.
- Live backups: `backups\manual\20261217-202753-pre-v2.0.22-avatar-ux` и updater `20261217-202754-1156541`. Live2.0.22/schema8/integrity/WSS PASS.
- Live Chrome: save ниже avatar card и связан с rateForm; Center сохранил crop width; drop PNG открыл editor; range accent=`rgb(255,198,120)`. Screenshot `tools/obj/settings-v2022-avatar-ux.png`. Avatar и numeric settings не менялись; ручная OBS-проверка не подтверждена.

## 2.0.21 — локальная версия; не опубликована

### Добавлено

- Новая карточка **«Аватарка стримера»** с текущим cropped preview, выбором PNG/JPEG, редактированием обрезки и полной заменой.
- Полный normalized original сохраняется отдельно от производной; recrop не требует повторной загрузки файла.
- Inline editor показывает весь исходник, затемнение снаружи fixed-ratio 206:117 области, rule-of-thirds, drag/corner resize, zoom, nudge и keyboard controls.
- Сервер создаёт **412×234 PNG** для качества 2×; OBS получает готовую картинку через trailing `streamerAvatarUrl` и обновляет также активные alerts.
- Атомарные generations под `TipBot/data/streamer-avatar`: previous avatar сохраняется при ошибках, duplicate requestId идемпотентен, custom data переживает updates/migration и не попадает в friend ZIP.
- Добавлены защищённые replacement/recrop API, versioned original/crop GET, snapshot metadata, EXIF normalization и ограничения16 MiB/6000px/20 MP. Schema остаётся8.

### Проверки

- Store tests 10/10 и focused avatar/LocalOverlay tests 41/41: pixels/dimensions, duplicates/restart/failure preservation, security/HTTP и canonical responses.
- Полный pipeline PASS: core **273/273**, updater **20/20**, EBS **46/46**, frontend **9/9**, static/AppDomain/disposable update/package. Synthetic `data/streamer-avatar` сохраняется через migration/normal update.
- Generic friend package: 45 entries, 2218405 bytes, SHA256 `9895e1a3b661b55639ad837a1391476d2b9b3aab52533ae8d3052c7c367ebe68`. Public GitHub остаётся2.0.17.
- Live backups: `backups\manual\20261217-195615-pre-v2.0.21-streamer-avatar` и updater `20261217-195616-0510738`. Live2.0.21/schema8/integrity/WSS PASS.
- Live Chrome: replacement800×600, full-image editor, zoom/nudge/Apply, recrop без file, новая generation, byte-identical original и актуальный queue URL. Output412×234 проверен. Screenshot `tools/obj/settings-v2021-avatar-editor-visible.png` и `settings-v2021-avatar-card.png`.
- После проверки созданные test generations удалены и host перезапущен; исходный `rakiyana_avatar_icon.png` снова активен, `connectedChannels=1`. Ручная OBS-проверка владельцем не подтверждена.

## 2.0.20 — локальная версия; не опубликована

### Изменено

- Стрелка донатной формулы помещена в flex-контейнер высотой ровно40px и центрируется по вертикали точно как соседние inputs.
- Донатный пример упрощён до `Например: 120 ₽ → 6 доп. типов`; daily — `Например: 4/5 + 3 → 5/5` с актуальными значениями.
- Для ежедневного пополнения выбрана иконка **D2 — календарь с отметкой**, для нового пользователя — **N1 — человек с плюсом**. Оба SVG соответствуют цвету карточек.

### Проверки

- Полный pipeline PASS: core **260/260**, updater **20/20**, EBS **46/46**, frontend **9/9**, static/AppDomain/disposable update/package.
- Generic friend package: 45 entries, 2206734 bytes, SHA256 `9b5e83136145e1970008635fd12f90271caa29a237d39a2e35b6579a22d8d774`. Public GitHub остаётся2.0.17.
- Live backups: `backups\manual\20261217-190234-pre-v2.0.20-settings-icons` и updater `20261217-190235-1516965`. Live2.0.20/schema8/integrity/WSS PASS.
- Live geometry: inputCenter=arrowCenter=`385.390625`, arrow height40px. Оба SVG и короткие примеры подтверждены. Screenshot `tools/obj/settings-v2020-live.png`. Настройки не менялись; ручная OBS-проверка не подтверждена.

## 2.0.19 — локальная версия; не опубликована

### Изменено

- Карточка донатов переименована в **«Типы за донат»**; подсветка динамического примера теперь использует голубой цвет карточки.
- Знак рубля и стрелка стали контрастнее; стрелка центрирована относительно input. Labels **«Каждые»** и **«Начислить»**, а также числа центрированы по ширине полей.
- Daily example упрощён до формата `прим. 4/5 + 3 → 5/5` с актуальными значениями.
- Карточка нового зрителя переименована в **«Новый пользователь»**.
- У save row удалены внешняя граница и фон; summary и кнопка остались на месте.
- Текущие иконки пока сохранены; кандидаты D1–D5/N1–N5 подготовлены отдельным макетом для выбора.

### Проверки

- Полный pipeline PASS: core **260/260**, updater **20/20**, EBS **46/46**, frontend **9/9**, static/AppDomain/disposable update/package.
- Generic friend package: 45 entries, 2206206 bytes, SHA256 `a31617655531ee403217c50283555e1bb62c7d790018c166f67b96c2402951dd`. Public GitHub остаётся2.0.17.
- Live backups: `backups\manual\20261217-184904-pre-v2.0.19-settings-polish` и updater `20261217-184904-5589018`. Live2.0.19/schema8/integrity/WSS PASS.
- Live Chrome подтвердил заголовки, голубой example, центрирование labels/values/arrow, простой daily example и save без внешнего блока. Screenshot `tools/obj/settings-v2019-live.png`. Настройки не менялись; ручная OBS-проверка не подтверждена.

## 2.0.18 — локальная версия; не опубликована

### Изменено

- Вкладка **«Настройки»** переработана по выбранному дизайн-макету: три крупные карточки с разными accent borders, иконками и понятными заголовками.
- **«Дополнительные типы за донаты»**: формула `Каждые Y ₽ → Начислить X типов` вместо технических X/Y полей.
- **«Ежедневное пополнение»** и **«Старт для нового зрителя»** получили отдельные описания и крупные поля.
- Добавлены динамические примеры донатного начисления и daily clamp, а также live summary текущих значений перед общим сохранением.
- Есть индикатор несохранённых изменений и sticky save row с яркой кнопкой **«Сохранить изменения»**.
- Сохранены все шесть полей, validation, cap-decrease confirmation, requestId/retry, dirty/pending snapshot protection и canonical settings. Backend и schema8 не меняются.

### Проверки

- Полный pipeline PASS: core **260/260**, updater **20/20**, EBS **46/46**, frontend **9/9**, static/AppDomain/disposable update/package.
- Generic friend package: 45 entries, 2205693 bytes, SHA256 `2696dface22b5858fb81e280ce04aed8b13bb0312ba89c4af7007fe663cd5354`. Public GitHub остаётся2.0.17.
- Live backups: `backups\manual\20261217-181716-pre-v2.0.18-settings-cards` и updater `20261217-181716-9121229`. Live2.0.18/schema8/integrity/WSS PASS.
- Live Chrome: три карточки, dynamic120₽/daily clamp, dirty badge, summary и snapshot protection PASS;521px без document overflow. Screenshots `tools/obj/settings-v2018-live.png` и `settings-v2018-narrow.png`. Настройки для проверки не сохранялись; live values50₽/3, cap5, grant3, initial3/20 сохранены.

## 2.0.17 — публичный GitHub Release

### Изменено

- В daily stepper число выравнивается вправо внутри редактируемого поля, поэтому значение и `/dailyCap` выглядят слитно.
- Для `/dailyCap` добавлен небольшой правый отступ от `+`; редактирование, кнопки, лимиты и остальная раскладка не меняются.

### Проверки

- Полный pipeline PASS: core **260/260**, updater **20/20**, EBS **46/46**, frontend0.0.2 Node **9/9**, static/AppDomain/disposable update/package.
- Release assets: `TipBot-v2.0.17-friend-release.zip` и `.zip.sha256`; пакет содержит45 entries.
- Live backups: `backups\manual\20261217-162530-pre-v2.0.17-daily-spacing` и updater `20261217-162530-8715180`. Live2.0.17/schema8/integrity/WSS PASS.
- Live Chrome: `text-align:right`, margins3px/7px, между `/3` и `+` есть7px gap; screenshot `tools/obj/admin-v2017-daily-spacing.png`. Balances для проверки не менялись; ручная OBS-проверка не подтверждена.

## 2.0.16 — локальная версия; не опубликована

### Добавлено

- В Users клик по ежедневному или дополнительному балансу выделяет всё исходное число и включает подсвеченное редактирование.
- Поля принимают только ASCII-цифры; Enter и потеря фокуса проверяют и сохраняют absolute value, Escape отменяет без запроса.
- Daily валидируется как `0..runtime dailyCap`, paid — как `0..Int64.MaxValue` через BigInt без потери точности. `>100000` при редактировании раскрывается в полное число.
- Во время редактирования `− / +` локально меняет валидный draft без запроса и потери фокуса; empty/invalid и выход за границы — no-op. Вне редактирования legacy ±1 сохраняется.
- Disabled stepper buttons используют обычный cursor вместо `wait`.

### Транзакции и UI

- `/admin/api/daily` и `/admin/api/paid` принимают ровно один параметр: legacy `delta=1|-1` или новый unsigned decimal `value`.
- Absolute value использует существующие requestId dedupe/transactions; ledger содержит фактическую разницу, same-value не создаёт zero-delta row, outbox/donation stats не меняются. Schema остаётся8.
- Двухсекундные snapshots не затирают активный draft/focus; canonical responses и bounded overrides сохраняются.

### Проверки

- Focused core/legacy admin tests **78/78**, включая Int64 max/zero, runtime cap, no-op, duplicates/restart/concurrency, malformed HTTP values и canonical user.
- Headless Chrome source UI PASS: default cursor, select-all/highlight, numeric-only input, local steppers/bounds/invalid, Enter/blur/Escape, snapshot draft protection, Int64 max и legacy immediate steppers.
- Полный pipeline PASS: core **260/260**, updater **20/20**, EBS **46/46**, frontend0.0.2 Node **9/9**, static contracts, AppDomain smoke, disposable update и package verification.
- Generic friend package: 45 entries, 2203148 bytes, SHA256 `679f6ccfb6cafa8cf344594ffc5df39a73bda5ad16a4a22d667ede95619a58a6`. Versioned Release не создавался; GitHub остаётся2.0.7.
- Live backups: `backups\manual\20261217-154913-pre-v2.0.16-balance-editor` и updater `20261217-154913-9211178`. Live2.0.16/schema8/integrity/DLL/WSS PASS.
- Live Chrome на `ama_zoomer12` проверил cursor/select-all/numeric input/local steppers/snapshot/Enter/blur/Escape/invalid. Daily3→2→3 и paid19→20→19 выполнены через редактирование и восстановлены; всего4 UI mutation requests. Admin outbox=0, общий outbox133 не изменился. Screenshot `tools/obj/admin-v2016-balance-editing.png`. Ручная OBS-проверка владельцем не подтверждена.

## 2.0.15 — локальная версия; не опубликована

### Изменено

- Вкладка **«Пользователи»** сортируется по последнему успешному типу: самый свежий `MAX(ledger_id)` выше, остальные типнувшие следуют по убыванию.
- Пользователи без типов находятся внизу в детерминированном алфавитном порядке; поиск сохраняет серверный порядок.
- Pause, block, no-balance, duplicate и не-tip ledger events не меняют позицию пользователя.
- Snapshot и fresh/duplicate ответы сохранения настроек используют общий ordered reader, поэтому порядок не откатывается к алфавитному.

### Нагрузка и SQLite

- Сортировка выполняется внутри существующего snapshot: новых HTTP-запросов, polling, кэша и JS-сортировки нет.
- SQLite schema **v8** добавляет только composite index `ledger(twitch_user_id, event_type, ledger_id)`; последний тип ищется по индексу без полного сканирования истории.
- ConsumeTip и формат snapshot users не меняются; существующие balances/ledger/outbox сохраняются.

### Проверки

- Focused core tests 13/13: ordering, timestamp-vs-ledger-ID, failed attempts, settings fresh/duplicate, schema8 migration/index/query plan и HTTP settings regressions.
- Полный pipeline PASS: core **255/255**, updater **20/20**, EBS **46/46**, frontend0.0.2 Node **9/9**, static contracts, AppDomain smoke, disposable update и package verification.
- Generic friend package: 45 entries, 2200061 bytes, SHA256 `721ceee4b20389a945dcd54ef97c6091c8c8ac9dac213c5a925f6663add5bedc`. Versioned Release не создавался; GitHub остаётся2.0.7.
- Live backups: `backups\manual\20261217-145107-pre-v2.0.15-user-order` и updater `20261217-145107-5796598`.
- Live2.0.15, schema8/integrity ok, index создан, DLL=Release, EBS `connectedChannels=1`; 4 users, ledger276/outbox129 сохранены. API order совпал с независимым SQL: `nik165165test`, `ama_zoomer12`, `ama_zoomer_testing`, `strappingstammerxacceey`.
- Live Chrome подтвердил тот же DOM order и сохранение порядка при поиске `ama`; screenshot `tools/obj/admin-v2015-user-order.png`. Типы и live balances для проверки не изменялись. Ручная OBS-проверка владельцем ещё не подтверждена.

## 2.0.14 — локальная версия; не опубликована

### Изменено

- На вкладке **Пользователи** длинные ники занимают не более **12 символов по ширине** (`12ch`), конец мягко растворяется gradient mask.
- Клик по длинному нику открывает полный displayName во **fixed popover поверх всей таблицы**, без clipping и съезда колонок.
- Повторный клик по нику или popover закрывает его; также поддерживаются outside click и Escape.
- Добавлены `aria-expanded`/`aria-controls`, viewport clamping, repositioning и focus restoration после snapshots.
- Короткие ники, blocked styling, notes, daily/paid controls и остальные вкладки не меняются.

### Проверки

- Core 250/250, updater 20/20, EBS 46/46, frontend 0.0.2 Node 9/9.
- Headless Chrome проверил 1200/521/320/240px: constraint12ch, popover toggle, snapshot/focus, отсутствие overflow и overlap.
- Live `C:\TipStreamers.bot` обновлён до2.0.14; перед обновлением создан backup `backups\manual\20261217-020739-pre-v2.0.14-long-nick`.
- Live snapshot: version2.0.14, 4 users; SQLite schema7/integrity ok; deployed DLL совпадает с Release; EBS health ok и connectedChannels=1.
- Live Chrome: длинный `ama_zoomer_testing` ограничен12ch с fade, popover показывает полный ник, повторный клик закрывает его. Ручная проверка в OBS dock владельцем ещё не подтверждена.

## 2.0.13 — локальная версия; не опубликована

### Добавлено

- В Users ежедневные типы получили такой же `− / value / +` stepper, как дополнительные.
- `−` уменьшает daily на1 без отрицательного баланса; `+` увеличивает на1 без превышения текущего runtime dailyCap.
- Защищённый `POST /admin/api/daily` с UUID requestId, duplicate/concurrent protection и полным canonical user response.
- Ledger `admin-panel-daily`: `free_delta=±1`, `paid_delta=0`; outbox/alerts не создаются.
- Paid, notes, block, donations, daily history и текущая очередь сохраняются.
- Daily responses используют bounded balance overrides, чтобы старые snapshots/settings responses не откатывали UI.
- Границы0/cap автоматически отключают соответствующие кнопки; pending и rapid-click protection сохранены. Большие значения не обрезаются: value column использует minmax/max-content, при узком dock прокрутка остаётся внутри таблицы.

### Проверки

- Core 250/250, updater 20/20, EBS 46/46, frontend 0.0.2 Node 9/9.
- Добавлены zero/cap/unknown/validation/duplicate/concurrent/cap-conversion interaction, HTTP security и responsive UI tests.

## 2.0.12 — локальная версия; не опубликована

### Добавлено

- Во вкладке **«Типы»** у каждого последнего типа отображается короткий статус из существующего outbox.
- `pending` и `claimed` → **Очередь**, `acknowledged` → **Готово**, `dead` → **Ошибка**, missing/unknown → **—**. `claimed` включает записи, ожидающие внутри очереди, поэтому не показывается как одновременно активный «Показ».
- Snapshot содержит trailing `status` для каждого recent tip; связь идёт по `ledger.event_key` и outbox source event key.
- Компактные цветные badges адаптированы к узкому OBS dock.
- В шапку добавлена кнопка **↻ слева от GitHub update**: `location.replace()` с новым `_obsReload=<timestamp>` перезагружает админку в открытом OBS Custom Dock без WebSocket и без закрытия панели.

### Неизменное поведение

- Очередь, claim/retry/complete, balances, donations и другие вкладки не изменяются.
- Статус читается только из БД и не создаёт никаких мутаций.

### Проверки

- Core 224/224, updater 20/20, EBS 46/46, frontend 0.0.2 Node 9/9.
- Добавлены all-status JSON mapping, unchanged ledger/outbox, safe dynamic text и responsive browser checks 521/320/240px.

## 2.0.11 — локальная версия; не опубликована

### Добавлено

- Настройка **«Начислять в день»** (`dailyGrant`) в «Настройки → Ежедневные типы».
- Default1, допустимо0 (отключение daily grants) и значения до Int32.MaxValue.
- Начисление ограничивается остатком до cap: `min(dailyGrant, dailyCap - free)`.
- Примеры: `2/3 + 2 → 3/3`, `1/3 + 2 → 3/3`; фактический grant сохраняется в daily_grants и ledger.
- Missing `dailyGrant` в старых вызовах сохраняет текущее значение, а не сбрасывает его на1.

### Неизменное поведение

- Daily начисление происходит при первом сообщении существующего пользователя в новый локальный день во время OBS streaming.
- Новый пользователь получает initial free/paid независимо от dailyGrant; второго начисления в тот же день нет.
- При нулевом grant/cap создаётся только daily marker, без balance/ledger изменений.
- Paid, notes, block, donations и outbox не затрагиваются.

### Проверки

- Core 223/223, updater 20/20, EBS 46/46, frontend 0.0.2 Node 9/9.
- Добавлены clamp examples, grant0/grant>cap, invalid/missing values, persistence, same-day/offline/concurrency и settings regression tests.

## 2.0.10 — локальная версия; не опубликована

### Добавлено

- Вкладка **«Настройки»** вместо **«Цена»**: единый form для донатной цены X/Y, максимума ежедневных типов и начальных балансов нового пользователя.
- Runtime `daily_cap`, `initial_free`, `initial_paid` в `app_state`; initial значения применяются только к пользователям, которых ещё нет в БД.
- Динамический `x/dailyCap` в Users, `!скокатипов` и подтверждении `!датьтипы`.
- При уменьшении cap излишек ежедневных типов переносится в дополнительные с сохранением суммарного баланса: `4/4 + 0 → 3/3 + 1`.
- Атомарный `POST /admin/api/settings` с requestId, duplicate protection, одним retry, overflow preflight и полным rollback.
- SQLite schema **v7**: `daily_grants.free_granted` допускает `0..Int32.MaxValue` с сохранением существующих строк.
- Snapshot race protection для settings и paid responses; notes/block/avatar сохраняются при conversion.

### Правила

- Cap increase не добавляет баланс и не выполняет backfill; daily grant остаётся +1 на следующий eligible live day.
- Cap decrease затрагивает только пользователей выше нового cap, не создаёт outbox и не меняет donation stats.
- X/Y/cap положительные Int32; initial free/paid неотрицательные Int32; `initialFree <= dailyCap`.
- Чатовые команды изменения ежедневного баланса в эту версию не входят и будут заданы отдельно.

### Проверки

- Core 208/208, updater 20/20, EBS 46/46, frontend 0.0.2 Node 9/9; focused Settings UI/race tests PASS.
- Добавлены migration preservation, custom/zero initials, multi-user conversion, duplicate/concurrency/overflow rollback, HTTP security и nondefault chat cap.

## 2.0.9 — локальная версия; не опубликована

### Добавлено

- Отдельный frontend **TipButton Extension 0.0.2** без видимых статусных надписей; outcome messages сохранены только для screen reader.
- OBS Browser Source `TipButton` с точной визуальной эмуляцией кнопки и прозрачным фоном.
- Синхронизация drag/resize из OBS в Extension: position, width и height нормализуются к OBS base canvas и применяются как percentage CSS.
- Чтение transform через существующий `CPH.ObsSendRaw` connection 0, без второго OBS WebSocket и пароля.
- Обратносовместимый EBS `GET /api/layout` и Twitch PubSub с latest-value queue, initial fallback, revision ordering и retry recovery.
- Доступ к layout для anonymous/unlinked viewers без ослабления identity requirements для списания типов.
- Bounded OBS polling: зависший Raw request не блокирует tips/reconnect/dispose и не создаёт параллельные OBS calls.
- Connection-scoped revision rebasing после restart/local clock rollback и capped PubSub retry с сохранением latest layout.

### Совместимость

- Текущие `/api/status`, `/api/tip`, `/ws/tipbot` и все tip outcomes сохранены.
- Frontend 0.0.1 игнорирует layout и продолжает работать с прежним EBS.
- Поддерживаются только direct Program Scene browser source, Top Left alignment, rotation0, crop0, Bounds None; последняя валидная позиция сохраняется при сбое. OBS 29 `isGroup:null/false/omitted` принимается как ordinary input, только `true` отклоняется как group.
- Configured updater сравнивает действия/команды структурно: порядок JSON properties и числовые `0`/`0.0` не вызывают ложные отказы, а реальные permission/contract mismatches по-прежнему отклоняются.
- Добавлены marker HTML/PNG в required package payload; текущая Twitch Review 0.0.1 не отзывается.

### Проверки

- Core 176/176, updater 20/20, EBS 46/46, frontend Node 9/9.
- Добавлены OBS drag/resize math, invalid transforms, blocked Raw disposal, reconnect, PubSub burst/429/503/retry и GET/PubSub race tests.

## 2.0.8 — локальная версия; не опубликована

### Добавлено

- Персональная блокировка новых типов без изменения баланса пользователя.
- Команды `!остудить @ник` и `!помиловать @ник` для Broadcaster и Moderator. Это локальный статус TipBot, а не Twitch timeout/ban.
- Lock/unlock переключатель слева-сверху аватарки на вкладке **Пользователи**.
- Заблокированные avatar и nick визуально помечаются красным без зачёркивания, с badge **«Типы заблокированы»** на месте прежнего `@login`. В Users отображается только displayName; `@login` перенесён в верхнюю часть окна заметки.
- Ответ заблокированному зрителю на новую попытку типнуть: **«ты типать не можешь»**.
- Одинаковый запрет для чата и Extension с wire outcome `blocked`.

### БД и совместимость

- SQLite schema обновлена до **v6**: `users.tip_blocked`.
- Daily grants, donations, `!датьтипы`, admin paid adjustments и заметки продолжают работать.
- Уже созданные outbox/OBS-уведомления не отменяются и не фильтруются.
- Configured update добавляет две новые команды и действия без повторного Import, сохраняет остальные actions/commands/triggers и поддерживает полный rollback data+TipBot.

### Проверки

- Core 165/165, updater 20/20, EBS 20/20.
- Добавлены configured v2.0.7→v2.0.8 update, Cyrillic command parsing, authorization, replay, outbox preservation и UI snapshot-race checks.

## 2.0.7 — публичный GitHub Release

### Добавлено

- Приватные заметки о пользователях на вкладке **Пользователи**.
- Кнопка-карандаш слева-снизу аватарки; обновление аватарки остаётся справа.
- Отдельное окно заметки: просмотр, Edit, подсветка редактирования, равные icon-only Save/Cancel. В режиме просмотра клик по тексту не создаёт зелёную focus-обводку; она появляется только при редактировании.
- Многострочный текст, кириллица и эмодзи; максимум 1000 символов.
- Защита редактируемого черновика от автоматических snapshots каждые 2 секунды.
- Идемпотентное сохранение через `requestId` и повтор запроса после сетевого сбоя.

### БД и API

- SQLite schema обновлена до **v5**: `users.admin_note`.
- Добавлен защищённый `POST /admin/api/user/note`.
- Friend-release содержит все 10 необходимых runtime DLL и публичный `extension.local.example.json`; реальные credentials в пакет не входят.
- Заметки не создают ledger/outbox и не попадают в чат, OBS overlay или Extension.

### Проверки

- Core 152/152, updater 20/20, EBS 19/19.
- Static contracts, JS syntax и separate-AppDomain smoke — PASS.
- Проверены реальный Chrome UI, сохранение, отмена, закрытие и перезапуск host.

## 2.0.6 — локальная версия; не опубликована

### Добавлено

- **Twitch TipButton**: зритель может потратить тип через Video Overlay Extension.
- Extension frontend, FastAPI EBS на VPS и исходящий WSS bridge в локальном TipBot.
- Проверка Twitch JWT, linked numeric identity и per-channel authentication.
- Общий путь Extension и `!tip`: `EnsureUserAndDailyGrant → ConsumeTip → outbox`.
- Защита от повторного списания и повторного alert по `requestId`.
- Состояния успеха, отсутствия баланса, pause, offline и ошибки.

### Ограничения публикации

- GitHub Release не создавался.
- Перед публикацией необходимо окончательно включить framework facades в package/deploy allowlists и пересобрать пакет.

## 2.0.5 — публичный GitHub Release

### Исправлено

- Ложный `Failed to fetch` во время ожидаемого отключения админки при перезапуске updater.
- Игнорируются результаты updater, относящиеся к предыдущему запуску.
- Ожидаемый disconnect больше не показывается как ошибка обновления.

## 2.0.4 — публичный GitHub Release

### Изменено

- Финальная state machine иконки обновления.
- Иконка всегда доступна для повторной проверки; зелёным подсвечивается только доступная новая версия.
- После ошибки запуска или неудачного обновления восстанавливается состояние Available.
- После успешного обновления иконка возвращается в обычное состояние.

## 2.0.3 — публичный GitHub Release

### Исправлено

- Зависший флаг `An update is already being applied` после преждевременного завершения updater.
- Перед повторным запуском проверяется реальный процесс `TipBotUpdater`, а не только старый внутренний флаг.

## 2.0.2 — публичный GitHub Release

### Исправлено

- Ошибка `GitHub release assets are missing`, когда GitHub API возвращал assets как `ArrayList`.
- Добавлен regression test для совместимого разбора списка release assets.

## 2.0.1 — публичный GitHub Release

### Добавлено

- Отображение результата обновления в админке: успех, ошибка, rollback и recovery states.
- Ручной повтор проверки GitHub по иконке обновления.

### Изменено

- Улучшены подсветка доступной версии, tooltips и поведение кнопки во время проверки/установки.

## 2.0.0 — публичный GitHub Release

### Добавлено

- Новая структура установки `C:\TipStreamers.bot` с отдельными `app`, `updater`, `backups`, `updates` и `logs`.
- Миграция существующего `C:\Streamer.bot` с сохранением БД, OAuth, actions, commands, triggers, timers, queues и настроек.
- Внешний updater с проверкой GitHub Release, SHA256/MANIFEST, backup, health check и совместным rollback DLL/data.
- Админка Users/Tips/Donations/Stats/Price, локальный OBS overlay и persistent outbox.
- Ежедневные и дополнительные типы, донатные начисления, пауза, журналы и SQLite backups.

---

## Шаблон следующей версии

```text
## X.Y.Z — в разработке / локальная / публичная

### Добавлено
- ...

### Изменено
- ...

### Исправлено
- ...

### БД и совместимость
- ...

### Проверки
- ...
```
