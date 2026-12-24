# Эксплуатация: дежурство, оповещения, резервные копии, восстановление

Инструкция дежурному по стенду из `deploy/compose.stage.yaml` (stage, позже production — то же самое в своём
окружении). Решения и цели — [ADR-0267](adr/0267-backups-alerts-and-recovery.md); выкладка, откат и переменные
стенда — [DEPLOY.md](DEPLOY.md); телеметрия — [ADR-0069](adr/0069-stage-telemetry.md).

Во всех командах ниже `dc` — это

```powershell
$env:DOCKER_HOST = 'ssh://deploy@stage.example.org'   # Docker сервера стенда
function dc { docker compose -f deploy/compose.stage.yaml --env-file stage.env @args }
```

`stage.env` — env-файл стенда (как его собрать — DEPLOY.md, «Выкладка»).

Если на стенде открыт порт AMQPS (`TELEGRAM_AMQPS_PORT`), вместо `dc up` запускайте `scripts/deploy.ps1` с работающим тегом, а
один сервис — `dc start` или `dc restart`: `dc up` создал бы брокер заново без порта (очереди при этом сохраняются).

## Дежурство

Заполняет владелец; пока поля пустые, дежурный — владелец.

| Роль | Кто | Связь | Когда |
| --- | --- | --- | --- |
| Дежурный | _имя_ | _Telegram / телефон_ | _неделя по графику_ |
| Запасной дежурный | _имя_ | _Telegram / телефон_ | если дежурный не ответил за 15 минут |
| Владелец (эскалация) | _имя_ | _Telegram / телефон_ | потеря данных, восстановление из копии, простой дольше часа |

- **critical** — сайт не работает или есть риск потерять данные: дежурный берёт алерт в работу за 15 минут в любое
  время, пишет в канал дежурства «взял» и, когда закончил, — что случилось и что сделано.
- **warning** — деградация: разбирается в рабочее время того же дня.
- Восстановление базы из копии на production и любой откат схемы — только с ведома владельца.
- После каждого critical — короткий разбор в задаче GitHub: причина, что сделали, что поменять, чтобы не повторилось.

**Канал оповещений не подключён** (ADR-0258, ADR-0267): алерты видны в Grafana → Alerting → Alert rules (и в
Prometheus). Пока владелец не выбрал канал, дежурный смотрит Grafana сам — хотя бы утром и вечером.

## Оповещения

Правила — inline-конфиг `prometheus-rules` в `deploy/compose.stage.yaml`, тесты — `deploy/prometheus-rules.test.yaml`
(`promtool` в `scripts/deploy-test.ps1`). Каждый алерт ниже ведёт в свой раздел.

