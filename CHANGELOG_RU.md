# Журнал версий TipBot

Здесь фиксируются пользовательские изменения каждой версии. Новые версии добавляются сверху. Перед публикацией Release обновить статус версии и проверить, что `VERSION`, журнал и GitHub Release совпадают.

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
