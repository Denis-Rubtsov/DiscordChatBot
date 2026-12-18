# DiscordChatBot

Discord-бот с личностью милой кошкодевочки (Мурка 🐱), отвечающий через OpenAI (`gpt-5.4-mini` по умолчанию).

Бот отвечает:
- на любые сообщения в личных сообщениях (DM);
- на упоминания (`@Мурка ...`) и ответы (reply) на её сообщения в текстовых каналах сервера — а после первого упоминания в канале начинает отвечать на все сообщения в нём, без повторных упоминаний.

Контекст диалога хранится отдельно по каждому каналу (последние 50 обменов репликами) и вместе со списком «активных» каналов сохраняется на диск (`StateFile`, по умолчанию `botstate.json`) — переживает перезапуски.

**Остальные умения:**
- `!мнение @кто-то` (или `!мнение имя`) — Мурка публично рассказывает, что думает об участнике, по своей памяти отношений.
- Понимает присланные картинки (вложения-изображения уходят в модель вместе с текстом) и рисует свои по просьбе «нарисуй ...» (`OpenAI__ImageModel`, по умолчанию `gpt-image-1`).
- Изредка (≈8% сообщений, на которые она не отвечает) ставит эмодзи-реакцию по смыслу сообщения.
- Может раз в 3-6 часов сама вставить короткую реплику в живой разговор, идущий без неё.
- Приветствует новичков на сервере (нужен привилегированный **Server Members Intent**, см. настройку; аварийное отключение — `Discord__GuildMembersIntent=false`).
- Следит за правилами сервера из системного промпта: на явный мат/политику может мягко напомнить пункт правил (быстрый словарный префильтр + подтверждение моделью, не чаще раза в 2 минуты на канал; наказаний не выносит).

**Память об отношениях.** Отдельно от истории диалога бот ведёт долговременную заметку о каждом участнике сервера (по его Discord ID), которая переживает перезапуски — хранится в JSON-файле (`RelationshipsFile`, по умолчанию `relationships.json`, создаётся автоматически рядом с бинарником). После каждого ответа модель сама обновляет эту заметку (кто ей этот человек, как она к нему относится, что помнит важного) и учитывает её в следующих ответах этому же человеку в любом канале.

**Голосовой чат.** `!войс` в текстовом канале — бот заходит в тот голосовой канал, где сейчас находится написавший, и ведёт живой голосовой разговор через OpenAI Realtime API (`gpt-realtime-2.1` по умолчанию): слушает всех говорящих, распознаёт речь и отвечает голосом, без отдельных команд на "начать говорить" — определение реплик (voice activity detection) на стороне модели. `!развойс` — выйти. Голос настраивается через `OpenAI__RealtimeVoice` (по умолчанию `shimmer`; варианты — alloy, ash, ballad, coral, echo, sage, shimmer, verse, marin, cedar).