| Алерт | Важность | Когда срабатывает | Раздел |
| --- | --- | --- | --- |
| `ApiServerErrors` | warning | больше 5 % ответов API — 5xx пять минут | [API: ошибки 5xx](#api-ошибки-5xx) |
| `ApiDown` | critical | API не отвечает на сбор метрик две минуты | [API не отвечает](#api-не-отвечает) |
| `ApiSlow` | warning | p95 ответов API дольше секунды десять минут | [API медленный](#api-медленный) |
| `WorkersDown` | critical | воркеры не присылают метрики около десяти минут | [Воркеры](#воркеры) |
| `PostgresDown` | critical | база или её экспортёр недоступны минуту | [База недоступна](#база-недоступна) |
| `PostgresConnectionsHigh` | warning | занято больше 80 % соединений десять минут | [Соединения базы](#соединения-базы) |
| `HostDiskSpaceLow` | warning | свободно меньше 15 % диска сервера | [Диск](#диск) |
| `HostDiskSpaceCritical` | critical | свободно меньше 5 % диска сервера | [Диск](#диск) |
| `OutboxBacklog` | warning | событие модуля не уходит из outbox больше десяти минут | [Outbox](#outbox) |
| `RabbitMQDown` | critical | RabbitMQ недоступен две минуты | [Брокер](#брокер) |
| `QueueBacklog` | warning | в очереди больше 1000 сообщений пятнадцать минут | [Брокер](#брокер) |
| `QueueErrors` | warning | в очереди `*_error` есть сообщения | [Брокер](#брокер) |
| `BackupMissing` | critical | сервис копий не отчитывается пятнадцать минут | [Резервные копии](#резервные-копии) |
| `BackupFailed` | warning | последняя копия не удалась | [Резервные копии](#резервные-копии) |
| `BackupTooOld` | critical | свежей копии нет дольше двух интервалов | [Резервные копии](#резервные-копии) |
| `BackupOffsiteBehind` | warning | свежая копия два часа не попадает во внешнее хранилище | [Резервные копии](#резервные-копии) |
| `TelegramGatewayDown` | critical | шлюз Telegram не отвечает ядру больше пяти минут | [Шлюз Telegram](#шлюз-telegram) |
| `TelegramGatewayCannotReachTelegram` | warning | шлюз отвечает, но не достучится до Telegram | [Шлюз Telegram](#шлюз-telegram) |

Первое действие почти всегда одно и то же: `dc ps -a` (что не `running`/`healthy`) и `dc logs --tail 200 <сервис>`;
логи, трассы и дашборды — в Grafana.

### API: ошибки 5xx

Дашборд «API» → какие маршруты отвечают 5xx; Loki: `{service_name="platform-api"} | level="Error"`; трасса ошибки
открывается из строки лога. Если ошибки начались сразу после выкладки — откат на предыдущий тег (DEPLOY.md, «Откат»).

### API не отвечает

`dc ps api`, `dc logs --tail 200 api`. Частые причины: база или Redis недоступны (их алерты рядом), кончилась память
(`docker stats`), неверные значения окружения после выкладки. Перезапуск: `dc up -d api`. Если не помогает — откат.

### API медленный

Дашборды «API» (какие маршруты) и «PostgreSQL (Npgsql)» (время команд, ожидание соединений); медленные трассы — в
Tempo. Медленная база — смотрите [Соединения базы](#соединения-базы) и диск; нагрузка — `docker stats`. Пороги
производительности — [ADR-0262](adr/0262-load-testing.md).

### Воркеры

`dc ps workers`, `dc logs --tail 200 workers`. Без воркеров не уходят письма, события модулей копятся в очередях
(`QueueBacklog`), не работают фоновые задачи. Перезапуск: `dc up -d workers`.

### База недоступна

`dc ps postgres postgres-exporter`, `dc logs --tail 200 postgres`. Если упал только экспортёр — `dc up -d
postgres-exporter`, сайт при этом работает. Если база не стартует: место на диске ([Диск](#диск)), повреждение тома
(в логе `PANIC`, `invalid page`) — тогда [восстановление из копии](#восстановление-базы-из-копии) с ведома владельца.

### Соединения базы

Дашборд «PostgreSQL (Npgsql)»: чей пул растёт. Кто держит соединения:
`dc exec postgres psql -U platform -c "select application_name, state, count(*) from pg_stat_activity group by 1, 2"`.
Зависшие запросы `idle in transaction` — признак ошибки в коде (задача в GitHub); как временная мера — перезапуск
того сервиса, чей пул вырос.

### Диск

`docker system df` и `du -sh /var/lib/docker/volumes/*` на сервере. Что можно чистить: старые образы
(`docker image prune -a` — только не теги, на которые может понадобиться откат), том `backups` (старые копии, если
они уже во внешнем хранилище), телеметрия (Prometheus — не больше 10 ГБ, Loki и Tempo — 14 дней). База остановится,
когда место кончится: при `HostDiskSpaceCritical` сначала освободите место, потом разбирайтесь.

### Outbox

Модули пишут события в свою таблицу `outbox_message` вместе с изменением данных, служба доставки в API и воркерах
отправляет их в RabbitMQ и удаляет ([ADR-0005](adr/0005-messaging-and-cache.md)). Застрявшее событие значит, что
недоступен брокер ([Брокер](#брокер)) или доставка в процессе, который пишет в эту схему, остановилась — смотрите логи
`api` и `workers` с `Outbox`. Метка `schema` алерта — модуль. Отправку выполнит перезапуск процесса; события не
теряются, они в базе.

### Брокер

- `RabbitMQDown`: `dc ps rabbitmq`, `dc logs --tail 200 rabbitmq`, `dc up -d rabbitmq`. События ждут в outbox и уйдут
  сами, когда брокер вернётся. Новый контейнер находит прежние очереди; если в логе `broker-start: cannot tell which node
  owns the data`, см. [DEPLOY.md](DEPLOY.md), «Данные брокера».
- `QueueBacklog`: потребитель очереди (метка `queue`) не успевает или стоит — обычно это воркеры. Число сообщений:
  `dc exec rabbitmq rabbitmqctl list_queues name messages_ready messages_unacknowledged`.
- `QueueErrors`: MassTransit переложил сообщения в `<очередь>_error` после всех повторов. Причина — в логах
  потребителя и в заголовках сообщения (`MT-Fault-Message`). Когда причина исправлена, сообщения возвращают в
  исходную очередь (shovel RabbitMQ из `<очередь>_error` в `<очередь>`) или удаляют, если они больше не нужны.

### Шлюз Telegram

Разбор — [ADR-0258](adr/0258-telegram-gateway-limits-and-watch.md) и DEPLOY.md, «Шлюз Telegram»: контейнер
`telegram-gateway` (или сервер, где он стоит), его брокер, дашборд «Шлюз Telegram»; поле `problem` в ответе шлюза
говорит, почему он не достучится до Telegram (`network`, `unauthorized`, `rate_limited`).

## Резервные копии

Что копируется и как ([ADR-0267](adr/0267-backups-alerts-and-recovery.md)):

| Данные | Копия | Автоматически | RPO |
| --- | --- | --- | --- |
| PostgreSQL (все модули) | `pg_dump` сервиса `backup` каждые `BACKUP_INTERVAL_HOURS` (6 ч) в том `backups`, хранится `BACKUP_RETENTION_DAYS` (14 дней) | да, проверка восстановления — автотест на каждом PR | 6 ч |
| Те же дампы вне сервера | `backup-offsite` копирует их в бакет `BACKUP_STORAGE_BUCKET` каждые 15 минут | да, когда задан бакет | 6 ч 15 мин |
| Медиа (S3) | версионирование и/или репликация бакета у провайдера | нет — настройка бакета владельцем | зависит от провайдера |
| ClickHouse (статистика) | вручную, процедура ниже | нет | потеря допустима |
| Redis | не копируется: кэш, счётчики лимитов, буферы показов и событий аналитики | — | теряются несброшенные буферы |
| RabbitMQ | не копируется: события выдаёт outbox, очереди наполнятся заново | — | теряются сообщения в очередях |
| OpenSearch | не копируется: индекс строится из базы `search-reindex` | — | — |

Проверить, что копии есть: `dc run --rm backup list` (новые сверху) и метрика
`kitabber_backup_last_success_timestamp_seconds` в Grafana. Копия руками (перед рискованной миграцией или откатом
схемы): `dc run --rm backup once`.

Алерты:

- `BackupMissing` — сервис `backup` не запущен (`dc up -d backup`) или не достучится до `otel-collector`.
- `BackupFailed` — причина в `dc logs --tail 100 backup` (база недоступна, нет места, неверный пароль); сервис
  повторит через 15 минут.
- `BackupTooOld` — копий нет уже два интервала: разберите `BackupFailed` и сделайте копию руками.
- `BackupOffsiteBehind` — `dc logs --tail 100 backup-offsite`: ключи, бакет, сеть. Копия руками:
  `dc run --rm backup-offsite once`.

## План восстановления

Порядок для любого сценария: остановить запись в базу → восстановить базу → проверить → вернуть сервисы → написать в
канал дежурства и в задачу, сколько данных потеряно (время копии).

### Восстановление базы из копии

Когда: данные испорчены (ошибочная миграция, удаление), том базы повреждён. Копия в томе `backups` на этом же сервере.

```powershell
dc run --rm backup list                          # выберите копию; latest — самая новая
dc stop api workers backup postgres-exporter     # никто не пишет в базу
dc run --rm backup once                          # копия того, что есть сейчас (если база жива), на случай ошибки
dc run --rm backup restore latest --yes          # или restore platform-20261213T060000Z.dump --yes
dc up -d --wait                                  # вернуть сервисы
```

`restore` удаляет базу `platform`, создаёт её заново и восстанавливает копию одной транзакцией: при ошибке база
остаётся пустой, а не наполовину восстановленной, — повторите с другой копией. Если копия старше текущего релиза,
сначала запустите мигратор: `dc run --rm migrator migrate` (выкладка делает это сама). После восстановления
перестройте поиск: `dc run --rm workers search-reindex`.

Проверка: сайт открывается, последние посты на месте до времени копии, `dc logs --tail 50 api` без ошибок, в Grafana
нет алертов базы.

### Из внешнего хранилища

Когда: тома `backups` нет или в нём нет нужной копии.

```powershell
dc run --rm backup-offsite fetch latest          # или fetch platform-20261213T060000Z.dump
dc run --rm backup restore latest --yes
```

`backup-offsite` запускается только с профилем: если его нет в `COMPOSE_PROFILES` env-файла, добавьте
`--profile backup-offsite` после `dc`.

### Сервер потерян полностью

RTO — 1 час (ADR-0267).

1. Новый сервер по DEPLOY.md, «Что нужно от владельца»; поменять `DEPLOY_HOST`, `DEPLOY_KNOWN_HOSTS` и записи DNS.
2. Выложить тот же тег, что работал (Actions → deploy). Мигратор создаст пустые схемы — это нормально.
3. `dc stop api workers backup postgres-exporter`, затем [из внешнего хранилища](#из-внешнего-хранилища).
4. `dc up -d --wait`, `dc run --rm workers search-reindex`.
5. Медиа живут в S3 и сервера не касаются. Grafana, Prometheus, Loki и Tempo начнут с нуля — история метрик и логов
   потеряна, это допустимо. Пароль Grafana — из секретов окружения.

### Медиа (S3)

Автоматически не копируется: бакет медиа (`MEDIA_STORAGE_BUCKET`) — у провайдера, и защищают его его средства.
Владелец включает **версионирование** бакета (удалённый или перезаписанный объект восстанавливается из прошлой
версии) и по возможности **репликацию** в бакет другого региона. Ручная копия в другой бакет:

```powershell
docker run --rm -e RCLONE_CONFIG_SRC_TYPE=s3 -e RCLONE_CONFIG_SRC_PROVIDER=Other -e RCLONE_CONFIG_SRC_ENDPOINT=<MEDIA_STORAGE_URL> `
  -e RCLONE_CONFIG_SRC_ACCESS_KEY_ID=<ключ> -e RCLONE_CONFIG_SRC_SECRET_ACCESS_KEY=<секрет> `
  -e RCLONE_CONFIG_DST_TYPE=s3 -e RCLONE_CONFIG_DST_PROVIDER=Other -e RCLONE_CONFIG_DST_ENDPOINT=<адрес второго хранилища> `
  -e RCLONE_CONFIG_DST_ACCESS_KEY_ID=<ключ> -e RCLONE_CONFIG_DST_SECRET_ACCESS_KEY=<секрет> `
  rclone/rclone copy src:<бакет медиа> dst:<бакет копии>
```

Восстановление — та же команда в обратную сторону. Пути объектов хранит база, поэтому медиа и база
восстанавливаются независимо; объект без записи в базе не виден, запись без объекта показывает заглушку.

### ClickHouse

Статистика показов и открытий ([ADR-0234](adr/0234-view-events-in-clickhouse.md)) — не первичные данные: её потеря не ломает
сайт. Копия руками на сервере (путь для копий нужно один раз разрешить в конфигурации ClickHouse,
`<backups><allowed_path>/var/lib/clickhouse/backup/</allowed_path></backups>`):

```powershell
dc exec clickhouse clickhouse-client --password <CLICKHOUSE_PASSWORD> -q "BACKUP DATABASE platform TO File('/var/lib/clickhouse/backup/platform-2026-12-13')"
dc exec clickhouse clickhouse-client --password <CLICKHOUSE_PASSWORD> -q "RESTORE DATABASE platform FROM File('/var/lib/clickhouse/backup/platform-2026-12-13')"
```

Если стенд берёт внешний ClickHouse (`CLICKHOUSE_URL`), копии делает его провайдер.

## Проверка

- Восстановление копии: `scripts/backup-test.ps1` (шаг `backup restore` в `scripts/verify.ps1`, в CI обязателен)
  запускает скрипты сервисов `backup` и `backup-offsite` в образах стенда: засеянная база → копия → восстановление в
  свежий сервер → совпадают строки и хэши всех таблиц и последовательности; копия в MinIO и восстановление из неё;
  неудачная копия; срок хранения; запрос outbox у `postgres-exporter`.
- Алерты: `promtool test rules` в `scripts/deploy-test.ps1`; он же проверяет, что у каждого алерта есть тест и раздел
  здесь. Смоук выкладки (`scripts/deploy-test.ps1 -Smoke`) проверяет, что на живом стенде в Prometheus приходят
  метрики копий, базы, диска, брокера и воркеров.
- Раз в квартал дежурный восстанавливает настоящую копию production в отдельный сервер по разделу
  [из внешнего хранилища](#из-внешнего-хранилища) и записывает в задачу, сколько это заняло (проверка RTO).
