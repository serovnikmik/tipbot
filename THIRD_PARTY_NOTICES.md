# Сторонние компоненты и происхождение

## DonationAlerts для Streamer.bot

- Проект: `play-code-live/streamer.bot-donationAlerts`.
- Репозиторий: https://github.com/play-code-live/streamer.bot-donationAlerts
- Версия/commit: `v1.1.0`, `bee077bb4320fd25ef067643f307988ab4d912fd`.
- Лицензия: **MIT**, Copyright (c) 2023 Elijah Zobenko. Полный текст: `licenses/DonationAlerts-MIT.txt`.
- Исходный релиз `install.sb`: SHA256 `78086c76bafe37fc5b66658e6e2f1a91e5fc1016ba1a336783c2082c432fbea9`.
- Локально изменён только основной `integration.cs`: добавлены Custom Alerts, стабильные ID/время доната и восстановление истории. Подробности: `docs/PROVENANCE.md`.
- Итоговый `streamerbot/install.patched.sb` имеет собственный `.sha256`; это не неизменённый файл upstream.

## System.Data.SQLite и SQLite

- `bin/System.Data.SQLite.dll`: NuGet **System.Data.SQLite 2.0.4**, ADO.NET provider; Public Domain. См. `licenses/System.Data.SQLite-Public-Domain.txt`.
- `bin/e_sqlite3.dll`: NuGet **SQLite 3.54.1**, нативная win-x64 сборка SQLite; SQLite Public Domain. Упаковка: Copyright 2014–2026 SourceGear, LLC. См. `licenses/SQLite-Public-Domain.txt`.
- Официальные сведения о Public Domain: https://sqlite.org/copyright.html

## TipBot

`TipBot.dll`, адаптеры внутри `tipbot.sb`, документация и сценарии подготовлены в этом проекте. Контрольные суммы всех поставляемых файлов находятся в `MANIFEST.sha256`.

## Ui_coins.mp3

Файл `assets/Ui_coins.mp3` предоставлен владельцем проекта как локальный звук алерта. Внешняя лицензия или публичное происхождение не заявляются. Включение в частный friend-package выполнено по запросу владельца; перед публичным распространением отдельно подтвердите права на звук.

## Radiance Light и графика оверлея

- `assets/fonts/radiance-light.otf` получен из commit-pinned файла Dotabod: https://raw.githubusercontent.com/dotabod/frontend/c53be0f677d56dc37ea64458a4f10c0cd685be97/public/fonts/radiance-light.otf
- Проверенные байты: размер **64 268**, SHA256 **`19a0c9abe9821ee4f637eec7ca6120a49e64330239fdd2588108bcc80b79eb02`**.
- Radiance связан с визуальным стилем Dota 2. Сам commit-pinned файл не является явной лицензией на redistribution; права могут принадлежать Valve или другим правообладателям. Dotabod является источником копии, а не заявленным лицензиаром шрифта. Перед публичным или коммерческим распространением владелец должен отдельно проверить лицензию/разрешение; при отсутствии подтверждения замените шрифт на appropriately licensed alternative.
- `tip-frame.png` и производный `tip-frame-empty.png`, иконки broadcaster/fallback предоставлены владельцу проекта для частного оверлея. Отдельная публичная лицензия на них не заявляется.

## Не входит в пакет

Streamer.bot, OBS, .NET Framework и .NET SDK не распространяются внутри ZIP; их лицензии применяются к отдельно установленным продуктам. Пакет также не содержит OAuth-токены, `auth.db`, базы данных, резервные копии, логи или персональные global variables.
