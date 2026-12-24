# Выкладка и откат

Как образы попадают в реестр и на стенды (E01-03, #10). Хостинг ещё не выбран (открытый вопрос в
[PROJECT_STATE.md](PROJECT_STATE.md)): всё ниже работает без сервера, а подключение стенда — это значения в
настройках GitHub, перечисленные в разделе «Что нужно от владельца». Настройки приложений —
[CONFIG.md](CONFIG.md), правила секретов — [ADR-0007](adr/0007-configuration-and-secrets.md), миграции —
[ADR-0004](adr/0004-database-migrations.md), решение о выкладке — [ADR-0010](adr/0010-images-and-deployment.md).

## Образы

Шесть образов, список — только в `scripts/images.ps1`. Реестр — GHCR, имя — `ghcr.io/<владелец>/<репозиторий>/<образ>`
(в нижнем регистре).

| Образ | Что внутри | Dockerfile |
| --- | --- | --- |
| `api` | `backend/src/Api`, порт 8080, `/health/live`, `/health/ready`, `/metrics` (ADR-0015); лимиты частоты в Redis, адрес клиента из `X-Forwarded-For` Caddy (`Http__TrustedProxies`, ADR-0016) | `backend/Dockerfile`, цель `api` |
| `workers` | `backend/src/Workers` | `backend/Dockerfile`, цель `workers` |
| `migrator` | `backend/src/Migrator`, по умолчанию `migrate` | `backend/Dockerfile`, цель `migrator` |
| `telegram-gateway` | `backend/src/Telegram/Gateway`, без портов (ADR-0236) | `backend/Dockerfile`, цель `telegram-gateway` |
| `frontend` | сервер Nuxt (`.output`), порт 3000 | `frontend/Dockerfile` |
| `admin` | сборка Vite за nginx без root, порт 8080 | `admin/Dockerfile` |

Базовые образы закреплены по дайджесту (`тег@sha256:…`); Renovate обновляет тег и дайджест вместе. Образы
бэкенда работают от непривилегированного пользователя базового образа, секретов в образах нет.

Теги:

- `sha-<7 знаков коммита>` — у каждой сборки из `main`; **этим тегом выкладывают и откатывают**;
- `latest` — последняя сборка из `main`;
- `<версия>` и `<мажор>.<минор>` (например `0.2.0` и `0.2`) — когда release-please выпускает релиз
  (`release.yml` вызывает `images.yml` с тегом релиза).

Собрать локально: `pwsh scripts/images.ps1` (теги `local/kitabber/<образ>:local`).

## Рабочие процессы

| Файл | Когда | Что делает |
| --- | --- | --- |
| `.github/workflows/images.yml`, задание `build` | каждый PR и каждое слияние в `main` | собирает все образы, прогоняет смоук выкладки (`scripts/deploy-test.ps1 -Smoke`); в `main` публикует в GHCR |
| `.github/workflows/images.yml`, задание `deploy-stage` | слияние в `main`, если переменная репозитория `DEPLOY_STAGE` = `true` | выкладывает только что опубликованный `sha-…` на stage через `deploy.yml` |
| `.github/workflows/deploy.yml` | вручную (Actions → deploy → Run workflow) или из `images.yml` | выкладывает выбранный тег на `stage` или `production` |
| `.github/workflows/release.yml`, задание `images` | release-please создал релиз | публикует образы с номером версии |

Публикация использует только `GITHUB_TOKEN` с правом `packages: write`, ключей владельца не нужно. Пока
`DEPLOY_STAGE` не задана, `deploy-stage` пропускается, и CI зелёный без единого секрета хостинга.

## Стенд stage

Файл — `deploy/compose.stage.yaml`, шаблон значений — `deploy/stage.env.example`. Состав: `api`, `workers`,
`frontend`, `admin`, `migrator` (профиль `tools`, запускается только выкладкой), PostgreSQL, Redis, RabbitMQ и
Caddy, а также телеметрия и резервные копии (ниже). Наружу смотрит только Caddy (порты 80 и 443), он сам получает сертификаты Let's Encrypt:

- `SITE_ADDRESS` (например `stage.example.org`): `/api/*`, `/openapi/*`, `/health/*` и хаб реального времени `/hubs/*`
  (WebSocket проходит через Caddy без настроек, ADR-0019) → `api` (`/metrics` наружу не отдаётся), остальное →
  `frontend`; `/img/*` → `imgproxy` (ресайз и конвертация изображений по подписанным ссылкам, ADR-0037; бакет
  он читает тем же ключом `MEDIA_STORAGE_*`, ответы кэшируются на год — CDN можно поставить перед сайтом);
