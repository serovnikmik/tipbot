# Публикация обновления TipBot через GitHub

Repository: `https://github.com/serovnikmik/tipbot`.

Для проверки обновлений приложению не нужны GitHub token или другие ключи. Оно читает только публичные стабильные Releases.

## Первый release v1.4.0

1. Откройте https://github.com/serovnikmik/tipbot/releases
2. Нажмите **Draft a new release**.
3. В поле тега укажите:
   ```text
   v1.4.0
   ```
   Если GitHub предлагает создать тег — выберите **Create new tag**.
4. Title:
   ```text
   TipBot v1.4.0
   ```
5. В описание можно вставить:
   ```text
   - Проверка стабильных обновлений из GitHub Releases.
   - Иконка обновления в админ-панели и отображение текущей версии.
   - Внешний updater с backup, проверкой пакета и rollback.
   ```
6. Прикрепите оба файла:
   ```text
   TipBot-v1.4.0-friend-release.zip
   TipBot-v1.4.0-friend-release.zip.sha256
   ```
7. **Не включайте** `This is a pre-release`.
8. Нажмите **Publish release**.

После публикации `GET https://api.github.com/repos/serovnikmik/tipbot/releases/latest` должен возвращать tag `v1.4.0` и оба assets.

## Следующие обновления

Для версии X.Y.Z:

- tag: `vX.Y.Z`;
- ZIP: `TipBot-vX.Y.Z-friend-release.zip`;
- checksum: `TipBot-vX.Y.Z-friend-release.zip.sha256`.

Версия должна быть больше установленной. Например, `1.10.0` считается новее `1.9.0`. Draft, prerelease, повтор той же версии и более старая версия не активируют кнопку.

## Почему v1.4.0 сначала устанавливается вручную

В предыдущей v1.3.1 ещё нет новой update-кнопки и внешнего updater. Поэтому первый update-capable пакет v1.4.0 один раз устанавливается существующей командой:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File ".\tools\update_tipbot.ps1"
```

После установки v1.4.0 последующие более новые releases можно будет устанавливать иконкой слева от переключателя типов.

## Безопасность

Не прикрепляйте к release:

- `auth.db` или OAuth-токены;
- `tipbot.db`, backups или logs;
- OBS passwords;
- личные DonationAlerts URLs;
- реальные avatar cache и global variables.

SHA256 и MANIFEST проверяют целостность пакета. Они не являются независимой цифровой подписью издателя: не публикуйте assets из непроверенных источников.

## Важно для v2.0.0

Архитектура v2 переезжает в `C:\TipStreamers.bot`. Updater от v1.4.0 жёстко связан со старым root и не может выполнить эту миграцию автоматически.

Поэтому сначала выполните ручную миграцию на основном компьютере через `update_tipbot.ps1 -Migrate`. Только после успешной проверки нового host публикуйте stable Release v2.0.0. До ручной миграции не публикуйте v2.0.0 как latest stable. Для друга используется тот же ZIP и `MIGRATE_RU.md`.
