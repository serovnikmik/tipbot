# Развёртывание EBS — текущий VPS

## Подготовлено

- Ubuntu 24.04, отдельный пользователь `tipbot` с SSH-ключом; парольный SSH отключён.
- UFW разрешает только 22, 80 и 443; Caddy выпускает и обновляет TLS-сертификат автоматически.
- Uvicorn слушает только `127.0.0.1:8080`; Caddy проксирует HTTPS и WSS.
- Служба `tipbot-ebs.service` запущена и включена при загрузке.
- Публичный health check: `https://tipbot-ebs.152.228.122.220.sslip.io/health`.
- Runtime secrets находятся только в `/etc/tipbot-ebs/ebs.env` и `/etc/tipbot-ebs/channels.json`, права `640 root:tipbot`. В репозитории и frontend их нет.

## Локальные файлы

- EBS: `ebs/`
- Extension frontend: `extension/`
- ZIP для Hosted Test: `extension/dist/tipbot-extension-assets.zip`
- Публичный EBS origin уже записан в `extension/js/ebs-config.js`.
- Тестовые случайные credentials для smoke: локальный `.secrets/tipbot-ebs/`, не публиковать.

## Команды на VPS

```bash
sudo systemctl status tipbot-ebs
sudo systemctl restart tipbot-ebs
sudo journalctl -u tipbot-ebs -n 100 --no-pager
sudo journalctl -u caddy -n 100 --no-pager
curl http://127.0.0.1:8080/health
```

После изменения Python-кода скопировать изменённые файлы в `/home/tipbot/ebs/app/ebs/`, установить обновлённые runtime requirements через `/home/tipbot/ebs-venv/bin/pip install --requirement /home/tipbot/ebs/app/ebs/requirements.txt` и перезапустить `tipbot-ebs`. После изменения секретов или `channels.json` также требуется restart. Layout API является additive и не меняет прежний tip contract; PubSub использует Client ID из configured origin без нового секрета.

## Оставшиеся настройки реального канала

1. В Twitch Developer Console создать Extension и включить Video Overlay + Request Identity Link.
2. Установить в EBS настоящий `TWITCH_EXTENSION_SECRET` из Console и `TWITCH_EXTENSION_ORIGIN=https://<client-id>.ext-twitch.tv`.
3. В `channels.json` заменить тестовый numeric channel ID и токен на настоящие значения канала. Для каждого канала генерируется отдельный длинный токен.
4. На компьютере стримера создать `RuntimeRoot/config/extension.local.json` по `extension.local.example.json`, указав `wss://tipbot-ebs.152.228.122.220.sslip.io/ws/tipbot`, настоящие channel ID/token и `enabled=true` только после обновления локального TipBot.
5. Добавить EBS origin в Twitch URL-fetch allowlist и загрузить `extension/dist/tipbot-extension-assets.zip`.
6. Не передавать Extension secret или channel token через чат. Сохранять их только в исключённых локальных файлах.

Пока выполнен только технический smoke с тестовыми случайными credentials. Настоящий `C:\TipStreamers.bot` и production balances не изменялись.