- `ADMIN_ADDRESS` (например `admin.stage.example.org`): `/api/*`, `/.well-known/openid-configuration`,
  `/connect/token` и `/connect/revoke` → `api` (панель зовёт API и токены на своём адресе, ADR-0170), остальное →
  `admin`. Клиент `admin` провайдера регистрируется с адресом возврата `https://<ADMIN_ADDRESS>/auth/callback`
  (`Identity__Clients__Admin__RedirectUris` в compose-файле); войти в панель могут только модераторы и выше;
- `GRAFANA_ADDRESS` (например `grafana.stage.example.org`) → `grafana` (вход только паролем администратора).

Хосты бэкенда работают в окружении `Staging`: секрет в файле настроек там — ошибка запуска (ADR-0007). Строки
подключения собираются в compose-файле из паролей, пароли приходят из env-файла. OpenSearch (поиск, ADR-0094)
работает на стенде одним узлом внутри сети стенда, без опубликованного порта; после первого развёртывания и после
смены схемы индексов индексы заполняются командой `docker compose run --rm workers search-reindex`. ClickHouse
(события просмотров, ADR-0234) по умолчанию выключен: сервис `clickhouse` стоит в профиле `analytics` compose-файла и
запускается, когда владелец его включит (ниже). Остальная инфраструктура (хранилище файлов, почта) добавится на стенд вместе с задачами, которые начнут ею
пользоваться; управляемые сервисы хостинга можно подставить вместо контейнеров, поменяв строки подключения.

### Шлюз Telegram