Требует нативных `libopus`/`libsodium`/`libdave` на хосте (см. деплой ниже) и права **Connect**/**Speak** для бота в голосовых каналах на сервере. С марта 2026 Discord требует E2EE (протокол DAVE) для голосовых соединений — без `libdave.so` рядом с бинарником подключение к голосовому каналу закрывается ошибкой 4017 "E2EE/DAVE protocol required".

> Эта фича реализована по документированному API, но живое качество голоса (задержки, естественность реплик, обрезание речи при перебивании) я проверить сам не могу — нет доступа к голосовому каналу Discord. Проверяй на слух и присылай, что не так — донастрою.

## Настройка

1. Создай приложение в [Discord Developer Portal](https://discord.com/developers/applications), добавь Bot.
2. В разделе Bot включи **Message Content Intent** и **Server Members Intent** (Privileged Gateway Intents) — без первого бот не увидит текст сообщений, без второго не узнает о новичках (а если интент запрошен, но не включён в портале, Discord вообще рвёт соединение с кодом 4014 — тогда либо включи его, либо поставь `Discord__GuildMembersIntent=false`).
3. Скопируй Bot Token.
4. Пригласи бота на сервер через OAuth2 URL Generator со scope `bot` и правами как минимум "Send Messages" и "Read Message History".
5. Получи OpenAI API-ключ на platform.openai.com.

Задай реальные значения через переменные окружения (не редактируй `appsettings.json` — там только плейсхолдеры, чтобы не закоммитить секреты):

```bash
export Discord__Token="..."
export OpenAI__ApiKey="..."
```

Опционально:
- `OpenAI__Model` — модель OpenAI (по умолчанию `gpt-5.4-mini`).
- `OpenAI__RealtimeModel` — модель для голосового чата (по умолчанию `gpt-realtime-2.1`).
- `OpenAI__RealtimeVoice` — голос для `!войс` (по умолчанию `shimmer`).
- `OpenAI__ImageModel` — модель генерации картинок (по умолчанию `gpt-image-1`).
- `SystemPromptFile` — путь к файлу с системным промптом личности; перечитывается при каждом ответе, так что правки применяются без перезапуска. Этот же промпт (вместе с правилами сервера и заметками об участниках в канале) получает голосовая Мурка при `!войс`.
- `StateFile` — путь к файлу состояния (история каналов + «активные» каналы); на VPS стоит указать вне `out/`, например `/data/discordchatbot-state.json`.
- `Discord__GuildMembersIntent` — `false` отключает привилегированный Server Members Intent (и приветствие новичков вместе с ним).

## Деплой на VPS (systemd)

Файлы в `deploy/` рассчитаны на VPS с уже установленным .NET 10 SDK/Runtime (тот же сервер и та же схема, что и у бота Vlk/WolfsQuotes: репозиторий в `/root`, публикация в поддиректорию `out/`, реальные секреты — прямо в `out/appsettings.json`, который никогда не коммитится).

**Первоначальная настройка (один раз, на самой VPS, от root):**

```bash
# нужно для голосового чата (!войс)
apt-get install -y libopus0 libsodium23
# apt-пакеты дают только версионированные .so (libopus.so.0 и т.п.), а .NET P/Invoke
# ищет безверсийные имена — без симлинков голосовые вызовы падают с DllNotFoundException
ln -sf /usr/lib/x86_64-linux-gnu/libopus.so.0 /usr/lib/x86_64-linux-gnu/libopus.so
ln -sf /usr/lib/x86_64-linux-gnu/libsodium.so.23 /usr/lib/x86_64-linux-gnu/libsodium.so
ldconfig

git clone https://github.com/Denis-Rubtsov/DiscordChatBot.git /root/DiscordChatBot
cd /root/DiscordChatBot
dotnet publish DiscordChatBot/DiscordChatBot.csproj -c Release -o out

# libdave (обязательное с 03/2026 E2EE-шифрование голоса) — готового apt-пакета нет,
# берём прекомпилированный .so прямо с GitHub-релиза discord/libdave
curl -sSL -o /tmp/libdave.zip https://github.com/discord/libdave/releases/download/v1.1.1/cpp/libdave-Linux-X64-boringssl.zip
unzip -o -j /tmp/libdave.zip 'lib/libdave.so' -d out/

# заполни реальными значениями (этот файл не в git — редактируется только на сервере);
# RelationshipsFile стоит указать вне out/, например /data/relationships.json,
# чтобы не терялось при следующем dotnet publish
$EDITOR out/appsettings.json

cp deploy/discordchatbot.service /etc/systemd/system/discordchatbot.service
systemctl daemon-reload
systemctl enable --now discordchatbot
```

**Обновление после пуша в main** — на VPS:

```bash
cd /root/DiscordChatBot && bash deploy/deploy.sh
```

(или удалённо: `ssh <host> 'cd DiscordChatBot && bash deploy/deploy.sh'`).

`deploy.sh` бэкапит и восстанавливает `out/appsettings.json` вокруг `dotnet publish`, так что реальные секреты не затираются плейсхолдерами из репозитория. Исключение: если коммит добавляет новый ключ конфига (как `OpenAI:RealtimeModel`) — его придётся один раз дописать в `out/appsettings.json` на сервере вручную, старый бэкап этого ключа не содержит.

Логи: `journalctl -u discordchatbot -f`.