[ADR-0236](adr/0236-telegram-gateway-delivery.md). По умолчанию выключен: сервис `telegram-gateway` стоит в профиле
`telegram`. Пока на его события не подписан модуль переноса постов (#226), включать его стоит только для проверки связи.

Чтобы включить, владелец:

1. Создаёт в `@BotFather` бота моста — не того, через которого входят люди.
2. Заводит на брокере виртуальный хост и пользователя шлюза с правами только на две очереди (команды выполняются в
   контейнере `rabbitmq` стенда, пароль — свой):

   ```sh
   rabbitmqctl add_vhost telegram
   rabbitmqctl set_permissions -p telegram platform '.*' '.*' '.*'
   rabbitmqctl add_user telegram-gateway '<пароль>'
   Q='^telegram-(events|commands)(_error|_skipped)?$'
   rabbitmqctl set_permissions -p telegram telegram-gateway "$Q" "$Q" "$Q"
   ```

3. Задаёт секреты окружения: `TELEGRAM_BRIDGE_URL` = `amqp://platform:<RABBITMQ_PASSWORD>@rabbitmq:5672/telegram`,
   `TELEGRAM_GATEWAY_URL` = `amqp://telegram-gateway:<пароль>@rabbitmq:5672/telegram`, `TELEGRAM_BOT_TOKEN`.

При выкладке руками — те же значения в env-файле и `COMPOSE_PROFILES=telegram`.

**На другом сервере** (там, где Telegram доступен) вместо шагов с `TELEGRAM_GATEWAY_URL` и `TELEGRAM_BOT_TOKEN` запускается
один контейнер; портов он не открывает. В `gateway.env` (права 600) — `Telegram__Gateway__BotToken`,
`ConnectionStrings__TelegramRabbitMq=amqps://telegram-gateway:<пароль>@<адрес стенда>:5671/telegram` и пути `/tls/…` в
`Telegram__RabbitMq__CaFile`, `Telegram__RabbitMq__CertificateFile`, `Telegram__RabbitMq__KeyFile` ([CONFIG.md](CONFIG.md)):

```sh
docker run -d --name telegram-gateway --restart unless-stopped --env-file gateway.env \
  -v /etc/telegram-gateway/tls:/tls:ro ghcr.io/<владелец>/<репозиторий>/telegram-gateway:<тег стенда>
```

Файлы в `/tls` должен читать пользователь образа (UID 1654). Второй шлюз с тем же токеном запускать нельзя: Telegram ответит
обоим ошибкой 409. Порт 5671 на стенде открывается настройкой:

#### Порт AMQPS для шлюза на другом сервере

По умолчанию закрыт. С `TELEGRAM_AMQPS_PORT` выкладка добавляет к compose-файлу `deploy/compose.stage.amqps.yaml`: брокер
публикует только 5671, с TLS 1.2 и новее, и требует сертификат клиента, подписанный вашим центром. Порт 5672 остаётся внутри
сети стенда, консоли управления нет. До первого обращения к Docker `scripts/deploy.ps1` проверяет все значения (заданы,
сертификат не истёк, ключ от него, мост смотрит в виртуальный хост `telegram`); если что-то не так, выкладка
останавливается с объяснением и ничего не меняет. Затем каждая выкладка создаёт или обновляет виртуальный хост `telegram`,
права `platform` в нём и пользователя `telegram-gateway` с правами только на очереди моста; шаг 2 выше не нужен.

1. **Сертификаты.** Свой центр сертификации, только для моста: сертификат любого клиента, подписанный этим центром, брокер
   примет, поэтому публичный центр не подходит. Ключ центра (`ca.key`) храните отдельно от обоих серверов.

   ```sh
   HOST=broker.stage.example.org   # имя, по которому шлюз обращается к стенду
   openssl req -x509 -newkey rsa:3072 -nodes -days 3650 -subj '/CN=Telegram bridge CA' -keyout ca.key -out ca.pem
   openssl req -newkey rsa:3072 -nodes -subj "/CN=$HOST" -keyout server.key -out server.csr
   printf 'subjectAltName=DNS:%s\nextendedKeyUsage=serverAuth\n' "$HOST" > server.ext
   openssl x509 -req -in server.csr -CA ca.pem -CAkey ca.key -CAcreateserial -days 365 -extfile server.ext -out server.pem
   openssl req -newkey rsa:3072 -nodes -subj '/CN=telegram-gateway' -keyout client.key -out client.csr
   printf 'extendedKeyUsage=clientAuth\n' > client.ext
   openssl x509 -req -in client.csr -CA ca.pem -CAkey ca.key -CAcreateserial -days 365 -extfile client.ext -out client.pem
   ```

   На сервер шлюза — `ca.pem`, `client.pem`, `client.key`. Имя в `amqps://` должно совпасть с `HOST`.
2. **Значения окружения** (таблица ниже): `TELEGRAM_AMQPS_PORT` = `5671`; `TELEGRAM_AMQPS_CA`, `TELEGRAM_AMQPS_CERTIFICATE` и
   секрет `TELEGRAM_AMQPS_KEY` — файлы `ca.pem`, `server.pem`, `server.key` одной строкой: `base64 -w0 <файл>`; секрет
   `TELEGRAM_GATEWAY_PASSWORD` — `openssl rand -hex 24`, он же в адресе у шлюза; `TELEGRAM_BRIDGE_URL` с `/telegram` на конце.
   `TELEGRAM_BOT_TOKEN` на стенде не задавать.
3. **Сетевой экран:** входящий 5671 только с адреса сервера шлюза. Правило задавайте в экране хостинга или в цепочке
   `DOCKER-USER`: опубликованные Docker порты обходят обычные правила `ufw`.
4. **Мост уже работал в другом виртуальном хосте** (`TELEGRAM_BRIDGE_URL` оканчивался на `/`) — сначала опустошите старые
   очереди: в новый хост сообщения сами не переходят. `dc` — как в [RUNBOOK.md](RUNBOOK.md):

   ```sh
   dc stop workers            # новых команд нет; они ждут в очередях ядра
   dc exec rabbitmq rabbitmqctl list_queues name messages   # ждать telegram-commands = 0
   dc stop telegram-gateway   # новых событий нет; они ждут у Telegram до 24 часов
   dc start workers           # ждать telegram-events = 0
   dc stop workers            # и ещё раз проверить обе очереди
   ```

   Если в `telegram-commands` снова что-то есть, запустите шлюз и повторите. Сообщения в `telegram-*_error` разберите
   отдельно. Шлюз на другом сервере на это время останавливается так же. Когда обе очереди пусты, меняйте значения и выкладывайте.
5. **Выкладка.** Брокер перезапускается один раз; очереди ядра и моста при этом сохраняются. Потом запустите шлюз.

Сертификат или пароль обновляют так же: новые значения и выкладка тем же тегом. Меняя пароль, сразу поменяйте его у шлюза.
Стенд с открытым портом обновляйте только `scripts/deploy.ps1`: `docker compose up` с одним основным файлом закрыл бы порт.
**Выключить порт** — убрать `TELEGRAM_AMQPS_PORT` и выложить; очереди, виртуальный хост `telegram` и его пользователь остаются.

### Телеметрия стенда

[ADR-0069](adr/0069-stage-telemetry.md). В том же compose-файле: коллектор OpenTelemetry (`otel-collector`),
Prometheus, Loki, Tempo и Grafana. API и воркеры шлют трассы, метрики и логи по OTLP на
`http://otel-collector:4317`; коллектор отдаёт трассы в Tempo, логи в Loki, метрики в Prometheus (приёмник OTLP
Prometheus). Prometheus ещё снимает `/metrics` API внутри сети (задание `platform-api-scrape`). Портов наружу у
них нет; Grafana открыта только через Caddy на `GRAFANA_ADDRESS`, анонимного входа и регистрации нет.

- **Хранение — 14 дней** в каждом хранилище (Prometheus ещё не больше 10 ГБ); тома `prometheus`, `loki`, `tempo`,
  `grafana`. Консольный вывод контейнеров docker хранит не больше 5 × 20 МБ на контейнер.
- **API пишет журнал запросов** (`Microsoft.AspNetCore.Hosting.Diagnostics` на уровне `Information`): строка на
  запрос с trace id. Строки проб и `/metrics` коллектор отбрасывает.
- **Grafana**: источники данных Prometheus, Loki и Tempo уже настроены; из строки лога — переход к трассе
  (поле `trace_id`), из спана — к логам его трассы. Папка **Kitabber**: дашборды «API» (запросы, задержки, доля
  5xx, логи), «.NET runtime» (память, GC, процессор, пул потоков, исключения) и «PostgreSQL (Npgsql)» (пул
  соединений, длительность и ошибки команд). Дашборды и источники — код в compose-файле, правки в интерфейсе не
  сохраняются.
- **Алерты на ключевые метрики** ([ADR-0267](adr/0267-backups-alerts-and-recovery.md)): `ApiServerErrors` (больше 5%
  ответов API — 5xx пять минут), API, воркеры, база, диск сервера, outbox, брокер и резервные копии — список, пороги и
  что делать по каждому — [RUNBOOK.md](RUNBOOK.md). Метрики для них снимают `postgres-exporter` (с запросом
  `kitabber_outbox` — неотправленные события каждой схемы), `node-exporter` (диск сервера; ему смонтирован корень
  хоста только для чтения) и плагин `rabbitmq_prometheus` образа RabbitMQ (порт 15692 внутри сети). Правила в
  Prometheus, Grafana показывает их в Alerting. Канала оповещений пока нет (см. «Что нужно от владельца»).
- **Алерты шлюза Telegram** ([ADR-0258](adr/0258-telegram-gateway-limits-and-watch.md)), только при включённом мосте:
  `TelegramGatewayDown` — шлюз не отвечает ядру больше пяти минут (воркеры спрашивают его каждые 30 секунд через
  очередь команд), `TelegramGatewayCannotReachTelegram` — шлюз отвечает, но Telegram не отвечает ему десять минут.
  Дашборд «Шлюз Telegram»: молчание, задержки очередей в обе стороны, поток через мост, ожидание лимитов Telegram.
  Правила проверяет `promtool` (`deploy/prometheus-rules.test.yaml`). Шлюз на другом сервере шлёт свои метрики
  `telegram.gateway.*` на стенд, только если ему задать `OTEL_EXPORTER_OTLP_ENDPOINT` стенда; алертам это не нужно.
- **Пароль Grafana** Grafana берёт из `GRAFANA_ADMIN_PASSWORD` только при первом запуске, когда создаёт
  администратора. Сменить потом:
  `docker compose -f deploy/compose.stage.yaml --env-file stage.env exec grafana grafana cli admin reset-admin-password <новый>`
  и обновить секрет.
- Nuxt пока не шлёт телеметрию (JS-SDK OpenTelemetry не подключён, ADR-0015); коллектор принимает и OTLP/HTTP на
  порту 4318 для него.

### Резервные копии

[ADR-0267](adr/0267-backups-alerts-and-recovery.md), инструкция — [RUNBOOK.md](RUNBOOK.md). Сервис `backup` (образ
`postgres` той же версии) каждые `BACKUP_INTERVAL_HOURS` (6 ч) делает `pg_dump` всей базы в том `backups` и
хранит копии `BACKUP_RETENTION_DAYS` (14 дней); восстановление — `docker compose … run --rm backup restore latest --yes`.
Сервис `backup-offsite` (профиль `backup-offsite`; выкладка включает его, когда задан `BACKUP_STORAGE_BUCKET`)
копирует дампы в бакет S3 владельца каждые 15 минут. Оба отчитываются по OTLP коллектору (метрики
`kitabber_backup_*`), на них смотрят алерты `Backup*`. Пока бакета нет, копии лежат на диске самого сервера.

Тот же файл годится для `production` с другим env-файлом и другим `STAGE_PROJECT`; отдельный боевой файл
появится, когда боевому стенду понадобится иное (реплики, внешние базы).

### Данные брокера

RabbitMQ хранит очереди, виртуальные хосты и пользователей под именем своего узла. Имя выбирает `broker-start` в
`deploy/compose.stage.yaml` при первом запуске контейнера и записывает в том, в файл `node-name`; дальше оно не меняется (#754):

- новый стенд — `rabbit@rabbitmq`;
- стенд, который работал до #754, — имя узла, писавшего в том последним. Данные ещё более старых контейнеров остаются в
  `/var/lib/rabbitmq/mnesia` и не используются.

Поэтому очереди переживают новый контейнер при любой выкладке, откате на прежний тег, `docker compose up` и `down` без
`-v`, с портом AMQPS и без него. Если понять, чьи данные в томе, нельзя, брокер не запускается, а в его логе написано, что
делать. Не выкладывайте стенд compose-файлом из коммита до #754: тот брокер начнёт с пустых данных (прежние вернутся со
следующей выкладкой нынешним файлом).

## Выкладка

`scripts/deploy.ps1 -EnvFile <env-файл> -Tag <тег>` по шагам:

1. проверяет compose-файл (`docker compose config`);
2. скачивает образы тега;
3. запускает мигратор **новой** версии: `docker compose run --rm migrator migrate`. Если миграция упала,
   выкладка останавливается, а работающая версия продолжает работать (это проверяет смоук);
4. заменяет контейнеры (`docker compose up --detach --wait`) и ждёт всех healthcheck.

С `TELEGRAM_AMQPS_PORT` перед шагом 1 проверяются настройки порта, а перед шагом 4 заменяется брокер и готовится доступ шлюза
(«Порт AMQPS для шлюза на другом сервере»).

API при старте не мигрирует (ADR-0004), поэтому шаг 3 обязателен и идёт до шага 4. Миграции пишутся так, чтобы
старая версия API работала на новой схеме (сначала добавляем, удаляем — следующим релизом); иначе откат образа
без отката схемы невозможен.

Docker берётся обычный: локальный или на сервере стенда через `DOCKER_HOST=ssh://пользователь@хост`. Так
работает `deploy.yml`: он пишет env-файл из значений GitHub-окружения на раннер и управляет Docker сервера по
SSH, ничего не копируя на сервер.

Руками с машины владельца:

```powershell
$env:DOCKER_HOST = 'ssh://deploy@stage.example.org'
docker login ghcr.io            # если пакеты приватные
pwsh scripts/deploy.ps1 -EnvFile stage.env -Tag sha-1a2b3c4
```

**stage** выкладывается сам после каждого слияния в `main` (когда подключён). **production** — только вручную:
Actions → deploy → Run workflow → `production` и тег, проверенный на stage. Окружение `production` в GitHub
должно требовать подтверждения владельца (Settings → Environments → production → Required reviewers).

## Откат

Откат — это выкладка более раннего тега тем же способом: Actions → deploy → Run workflow → стенд и предыдущий
успешный `sha-…` (он есть в сводке прошлого запуска deploy и в списке пакетов GHCR), или
`scripts/deploy.ps1 -Tag <предыдущий тег>`. Скрипт печатает, какой тег работал до выкладки.

Схема базы при этом **не откатывается**: миграции идут только вперёд, старая версия работает на новой схеме.
Если откатить нужно и схему (миграция оказалась ошибочной), сделайте это **до** выкладки старого тега и
мигратором **новой** версии — только он знает, как отменить свои миграции:

```powershell
docker compose -f deploy/compose.stage.yaml --env-file stage.env run --rm migrator rollback <схема>
pwsh scripts/deploy.ps1 -EnvFile stage.env -Tag <предыдущий тег>
```

`rollback <схема>` отменяет одну последнюю миграцию одного модуля (ADR-0004); повторите для каждой миграции,
которую нужно отменить. Перед откатом схемы на production сделайте резервную копию базы.

## Фича-флаги

Флаг функции (ADR-0125) переключается на работающем стенде мигратором, без выкладки; сайт показывает новое значение
со следующей загрузки страницы:

```powershell
docker compose -f deploy/compose.stage.yaml --env-file stage.env run --rm migrator flags
docker compose -f deploy/compose.stage.yaml --env-file stage.env run --rm migrator flags set postReport on
```

Первая команда печатает все флаги со значениями, вторая включает (`on`) или выключает (`off`) один. Список флагов —
`FeatureFlagCatalog` модуля FeatureFlags.

## Роли

Роли платформы — `moderator`, `editor`, `admin` ([ADR-0168](adr/0168-roles-and-permissions.md), матрица прав —
[PERMISSIONS.md](PERMISSIONS.md)). Первого администратора выдаёт оператор мигратором: человек сначала регистрируется
на стенде, потом ему выдаётся роль по почте или по `account_id`:

```powershell
docker compose -f deploy/compose.stage.yaml --env-file stage.env run --rm migrator roles grant admin@example.com admin
docker compose -f deploy/compose.stage.yaml --env-file stage.env run --rm migrator roles
docker compose -f deploy/compose.stage.yaml --env-file stage.env run --rm migrator roles revoke <почта|account-id> editor
docker compose -f deploy/compose.stage.yaml --env-file stage.env run --rm migrator roles audit
```

`roles` печатает держателей ролей, `roles audit` — последние 200 строк журнала. Роль действует со следующего запроса,
перевходить не нужно. Каждая выдача и снятие пишется в журнал `identity.role_audit` с источником `command`; последнего
администратора снять нельзя — сначала выдайте роль другому. Дальше роли меняет администратор через API
`/api/v1/admin/roles` (раздел «Роли» админ-панели — #167). В панель (`https://<ADMIN_ADDRESS>/`) входят тем же
аккаунтом, что на сайте; без роли от модератора и выше она отвечает «Нет доступа».

## Сухой прогон слияния аккаунтов

План слияния аккаунтов с другим проектом владельца — [ADR-0269](adr/0269-account-merge-plan.md). Выгрузку
аккаунтов другого проекта (формат `account-export/v1`) мигратор сравнивает с аккаунтами стенда и пишет отчёт о
совпадениях и конфликтах; в базе ничего не меняется:

```powershell
docker compose -f deploy/compose.stage.yaml --env-file stage.env run --rm -v ./export.json:/data/export.json migrator merge-plan /data/export.json > report.json
```

Итог (`accounts N: new …, match …, conflict …, rejected …`) печатается в поток ошибок; код выхода 2 — выгрузка
неверна, причина там же. Почт в отчёте нет: аккаунты названы `account_id`.

## Проверка

- `scripts/deploy-test.ps1` (шаг `deploy config` в `scripts/verify.ps1`): базовые образы закреплены по
  дайджесту; stage-compose запускает ровно образы из `scripts/images.ps1` и проходит `docker compose config` с
  шаблоном; `images.yml` собирает на PR, публикует в GHCR из `main` с тегами `sha-…`, `latest` и версии и не
  требует секретов, кроме `GITHUB_TOKEN`; `deploy-stage` закрыт переменной; `deploy.yml` запускается только
  вручную или вызовом; каждое значение, которое читают рабочие процессы, описано в этом документе. Порт AMQPS
  (`scripts/deploy-test-amqps.ps1`): без настройки вызовы Docker обычные; с неполными или неверными значениями
  выкладка отказывает до первого вызова; с полными меняется только брокер и публикуется только 5671.
- `scripts/deploy-test.ps1 -Smoke` (задание `images / build` на каждом PR; локально — шаг `deploy smoke` при
  `VERIFY_IMAGES=1`): собирает образы, выкладывает stage-compose на этот Docker, обновляет до другого тега,
  проверяет, что упавшая миграция останавливает выкладку и оставляет работающую версию, откатывает и каждый раз
  проверяет через Caddy сайт, `/health/live` API и админку (включая клиентский маршрут). После первой выкладки —
  телеметрию: Grafana без пароля отвечает 401; запрос к API с заданным `traceparent` даёт через источники
  данных Grafana трассу в Tempo, строку лога этой трассы в Loki и метрику запросов в Prometheus; Prometheus
  снимает `/metrics` API, правило `ApiServerErrors` загружено, три дашборда на месте; в Prometheus приходят метрики
  копий базы, `postgres-exporter`, `node-exporter`, RabbitMQ и воркеров (входы алертов RUNBOOK.md).
  Данные брокера (`scripts/deploy-test-broker.ps1`): первая выкладка идёт compose-файлом, каким он был до #754, и сообщение в
  долговременной очереди переживает обновление, откат, `docker compose up` без скрипта, удаление контейнера, включение и
  выключение порта AMQPS; то же — на новом стенде; неизвестные данные брокер не затирает.
- `scripts/backup-test.ps1` (шаг `backup restore` в `scripts/verify.ps1`): копия засеянной базы скриптом
  сервиса `backup` восстанавливается в свежий сервер с теми же данными, в том числе из бакета (MinIO) — подробно
  в RUNBOOK.md, «Проверка».
- Статическая часть проверяет и телеметрию: хосты бэкенда шлют OTLP коллектору, порты публикует только Caddy,
  Caddy не отдаёт наружу ничего, кроме Grafana, пароль Grafana — из `GRAFANA_ADMIN_PASSWORD`, срок хранения
  Prometheus, Loki и Tempo — от 7 до 15 дней, дашборды — JSON и ссылаются только на настроенные источники.

Что автотест не доказывает: что публикация в GHCR и выкладка на реальный сервер прошли — это видно только в
запуске `images` на `main` и `deploy` после подключения стенда.

## Что нужно от владельца

Чтобы подключить stage (production — то же самое в окружении `production`):

1. **Сервер** с Docker Engine и плагином compose, открытыми портами 80 и 443, пользователем для выкладки в группе
   `docker`. Хватит 2 vCPU и 4 ГБ памяти на нынешний состав.
2. **Домен**: три записи DNS на сервер — для сайта, админки и Grafana. С телеметрией серверу нужно ещё около
   1 ГБ памяти и до 20 ГБ диска под 14 дней хранения.
3. **Почтовый сервис** с SMTP (любой, [ADR-0017](adr/0017-mail.md)) и домен отправителя: в DNS этого домена —
   записи SPF, DKIM и DMARC, которые даст почтовый сервис; без них письма попадут в спам. Значения SMTP — в
   таблице ниже. Имя отправителя по умолчанию — название продукта из `brand/brand.json`.
4. **GitHub → Settings → Environments → `stage`**:

   | Имя | Вид | Что это |
   | --- | --- | --- |
   | `DEPLOY_HOST` | переменная | адрес сервера для SSH |
   | `DEPLOY_USER` | переменная | пользователь для выкладки на сервере |
   | `SITE_ADDRESS` | переменная | домен сайта, например `stage.example.org` |
   | `ADMIN_ADDRESS` | переменная | домен админки, например `admin.stage.example.org` |
   | `DEPLOY_SSH_KEY` | секрет | закрытый ключ SSH этого пользователя (отдельный ключ только для выкладки) |
   | `DEPLOY_KNOWN_HOSTS` | секрет | строка `ssh-keyscan <хост>` — отпечаток сервера, проверенный вами |
   | `POSTGRES_PASSWORD` | секрет | пароль PostgreSQL стенда (длинный случайный) |
   | `REDIS_PASSWORD` | секрет | пароль Redis стенда |
   | `RABBITMQ_PASSWORD` | секрет | пароль RabbitMQ стенда |
   | `SMTP_HOST` | переменная | SMTP-сервер почтового сервиса, например `smtp.example.org` (ADR-0017) |
   | `SMTP_PORT` | переменная | порт SMTP: `587` или `465` |
   | `SMTP_SECURITY` | переменная | защита соединения: `StartTls` (порт 587) или `SslOnConnect` (порт 465) |
   | `SMTP_USERNAME` | переменная | логин SMTP |
   | `SMTP_PASSWORD` | секрет | пароль SMTP или ключ почтового сервиса |
   | `MAIL_FROM` | переменная | адрес отправителя писем, например `noreply@stage.example.org` |
   | `MAIL_UNSUBSCRIBE_KEY` | секрет | ключ подписи ссылок «Отписаться» в письмах (ADR-0214), не короче 32 символов: `openssl rand -base64 32` |
   | `MAIL_UNSUBSCRIBE_PREVIOUS_KEY` | секрет, необязательный | прежний `MAIL_UNSUBSCRIBE_KEY` после его смены, чтобы ссылки старых писем работали |
   | `IDENTITY_SIGNING_KEY` | секрет | ключ подписи токенов провайдера входа (ADR-0018): `openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -outform DER \| base64 -w0`; свой на каждый стенд, менять — только вместе с выходом всех из системы |
   | `IDENTITY_ENCRYPTION_KEY` | секрет | ключ шифрования кодов авторизации: `openssl rand -base64 32` |
   | `SESSION_PASSWORD` | секрет | ключ cookie сессий сайта, не короче 32 символов: `openssl rand -base64 32` |
   | `MEDIA_STORAGE_URL` | переменная | адрес S3 API хранилища медиа (ADR-0030), например `https://s3.example.org` |
   | `MEDIA_STORAGE_REGION` | переменная | регион S3, например `us-east-1` |
   | `MEDIA_STORAGE_BUCKET` | переменная | бакет медиа; создаёте его вы, приложение бакет на стенде не создаёт |
   | `MEDIA_STORAGE_ACCESS_KEY` | переменная | идентификатор ключа доступа к бакету (чтение, запись и удаление объектов) |
   | `MEDIA_STORAGE_SECRET_KEY` | секрет | секретный ключ доступа к бакету |
   | `IMGPROXY_KEY` | секрет | ключ подписи ссылок на изображения (ADR-0037), hex: `openssl rand -hex 32`; им же подписывает API, смена делает недействительными выданные ссылки |
   | `IMGPROXY_SALT` | секрет | соль подписи ссылок на изображения, hex: `openssl rand -hex 32` |
   | `GRAFANA_ADDRESS` | переменная | домен Grafana стенда, например `grafana.stage.example.org` (ADR-0069) |
   | `GRAFANA_ADMIN_PASSWORD` | секрет | пароль пользователя `admin` в Grafana (длинный случайный); действует с первого запуска, смена — командой из раздела «Телеметрия стенда» |
   | `ANALYTICS_PROVIDER` | переменная, необязательная | `ClickHouse` включает сбор показов и открытий (ADR-0234); без неё сбор выключен |
   | `CLICKHOUSE_PASSWORD` | секрет, нужен с `ANALYTICS_PROVIDER` | пароль пользователя `platform` в ClickHouse (длинный случайный); его получают воркеры и API — API читает базу для статистики поста только запросами GET ([ADR-0251](adr/0251-post-stats.md)) |
   | `CLICKHOUSE_URL` | переменная, необязательная | адрес внешнего ClickHouse (HTTP-интерфейс; база и пользователь `platform`); без неё выкладка запускает ClickHouse на стенде — ему нужно ещё около 1 ГБ памяти |
   | `TELEGRAM_BRIDGE_URL` | секрет, необязательный | брокер моста с Telegram для воркеров (ниже, «Шлюз Telegram»); без него мост выключен |
   | `TELEGRAM_BOT_TOKEN` | секрет, необязательный | токен бота моста; с ним выкладка запускает шлюз на самом стенде. Если шлюз на другом сервере — не задавать |
   | `TELEGRAM_GATEWAY_URL` | секрет, необязательный | брокер моста для шлюза на стенде под своим пользователем; без него — `TELEGRAM_BRIDGE_URL` |
   | `TELEGRAM_AMQPS_PORT` | переменная, необязательная | порт брокера с TLS для шлюза на другом сервере, обычно `5671`; без него порт закрыт. С ним обязательны четыре значения ниже и `TELEGRAM_BRIDGE_URL` |
   | `TELEGRAM_AMQPS_CA` | переменная, необязательная | сертификат центра, который подписывает сертификат шлюза: PEM в base64 одной строкой |
   | `TELEGRAM_AMQPS_CERTIFICATE` | переменная, необязательная | сертификат брокера (с промежуточными, если есть): PEM в base64 одной строкой |
   | `TELEGRAM_AMQPS_KEY` | секрет, необязательный | закрытый ключ брокера без пароля: PEM в base64 одной строкой |
   | `TELEGRAM_GATEWAY_PASSWORD` | секрет, необязательный | пароль пользователя брокера `telegram-gateway`: от 16 латинских букв, цифр, `-`, `_` |
   | `BACKUP_INTERVAL_HOURS` | переменная, необязательная | как часто делать копию базы, в часах; по умолчанию 6 (RPO, [ADR-0267](adr/0267-backups-alerts-and-recovery.md)) |
   | `BACKUP_RETENTION_DAYS` | переменная, необязательная | сколько дней хранить копии на сервере; по умолчанию 14 |
   | `BACKUP_STORAGE_BUCKET` | переменная, необязательная | бакет S3 для копий базы вне сервера; с ним выкладка запускает `backup-offsite`. Создаёте его вы, с правилом жизненного цикла (например, удалять объекты старше 30 дней) |
   | `BACKUP_STORAGE_URL` | переменная, нужна с бакетом | адрес S3 API хранилища копий, например `https://s3.example.org`; лучше другой провайдер или регион, чем у сервера |
   | `BACKUP_STORAGE_REGION` | переменная, необязательная | регион S3 хранилища копий |
   | `BACKUP_STORAGE_ACCESS_KEY` | переменная, нужна с бакетом | идентификатор ключа к бакету копий: только запись и чтение объектов, без удаления |
   | `BACKUP_STORAGE_SECRET_KEY` | секрет, нужен с бакетом | секретный ключ к бакету копий |

   При выкладке руками со своим ClickHouse на стенде добавьте в env-файл `COMPOSE_PROFILES=analytics`.

   Адрес провайдера входа — адрес сайта: выкладка сама пишет `SITE_URL=https://<SITE_ADDRESS>`. Сервер Nuxt
   читает `https://<SITE_ADDRESS>/.well-known/openid-configuration` по публичному адресу, поэтому сервер стенда
   должен открывать собственный домен изнутри.

5. **GitHub → Settings → Variables → Repository**: `DEPLOY_STAGE` = `true` — включает автовыкладку на stage после
   слияния в `main`. До этого задание пропускается.
6. Для `production` — то же окружение `production` со своими значениями и **Required reviewers**.
7. **Бакет для резервных копий** базы (`BACKUP_STORAGE_*` в таблице выше) у другого провайдера или в другом регионе,
   с правилом жизненного цикла. Без него копии лежат на диске того же сервера ([RUNBOOK.md](RUNBOOK.md)). Для бакета
   медиа — включить версионирование. Серверу — ещё около 0,5 ГБ памяти на экспортёры и место под 14 дней копий.
8. Позже: **канал оповещений** для алертов из [RUNBOOK.md](RUNBOOK.md) (Telegram или почта) и **дежурные** — их
   имена и связь в разделе «Дежурство» RUNBOOK.md; канал подключат отдельной задачей, когда вы его выберете. Выбор хранилища телеметрии для production (свой сервер или Grafana Cloud) —
   до открытой беты.
9. По желанию: сделать пакеты GHCR публичными или оставить приватными (выкладка входит в GHCR с `GITHUB_TOKEN`
   своего запуска, ей хватает права `packages: read`).

Хранилище секретов — секреты окружений GitHub Actions, которые выкладка пишет в env-файл (рекомендация
ADR-0007 для первого стенда). Если владелец выберет другое хранилище, меняется только шаг «Write the env file» в
`deploy.yml`.
