# Настройки и секреты

Все настройки серверной части — в одном месте. Правила — [ADR-0007](adr/0007-configuration-and-secrets.md).
Тест `SettingsCatalogTests` проверяет, что каждая объявленная в коде настройка описана здесь (ключом и именем
переменной окружения); новая настройка без строки в этом документе роняет `scripts/verify.ps1`.

## Как задаются настройки

Ключ настройки — путь через двоеточие (`ConnectionStrings:Redis`). Переменная окружения — тот же путь через
двойное подчёркивание (`ConnectionStrings__Redis`). Источники, от слабого к сильному (следующий перекрывает
предыдущий):

1. `appsettings.json` хоста — общее для всех окружений, без секретов;
2. `appsettings.{Окружение}.json` — слой окружения;
3. user secrets (`dotnet user-secrets`) — только в Development;
4. переменные окружения;
5. аргументы командной строки (`--Ключ значение` или `--Ключ=значение`);
6. файлы секретов из каталога `Secrets:Directory`: один файл на настройку, имя файла — имя переменной
   окружения, содержимое — значение (так монтируют секреты Docker и Kubernetes).

Хост проверяет настройки до запуска. Если обязательной настройки нет, значение не из списка допустимых или
окружение неизвестно, хост не стартует и печатает все проблемы сразу, называя ключ и переменную окружения.
Значения секретов в сообщениях не выводятся.

## Окружения

Окружение задаёт `ASPNETCORE_ENVIRONMENT` для API и `DOTNET_ENVIRONMENT` для воркеров и мигратора (или аргумент
`--environment`). Без него .NET выбирает `Production`. Другие имена хост отвергает.

| Окружение | Где | Секреты в `appsettings.{Окружение}.json` |
| --- | --- | --- |
| `Development` | машина разработчика с `compose.yaml` (`launchSettings.json` ставит его сам) | можно: только локальные пароли из `.env.example` |
| `Test` | автотесты: фейки, транспорт и кэш в памяти | можно: только тестовые значения |
| `Staging` | стенд stage (E01-03) | нельзя: хост не стартует, если секрет пришёл из файла настроек |
| `Production` | боевой стенд | нельзя, так же |

## Где берутся секреты на стендах

Секрет — пароль, ключ или строка подключения с паролем (в таблицах ниже — «да» в колонке «Секрет»). В git
секретов нет: `appsettings.json`, `appsettings.Staging.json` и `appsettings.Production.json` их не содержат (это
проверяет тест), а сканер gitleaks в `scripts/verify.ps1` ищет утёкшие ключи во всех файлах репозитория.

На стенде секреты приходят переменными окружения или файлами в каталоге `Secrets:Directory`. Код не зависит от
того, кто их туда кладёт. Выкладка E01-03 пишет их в env-файл стенда из секретов окружения GitHub Actions (список
и как подключить — [DEPLOY.md](DEPLOY.md#что-нужно-от-владельца)); другие варианты хранилища — в ADR-0007.

## Хост (все процессы)

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `Secrets:Directory` | `Secrets__Directory` | нет | нет | — | каталог файлов секретов; каталог, которого нет, — ошибка настройки |

## Наблюдаемость (API и воркеры)

Логи, метрики и трассировка — [ADR-0015](adr/0015-observability.md). Переменные `OTEL_*` — стандартные переменные
OpenTelemetry: SDK читает и остальные (`OTEL_EXPORTER_OTLP_PROTOCOL`, `OTEL_RESOURCE_ATTRIBUTES` и другие).
На stage compose-файл задаёт `OTEL_EXPORTER_OTLP_ENDPOINT=http://otel-collector:4317`,
`OTEL_RESOURCE_ATTRIBUTES=deployment.environment.name=stage` и журнал запросов API
(`Logging__LogLevel__Microsoft.AspNetCore.Hosting.Diagnostics=Information`); хранилища и Grafana стенда —
[ADR-0069](adr/0069-stage-telemetry.md) и `docs/DEPLOY.md` (`GRAFANA_ADDRESS`, секрет `GRAFANA_ADMIN_PASSWORD`).

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | `OTEL_EXPORTER_OTLP_ENDPOINT` | нет | нет | — | коллектор OpenTelemetry (OTLP/gRPC), например `http://otel-collector:4317`: туда уходят трассы, метрики и логи; без адреса из процесса ничего не отправляется |
| `OTEL_EXPORTER_OTLP_HEADERS` | `OTEL_EXPORTER_OTLP_HEADERS` | да | нет | — | заголовки для коллектора: `key=value,key2=value2`, например ключ облачного хранилища трасс |
| `Logging:Console:FormatterName` | `Logging__Console__FormatterName` | нет | нет | `json` (`simple` в Development) | формат логов в консоли: `json` — один JSON-объект на строку с `TraceId` и `SpanId` в `Scopes`; `simple` — для разработчика |

## API (`backend/src/Api`)

Плюс настройки наблюдаемости (выше). Модули добавляют настройки в `ApiSettings` вместе с регистрацией и описывают
здесь.

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `Cache:Provider` | `Cache__Provider` | нет | нет | `Redis` | хранилище кэша, счётчиков лимитов частоты, билетов хаба и backplane реального времени (ADR-0019): `Redis` или `InMemory` (для тестов; не делится между экземплярами) |
| `ConnectionStrings:Redis` | `ConnectionStrings__Redis` | да | при кэше `Redis` | — | Redis в формате StackExchange.Redis: `host:port,password=...` |
| `Messaging:Transport` | `Messaging__Transport` | нет | нет | `RabbitMq` | транспорт шины: `RabbitMq` или `InMemory` (для тестов); API отправляет через шину письма из outbox модуля Identity (ADR-0020) |
| `ConnectionStrings:RabbitMq` | `ConnectionStrings__RabbitMq` | да | при транспорте `RabbitMq` | — | брокер: `amqp://user:password@host:port/vhost` |
| `RateLimiting:Enabled` | `RateLimiting__Enabled` | нет | нет | `true` | лимиты частоты запросов к API (ADR-0016); `false` выключает их |
| `RateLimiting:Policies:Default:PermitLimit` | `RateLimiting__Policies__Default__PermitLimit` | нет | нет | `300` | политика `Default` — все запросы под `/api`: сколько запросов разрешено за окно |
| `RateLimiting:Policies:Default:WindowSeconds` | `RateLimiting__Policies__Default__WindowSeconds` | нет | нет | `60` | длина окна политики `Default` в секундах |
| `RateLimiting:Policies:Default:Partition` | `RateLimiting__Policies__Default__Partition` | нет | нет | `Account` | кого считает один счётчик `Default`: `Account` (аккаунт; анонима — по IP) или `Ip` |
| `RateLimiting:Policies:Writes:PermitLimit` | `RateLimiting__Policies__Writes__PermitLimit` | нет | нет | `60` | политика `Writes` — все `POST`, `PUT`, `PATCH`, `DELETE` под `/api`: сколько запросов за окно |
| `RateLimiting:Policies:Writes:WindowSeconds` | `RateLimiting__Policies__Writes__WindowSeconds` | нет | нет | `60` | длина окна политики `Writes` в секундах |
| `RateLimiting:Policies:Writes:Partition` | `RateLimiting__Policies__Writes__Partition` | нет | нет | `Account` | кого считает один счётчик `Writes`: `Account` или `Ip` |
| `RateLimiting:Policies:identity.email-codes:PermitLimit` | `RateLimiting__Policies__identity.email-codes__PermitLimit` | нет | нет | `5` | политика `identity.email-codes` — письма с кодом подтверждения почты (`PUT /api/v1/account/email`, ADR-0020): сколько за окно |
| `RateLimiting:Policies:identity.email-codes:WindowSeconds` | `RateLimiting__Policies__identity.email-codes__WindowSeconds` | нет | нет | `3600` | длина окна политики `identity.email-codes` в секундах |
| `RateLimiting:Policies:identity.email-codes:Partition` | `RateLimiting__Policies__identity.email-codes__Partition` | нет | нет | `Account` | кого считает один счётчик `identity.email-codes`: `Account` или `Ip` |
| `RateLimiting:Policies:identity.registrations:PermitLimit` | `RateLimiting__Policies__identity.registrations__PermitLimit` | нет | нет | `10` | политика `identity.registrations` — регистрации и повторные коды (`POST /api/v1/registration`, `POST /api/v1/registration/{id}/code`, E03-01): сколько за окно |
| `RateLimiting:Policies:identity.registrations:WindowSeconds` | `RateLimiting__Policies__identity.registrations__WindowSeconds` | нет | нет | `3600` | длина окна политики `identity.registrations` в секундах |
| `RateLimiting:Policies:identity.registrations:Partition` | `RateLimiting__Policies__identity.registrations__Partition` | нет | нет | `Ip` | кого считает один счётчик `identity.registrations`: `Account` или `Ip` |
| `RateLimiting:Policies:identity.sign-in:PermitLimit` | `RateLimiting__Policies__identity.sign-in__PermitLimit` | нет | нет | `30` | политика `identity.sign-in` — попытки входа по паролю и ввод кода входа (`POST /api/v1/sign-in/password`, `POST /api/v1/sign-in/code/{id}/confirmation`, E03-02): сколько за окно |
| `RateLimiting:Policies:identity.sign-in:WindowSeconds` | `RateLimiting__Policies__identity.sign-in__WindowSeconds` | нет | нет | `900` | длина окна политики `identity.sign-in` в секундах |
| `RateLimiting:Policies:identity.sign-in:Partition` | `RateLimiting__Policies__identity.sign-in__Partition` | нет | нет | `Ip` | кого считает один счётчик `identity.sign-in`: `Account` или `Ip` |
| `RateLimiting:Policies:identity.sign-in.address:PermitLimit` | `RateLimiting__Policies__identity.sign-in.address__PermitLimit` | нет | нет | `10` | политика `identity.sign-in.address` — попытки входа по паролю на один адрес почты из любых сетей (E03-02): сколько за окно |
| `RateLimiting:Policies:identity.sign-in.address:WindowSeconds` | `RateLimiting__Policies__identity.sign-in.address__WindowSeconds` | нет | нет | `900` | длина окна политики `identity.sign-in.address` в секундах |
| `RateLimiting:Policies:identity.sign-in.address:Partition` | `RateLimiting__Policies__identity.sign-in.address__Partition` | нет | нет | `Ip` | не действует: счётчик этой политики — адрес почты (хеш), его выбирает эндпоинт |
| `RateLimiting:Policies:identity.sign-in.failures:PermitLimit` | `RateLimiting__Policies__identity.sign-in.failures__PermitLimit` | нет | нет | `10` | политика `identity.sign-in.failures` — неудачные входы по паролю и вводы кода с одного адреса сети, после которых каждая попытка с него требует капчу (E03-12): сколько за окно |
| `RateLimiting:Policies:identity.sign-in.failures:WindowSeconds` | `RateLimiting__Policies__identity.sign-in.failures__WindowSeconds` | нет | нет | `900` | длина окна политики `identity.sign-in.failures` в секундах |
| `RateLimiting:Policies:identity.sign-in.failures:Partition` | `RateLimiting__Policies__identity.sign-in.failures__Partition` | нет | нет | `Ip` | не действует: счётчик этой политики — адрес сети, его выбирает эндпоинт |
| `RateLimiting:Policies:identity.sign-in.failures.address:PermitLimit` | `RateLimiting__Policies__identity.sign-in.failures.address__PermitLimit` | нет | нет | `5` | политика `identity.sign-in.failures.address` — неудачные входы по паролю на один адрес почты из любых сетей, после которых каждая попытка требует капчу (E03-12): сколько за окно |
| `RateLimiting:Policies:identity.sign-in.failures.address:WindowSeconds` | `RateLimiting__Policies__identity.sign-in.failures.address__WindowSeconds` | нет | нет | `900` | длина окна политики `identity.sign-in.failures.address` в секундах |
| `RateLimiting:Policies:identity.sign-in.failures.address:Partition` | `RateLimiting__Policies__identity.sign-in.failures.address__Partition` | нет | нет | `Ip` | не действует: счётчик этой политики — адрес почты (хеш), его выбирает эндпоинт |
| `RateLimiting:Policies:identity.sign-in-codes:PermitLimit` | `RateLimiting__Policies__identity.sign-in-codes__PermitLimit` | нет | нет | `10` | политика `identity.sign-in-codes` — запросы кода входа (`POST /api/v1/sign-in/code`, E03-02): сколько за окно |
| `RateLimiting:Policies:identity.sign-in-codes:WindowSeconds` | `RateLimiting__Policies__identity.sign-in-codes__WindowSeconds` | нет | нет | `3600` | длина окна политики `identity.sign-in-codes` в секундах |
| `RateLimiting:Policies:identity.sign-in-codes:Partition` | `RateLimiting__Policies__identity.sign-in-codes__Partition` | нет | нет | `Ip` | кого считает один счётчик `identity.sign-in-codes`: `Account` или `Ip` |
| `RateLimiting:Policies:identity.sign-in-codes.address:PermitLimit` | `RateLimiting__Policies__identity.sign-in-codes.address__PermitLimit` | нет | нет | `5` | политика `identity.sign-in-codes.address` — письма с кодом входа на один адрес почты, сверх таймера повторной отправки (E03-02): сколько за окно |
| `RateLimiting:Policies:identity.sign-in-codes.address:WindowSeconds` | `RateLimiting__Policies__identity.sign-in-codes.address__WindowSeconds` | нет | нет | `3600` | длина окна политики `identity.sign-in-codes.address` в секундах |
| `RateLimiting:Policies:identity.sign-in-codes.address:Partition` | `RateLimiting__Policies__identity.sign-in-codes.address__Partition` | нет | нет | `Ip` | не действует: счётчик этой политики — адрес почты (хеш), его выбирает эндпоинт |
| `RateLimiting:Policies:identity.sign-in.external:PermitLimit` | `RateLimiting__Policies__identity.sign-in.external__PermitLimit` | нет | нет | `30` | политика `identity.sign-in.external` — начала и возвраты входа через внешнего провайдера (#91, [ADR-0115](adr/0115-external-sign-in.md)) с одного адреса сети: сколько за окно |
| `RateLimiting:Policies:identity.sign-in.external:WindowSeconds` | `RateLimiting__Policies__identity.sign-in.external__WindowSeconds` | нет | нет | `900` | длина окна политики `identity.sign-in.external` в секундах |
| `RateLimiting:Policies:identity.sign-in.external:Partition` | `RateLimiting__Policies__identity.sign-in.external__Partition` | нет | нет | `Ip` | кого считает один счётчик `identity.sign-in.external`: `Ip` — адрес сети |
| `RateLimiting:Policies:media.link-preview:PermitLimit` | `RateLimiting__Policies__media.link-preview__PermitLimit` | нет | нет | `30` | политика `media.link-preview` — превью ссылок `GET /api/v1/link-preview` (E06-10, [ADR-0138](adr/0138-link-previews.md)): сколько ссылок за окно читает один аккаунт |
| `RateLimiting:Policies:media.link-preview:WindowSeconds` | `RateLimiting__Policies__media.link-preview__WindowSeconds` | нет | нет | `60` | длина окна политики `media.link-preview` в секундах |
| `RateLimiting:Policies:media.link-preview:Partition` | `RateLimiting__Policies__media.link-preview__Partition` | нет | нет | `Account` | кого считает один счётчик `media.link-preview`: `Account` — аккаунт |
| `RateLimiting:Policies:media.from-url:PermitLimit` | `RateLimiting__Policies__media.from-url__PermitLimit` | нет | нет | `10` | политика `media.from-url` — загрузка картинки по ссылке `POST /api/v1/media/from-url` (E06-09, [ADR-0143](adr/0143-upload-by-url.md)): сколько картинок за окно скачивает один аккаунт |
| `RateLimiting:Policies:media.from-url:WindowSeconds` | `RateLimiting__Policies__media.from-url__WindowSeconds` | нет | нет | `60` | длина окна политики `media.from-url` в секундах |
| `RateLimiting:Policies:media.from-url:Partition` | `RateLimiting__Policies__media.from-url__Partition` | нет | нет | `Account` | кого считает один счётчик `media.from-url`: `Account` — аккаунт |
| `RateLimiting:Policies:media.gif-search:PermitLimit` | `RateLimiting__Policies__media.gif-search__PermitLimit` | нет | нет | `30` | политика `media.gif-search` — поиск GIF `GET /api/v1/gifs/search` (E06-11, [ADR-0162](adr/0162-gif-search.md)): сколько поисков за окно делает один аккаунт |
| `RateLimiting:Policies:media.gif-search:WindowSeconds` | `RateLimiting__Policies__media.gif-search__WindowSeconds` | нет | нет | `60` | длина окна политики `media.gif-search` в секундах |
| `RateLimiting:Policies:media.gif-search:Partition` | `RateLimiting__Policies__media.gif-search__Partition` | нет | нет | `Account` | кого считает один счётчик `media.gif-search`: `Account` — аккаунт |
| `RateLimiting:Policies:media.gif-preview:PermitLimit` | `RateLimiting__Policies__media.gif-preview__PermitLimit` | нет | нет | `300` | политика `media.gif-preview` — превью GIF `GET /api/v1/gifs/preview` (E06-11): сколько превью за окно получает один адрес |
| `RateLimiting:Policies:media.gif-preview:WindowSeconds` | `RateLimiting__Policies__media.gif-preview__WindowSeconds` | нет | нет | `60` | длина окна политики `media.gif-preview` в секундах |
| `RateLimiting:Policies:media.gif-preview:Partition` | `RateLimiting__Policies__media.gif-preview__Partition` | нет | нет | `Ip` | кого считает один счётчик `media.gif-preview`: `Ip` — адрес клиента (браузер просит превью без токена) |
| `RateLimiting:Policies:polls.votes:PermitLimit` | `RateLimiting__Policies__polls.votes__PermitLimit` | нет | нет | `20` | политика `polls.votes` — голоса и их отмена `PUT`/`DELETE /api/v1/polls/{id}/vote` (E05-16, [ADR-0146](adr/0146-poll-block.md)): сколько за окно подаёт один аккаунт |
| `RateLimiting:Policies:polls.votes:WindowSeconds` | `RateLimiting__Policies__polls.votes__WindowSeconds` | нет | нет | `60` | длина окна политики `polls.votes` в секундах |
| `RateLimiting:Policies:polls.votes:Partition` | `RateLimiting__Policies__polls.votes__Partition` | нет | нет | `Account` | кого считает один счётчик `polls.votes`: `Account` — аккаунт |
| `RateLimiting:Policies:posts.tag-suggestions:PermitLimit` | `RateLimiting__Policies__posts.tag-suggestions__PermitLimit` | нет | нет | `60` | политика `posts.tag-suggestions` — подсказка тегов в редакторе `GET /api/v1/tags/suggestions` (E05-21, [ADR-0148](adr/0148-mentions-and-hashtag-suggestions.md)): сколько префиксов за окно спрашивает один аккаунт |
| `RateLimiting:Policies:posts.tag-suggestions:WindowSeconds` | `RateLimiting__Policies__posts.tag-suggestions__WindowSeconds` | нет | нет | `60` | длина окна политики `posts.tag-suggestions` в секундах |
| `RateLimiting:Policies:posts.tag-suggestions:Partition` | `RateLimiting__Policies__posts.tag-suggestions__Partition` | нет | нет | `Account` | кого считает один счётчик `posts.tag-suggestions`: `Account` — аккаунт |
| `RateLimiting:Policies:posts.co-author-invitations:PermitLimit` | `RateLimiting__Policies__posts.co-author-invitations__PermitLimit` | нет | нет | `20` | политика `posts.co-author-invitations` — приглашения в соавторы `PUT /api/v1/posts/{id}/co-author` (E07-13, [ADR-0232](adr/0232-post-co-author.md)): сколько приглашений за окно отправляет один аккаунт |
| `RateLimiting:Policies:posts.co-author-invitations:WindowSeconds` | `RateLimiting__Policies__posts.co-author-invitations__WindowSeconds` | нет | нет | `86400` | длина окна политики `posts.co-author-invitations` в секундах |
| `RateLimiting:Policies:posts.co-author-invitations:Partition` | `RateLimiting__Policies__posts.co-author-invitations__Partition` | нет | нет | `Account` | кого считает один счётчик `posts.co-author-invitations`: `Account` — аккаунт |
| `RateLimiting:Policies:comments.participants:PermitLimit` | `RateLimiting__Policies__comments.participants__PermitLimit` | нет | нет | `60` | политика `comments.participants` — подсказка упоминаний в форме комментария `GET /api/v1/posts/{id}/participants` (E09-11, [ADR-0165](adr/0165-comment-mentions.md)): сколько запросов за окно делает один аккаунт |
| `RateLimiting:Policies:comments.participants:WindowSeconds` | `RateLimiting__Policies__comments.participants__WindowSeconds` | нет | нет | `60` | длина окна политики `comments.participants` в секундах |
| `RateLimiting:Policies:comments.participants:Partition` | `RateLimiting__Policies__comments.participants__Partition` | нет | нет | `Account` | кого считает один счётчик `comments.participants`: `Account` — аккаунт |
| `RateLimiting:Policies:blogs.nickname-check:PermitLimit` | `RateLimiting__Policies__blogs.nickname-check__PermitLimit` | нет | нет | `30` | политика `blogs.nickname-check` — проверка никнейма по мере ввода `GET /api/v1/profiles/me/nickname/check` (#415, [ADR-0090](adr/0090-nickname-change-and-old-address.md)): сколько запросов за окно делает один аккаунт |
| `RateLimiting:Policies:blogs.nickname-check:WindowSeconds` | `RateLimiting__Policies__blogs.nickname-check__WindowSeconds` | нет | нет | `60` | длина окна политики `blogs.nickname-check` в секундах |
| `RateLimiting:Policies:blogs.nickname-check:Partition` | `RateLimiting__Policies__blogs.nickname-check__Partition` | нет | нет | `Account` | кого считает один счётчик `blogs.nickname-check`: `Account` — аккаунт |
| `Http:TrustedProxies` | `Http__TrustedProxies` | нет | нет | — | сети обратных прокси, чьему `X-Forwarded-For` верим, через запятую в CIDR: `10.0.0.0/8,172.16.0.0/12`; без настройки доверяем только прокси на той же машине (loopback) |

Политику модуля задают в коде (`AddRateLimitPolicy`), её ключи — `RateLimiting:Policies:<имя>:...` — модуль
добавляет в `ApiSettings` и в эту таблицу. Политика в настройках, которой нет в коде, или неверное значение
останавливают старт.

Служебные адреса (вне `/api/v1` и вне OpenAPI): `/health/live` — процесс отвечает, ничего не проверяет;
`/health/ready` — проверки с тегом `ready` (база модулей, кэш, шина), 503 при сбое; `/metrics` — метрики в
текстовом формате Prometheus. Прокси стенда отдаёт наружу `/health/*`, но не `/metrics`.

### Вход: модуль Identity в API

Identity — провайдер OpenID Connect ([ADR-0002](adr/0002-identity.md), [ADR-0018](adr/0018-openid-connect-provider.md)).
Адреса провайдера: `/.well-known/openid-configuration`, `/.well-known/jwks`, `/connect/authorize`, `/connect/token`
(вне `/api/v1` и вне OpenAPI). API принимает токены доступа провайдера из `Auth:Authority` — по умолчанию своего.

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `ConnectionStrings:Platform` | `ConnectionStrings__Platform` | да | да | — | PostgreSQL платформы, как у мигратора: аккаунты, клиенты, коды и токены в схеме `identity`, блоги в схеме `blogs`, посты в схеме `posts` |
| `Identity:Issuer` | `Identity__Issuer` | нет | нет | адрес запроса | публичный адрес провайдера, `iss` всех токенов, например `https://example.org/`; на стенде — адрес сайта |
| `Identity:SigningKey` | `Identity__SigningKey` | да | вне Development и Test | ключ создаётся при старте | закрытый ключ RSA (от 2048 бит), которым подписываются токены: PEM или base64 от DER (PKCS#8 или PKCS#1) |
| `Identity:EncryptionKey` | `Identity__EncryptionKey` | да | вне Development и Test | ключ создаётся при старте | base64 от 32 случайных байт (AES-256): шифрует коды авторизации |
| `Identity:SignInPath` | `Identity__SignInPath` | нет | нет | `/login` | окно входа, куда провайдер отправляет человека без сессии; после входа он возвращается к `/connect/authorize` |
| `Identity:Clients:Web:RedirectUris` | `Identity__Clients__Web__RedirectUris` | нет | нет | — | адреса возврата сайта (Nuxt) через запятую, точное совпадение: `https://example.org/auth/callback`; без них клиент `web` не регистрируется |
| `Identity:Clients:Admin:RedirectUris` | `Identity__Clients__Admin__RedirectUris` | нет | нет | — | адреса возврата админ-панели через запятую; без них клиент `admin` не регистрируется |
| `Identity:SyncClients` | `Identity__SyncClients` | нет | нет | `true` | `false` — API не записывает клиентов в базу при старте (сборка OpenAPI и тесты без базы) |
| `Auth:Authority` | `Auth__Authority` | нет | нет | — (свой провайдер) | чьи токены доступа принимает API; внешний адрес (`https://accounts.example.org/`) переключает API на другой провайдер OpenID Connect — ключи берутся из его `/.well-known/openid-configuration` |
| `Auth:Audience` | `Auth__Audience` | нет | нет | `platform-api` | аудитория (`aud`), которую должен нести токен доступа |
| `Identity:Captcha:Provider` | `Identity__Captcha__Provider` | нет | нет | `ProofOfWork` | капча после серии неудачных входов (E03-12, [ADR-0038](adr/0038-sign-in-captcha.md)): `ProofOfWork` — своя проверка вычислением, ключ выводится из `Identity:EncryptionKey`; `Fake` — фейк для тестов, принимает `fake-captcha-solved`, вне Development и Test старт останавливается |
| `Identity:External:Fake` | `Identity__External__Fake` | нет | нет | `false` | `true` — все четыре внешних провайдера входа (Яндекс, VK, Google, Telegram) заменяет фейк: его страница входа внутри API спрашивает субъект и почту и входит под ними (#91, [ADR-0115](adr/0115-external-sign-in.md)); включён в `appsettings.Development.json`, вне Development и Test старт останавливается |
| `Identity:External:Yandex:ClientId` | `Identity__External__Yandex__ClientId` | нет | нет | — | ClientID приложения Яндекс ID; вместе с секретом включает вход через Яндекс, без них кнопки нет. Redirect URI в кабинете Яндекса — `{Identity:Issuer}api/v1/sign-in/external/yandex/callback`, доступ «Доступ к адресу электронной почты» |
| `Identity:External:Yandex:ClientSecret` | `Identity__External__Yandex__ClientSecret` | да | вместе с ClientId | — | Client secret приложения Яндекс ID |
| `Identity:External:Vk:ClientId` | `Identity__External__Vk__ClientId` | нет | нет | — | ID приложения VK ID (веб, публичный клиент с PKCE, секрет не нужен); включает вход через VK. Доверенный redirect URL — `{Identity:Issuer}api/v1/sign-in/external/vk/callback`, доступ к почте |
| `Identity:External:Google:ClientId` | `Identity__External__Google__ClientId` | нет | нет | — | OAuth Client ID (тип «Web application») проекта Google Cloud; вместе с секретом включает вход через Google. Authorized redirect URI — `{Identity:Issuer}api/v1/sign-in/external/google/callback` |
| `Identity:External:Google:ClientSecret` | `Identity__External__Google__ClientSecret` | да | вместе с ClientId | — | OAuth Client secret проекта Google Cloud |
| `Identity:External:Telegram:BotToken` | `Identity__External__Telegram__BotToken` | да | нет | — | токен бота (`123456:ABC…`), через которого идёт Telegram Login; включает вход через Telegram. У @BotFather боту задаётся домен сайта (`/setdomain`); Telegram возвращает на страницу сайта `/auth/telegram` |

Ключи провайдера. В Development и Test их нет в репозитории: при старте создаются новые, и токены живут до
перезапуска. На стенде без обоих ключей API не стартует: созданные ключи различались бы между экземплярами и
менялись бы при каждом перезапуске. Как получить:

```bash
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -outform DER | base64 -w0   # Identity__SigningKey
openssl rand -base64 32                                                                    # Identity__EncryptionKey
```

Смена ключа подписи выводит из строя выданные токены доступа (живут 15 минут); ротация без перерыва — отдельная
задача.

### Медиа: модуль Media в API

Загрузка файлов и хранилище оригиналов — [ADR-0030](adr/0030-media-upload-and-object-storage.md). Хранилище —
любое S3-совместимое; локально — MinIO из `compose.yaml` (значения — в `appsettings.Development.json`).

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `Media:Storage:Provider` | `Media__Storage__Provider` | нет | нет | `S3` | хранилище медиа: `S3` или `InMemory` (фейк для тестов; файлы живут до перезапуска) |
| `Media:Storage:ServiceUrl` | `Media__Storage__ServiceUrl` | нет | при `S3` | — | адрес S3 API, например `http://127.0.0.1:9000` для MinIO |
| `Media:Storage:Region` | `Media__Storage__Region` | нет | нет | `us-east-1` | регион подписи запросов; MinIO принимает любой |
| `Media:Storage:Bucket` | `Media__Storage__Bucket` | нет | при `S3` | — | бакет медиа |
| `Media:Storage:AccessKey` | `Media__Storage__AccessKey` | нет | при `S3` | — | идентификатор ключа доступа S3 |
| `Media:Storage:SecretKey` | `Media__Storage__SecretKey` | да | при `S3` | — | секретный ключ доступа S3 |
| `Media:Storage:CreateBucket` | `Media__Storage__CreateBucket` | нет | нет | `false` | создать бакет, если его нет: `true` для MinIO на машине разработчика; на стенде бакет создаёт владелец |
| `Media:MaxBytes:Image` | `Media__MaxBytes__Image` | нет | нет | `20971520` (20 МБ) | предел размера изображения в байтах |
| `Media:MaxBytes:Video` | `Media__MaxBytes__Video` | нет | нет | `524288000` (500 МБ) | предел размера видео в байтах |
| `Media:MaxBytes:Audio` | `Media__MaxBytes__Audio` | нет | нет | `104857600` (100 МБ) | предел размера аудио в байтах; блок «Аудио» ([ADR-0158](adr/0158-audio-and-file-blocks.md)), BFF сайта `bff/attachment` пропускает до 100 МБ |
| `Media:MaxBytes:File` | `Media__MaxBytes__File` | нет | нет | `52428800` (50 МБ) | предел размера прикреплённого файла (PDF, TXT, DOCX, XLSX, PPTX, ODT, ODS, ODP, EPUB, ZIP, 7Z) в байтах; блок «Файл» ([ADR-0158](adr/0158-audio-and-file-blocks.md)) |
| `Media:Images:BaseUrl` | `Media__Images__BaseUrl` | нет | да | — | публичный адрес imgproxy или CDN перед ним, с префиксом пути imgproxy (`IMGPROXY_PATH_PREFIX`): локально `http://localhost:8081`, на стенде `${SITE_URL}/img` |
| `Media:Images:Key` | `Media__Images__Key` | да | да | — | ключ подписи ссылок imgproxy в hex — то же значение, что `IMGPROXY_KEY` |
| `Media:Images:Salt` | `Media__Images__Salt` | да | да | — | соль подписи ссылок imgproxy в hex — то же значение, что `IMGPROXY_SALT` |

Предел — целое положительное число байт; иное значение останавливает API при старте. Самый большой из пределов
задаёт и предел тела запроса `POST /api/v1/media`.

Изображения отдаёт imgproxy по подписанным ссылкам, которые строит API ([ADR-0037](adr/0037-image-delivery-imgproxy.md)).
Адрес не `http(s)` или ключ и соль не в hex останавливают API при старте. Ключ и соль API и imgproxy должны
совпадать: иначе imgproxy отвечает `403` на каждую ссылку. Смена ключа делает недействительными все выданные
ссылки (страницы получат новые при следующей загрузке, но закэшированные CDN ответы останутся до срока).

### Поиск GIF: модуль Media в API

Поиск GIF и избранные GIF (E06-11, [ADR-0162](adr/0162-gif-search.md)). Поставщик — Tenor API v2, всегда со
строгим фильтром `contentfilter=high`; запросы идут только на `tenor.googleapis.com`, файлы — только с хостов
`*.tenor.com`. Браузер к поставщику не обращается: превью отдаёт API, выбранная GIF копируется в хранилище.
**Без ключа функция выключена**: `GET /api/v1/gifs/status` отвечает `enabled: false`, кнопка «GIF» скрыта.

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `Media:Gifs:Provider` | `Media__Gifs__Provider` | нет | нет | `Tenor` | поставщик GIF: `Tenor` или `Fake` — фейк тестов и локального запуска, сеть не трогает (так в `appsettings.Development.json` и тестовых хостах) |
| `Media:Gifs:ApiKey` | `Media__Gifs__ApiKey` | да | нет | — | ключ Tenor API (Google Cloud, API «Tenor API»); пустой — поиск GIF и избранное выключены. Из ключа выводится и ключ подписи ссылок на GIF: его смена делает выданные ссылки недействительными |
| `Media:Gifs:PageSize` | `Media__Gifs__PageSize` | нет | нет | `24` | сколько GIF на одной странице поиска, от 1 до 50 |
| `Media:Gifs:TimeoutSeconds` | `Media__Gifs__TimeoutSeconds` | нет | нет | `5` | предел одного обращения к поставщику в секундах: поиск, превью или скачивание выбранной GIF |
| `Media:Gifs:MaxPreviewBytes` | `Media__Gifs__MaxPreviewBytes` | нет | нет | `1048576` (1 МБ) | сколько байт одного превью API передаёт браузеру самое большее; превью больше — ошибка `gif_unavailable` |
| `Media:Gifs:MaxFavourites` | `Media__Gifs__MaxFavourites` | нет | нет | `100` | сколько избранных GIF хранит один аккаунт; сверх — `409 gif_favourites_full` |

Числа — целые положительные, страница не больше 50; иное останавливает API при старте. Выбранная GIF
ограничена пределом изображений `Media:MaxBytes:Image`. Ограничения частоты — политики `media.gif-search`,
`media.gif-preview` (раздел «API» выше) и `media.from-url` для выбора GIF.

### Медиа: транскодирование видео в воркерах

Воркеры перекодируют загруженное видео в HLS нескольких качеств и делают постер
([ADR-0135](adr/0135-video-transcoding.md)). Им нужно то же хранилище, что и API: ключи `Media:Storage:*` из таблицы
выше читаются и воркерами (на стенде — те же значения), плюс ключи ниже. Пределы `Media:MaxBytes:*` воркеры тоже
читают: по ним проверяются файлы, скопированные из Telegram ([ADR-0240](adr/0240-telegram-media-copy.md)); значения
должны совпадать с API.

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `Media:Video:Transcoder` | `Media__Video__Transcoder` | нет | нет | `Ffmpeg` | транскодер: `Ffmpeg` (процесс в контейнере воркеров) или `Fake` (тесты и машина без FFmpeg: пишет заглушки) |
| `Media:Video:FfmpegPath` | `Media__Video__FfmpegPath` | нет | нет | `ffmpeg` | программа ffmpeg |
| `Media:Video:FfprobePath` | `Media__Video__FfprobePath` | нет | нет | `ffprobe` | программа ffprobe |
| `Media:Video:MaxDurationSeconds` | `Media__Video__MaxDurationSeconds` | нет | нет | `600` (10 минут) | предел длительности видео в секундах; более длинное получает отказ `video_too_long` без повторов |
| `Media:GifVideo:MaxFrames` | `Media__GifVideo__MaxFrames` | нет | нет | `3000` | анимированный GIF с большим числом кадров не превращается в видео и остаётся картинкой (`gif_too_long`, [ADR-0164](adr/0164-gif-to-video.md)); тот же `Media:Video:Transcoder` выбирает FFmpeg или фейк |
| `Media:GifVideo:MaxDurationSeconds` | `Media__GifVideo__MaxDurationSeconds` | нет | нет | `120` (2 минуты) | предел одного прохода анимации GIF в секундах; более длинный GIF остаётся картинкой |
| `Media:Antivirus:Provider` | `Media__Antivirus__Provider` | нет | нет | `ClamAv` | антивирус загрузок в воркерах (E06-12, [ADR-0182](adr/0182-antivirus-and-photo-location.md)): `ClamAv` — clamd по TCP (`INSTREAM`); `Fake` — фейк для тестов и машины разработчика, находит только тестовый файл EICAR (так в `appsettings.Development.json` воркеров) |
| `Media:Antivirus:Host` | `Media__Antivirus__Host` | нет | нет | `localhost` | адрес clamd; на стенде — `clamav` (сервис в `deploy/compose.stage.yaml`) |
| `Media:Antivirus:Port` | `Media__Antivirus__Port` | нет | нет | `3310` | TCP-порт clamd |
| `Media:Antivirus:TimeoutSeconds` | `Media__Antivirus__TimeoutSeconds` | нет | нет | `120` | предел одной проверки в секундах, с подключением; не уложилась — попытка повторяется, после трёх файл остаётся `Unchecked` |
| `Media:ImageCheck:Provider` | `Media__ImageCheck__Provider` | нет | нет | `Off` | проверка изображений на откровенный контент в воркерах (E15-19, [ADR-0187](adr/0187-image-classifier.md)): `Off` — проверки нет, изображения остаются `Unchecked` и видны; `Fake` — фейк для тестов и машины разработчика, оценка — по метке `KITABBER-RISK=NN` в файле (так в `appsettings.Development.json` воркеров). Настоящий классификатор подключает владелец |
| `Media:ImageCheck:Threshold` | `Media__ImageCheck__Threshold` | нет | нет | `0.8` | оценка риска от 0 до 1 (через точку), начиная с которой изображение скрывается до решения модератора; значение вне (0; 1] останавливает воркеры |
| `Media:Cleanup:IntervalHours` | `Media__Cleanup__IntervalHours` | нет | нет | `24` | часы между проходами очистки неиспользуемых файлов в воркерах (E06-13, [ADR-0193](adr/0193-unused-media-cleanup.md)), от 0 до 168; `0` выключает проходы на этом экземпляре |
| `Media:Cleanup:RetentionDays` | `Media__Cleanup__RetentionDays` | нет | нет | `30` | сколько дней хранится файл, который ничто не называет, прежде чем очистка его удалит; от 1 до 3650 |
| `Media:Cleanup:DryRun` | `Media__Cleanup__DryRun` | нет | нет | `false` | `true` — сухой прогон: очистка только пишет в журнал, какие файлы удалила бы, и ничего не трогает |
| `Media:LinkPreview:Fetcher` | `Media__LinkPreview__Fetcher` | нет | нет | `Http` | кто читает ссылки для превью (E06-10, [ADR-0138](adr/0138-link-previews.md)): `Http` — сервер по сети с защитой от SSRF; `Fake` — фейк для тестов, сеть не трогает (так в тестовых хостах) |
| `Media:LinkPreview:TimeoutSeconds` | `Media__LinkPreview__TimeoutSeconds` | нет | нет | `5` | предел всего чтения ссылки в секундах, с переадресациями |
| `Media:LinkPreview:MaxBytes` | `Media__LinkPreview__MaxBytes` | нет | нет | `1048576` (1 МБ) | сколько байт страницы читается самое большее, после распаковки; чтение кончается раньше на `</head>` |
| `Media:LinkPreview:AllowedPorts` | `Media__LinkPreview__AllowedPorts` | нет | нет | `80,443` | порты, которые могут называть ссылка и её переадресации, через запятую; то же правило у загрузки по ссылке ([ADR-0143](adr/0143-upload-by-url.md)) |
| `Media:FromUrl:TimeoutSeconds` | `Media__FromUrl__TimeoutSeconds` | нет | нет | `20` | предел всего скачивания картинки по ссылке в секундах, с переадресациями (E06-09, [ADR-0143](adr/0143-upload-by-url.md)); размер ограничен `Media:MaxBytes:Image` |

Длительность — целое положительное число секунд; иное значение останавливает воркеры при старте.

### Комментарии: модуль Comments в API

Дерево комментариев — [ADR-0048](adr/0048-comment-tree-and-api.md), правка и удаление —
[ADR-0059](adr/0059-comment-edit-and-delete.md).

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `Comments:MaxDepth` | `Comments__MaxDepth` | нет | нет | `8` | наибольшая глубина ветки: ответ на пост — уровень 1; на комментарий этой глубины ответить нельзя |
| `Comments:EditMinutes` | `Comments__EditMinutes` | нет | нет | `15` | сколько минут после отправки автор может править текст комментария; удалять можно всегда |

Значение — целое число от 1 до 32; иное останавливает API при старте. Уменьшение не трогает уже написанные
комментарии: глубже предела только новые ответы не принимаются. `Comments:EditMinutes` — целое число от 1 до 1440;
иное тоже останавливает API при старте.

### Просмотры: модуль Posts в API

Счётчики просмотров копятся в Redis (`IWriteBuffer`, тот же `Cache:Provider`) и сбрасываются в базу пакетами —
[ADR-0083](adr/0083-redis-counters-with-batched-flush.md).

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `Posts:Views:FlushSeconds` | `Posts__Views__FlushSeconds` | нет | нет | `5` | раз в сколько секунд экземпляр API сбрасывает накопленные просмотры в базу (и ещё раз при остановке); `0` — экземпляр только копит, сбрасывают другие |

Значение — целое число от 0 до 3600; иное останавливает API при старте. На сколько отстаёт `viewCount` в ответах API,
столько и длится пауза между сбросами.

### События для аналитики: API

Засчитанные показы и открытия копятся в Redis для аналитической базы, доставляют их воркеры (ниже) —
[ADR-0234](adr/0234-view-events-in-clickhouse.md), схема — [ANALYTICS.md](ANALYTICS.md). Сама база API нужна только для
статистики поста ([ADR-0251](adr/0251-post-stats.md)): API читает её запросами GET, которые ClickHouse исполняет как «только
чтение». Без адреса статистика недоступна, сайт работает.

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `Analytics:Provider` | `Analytics__Provider` | нет | нет | `Off` | аналитическая база: `ClickHouse`, `InMemory` (фейк для тестов) или `Off` — события не копятся; пустое значение — `Off`. Одинаково в API и воркерах; в Development — `ClickHouse` |
| `Analytics:MaxPending` | `Analytics__MaxPending` | нет | нет | `100000` | сколько событий одного потока могут ждать доставки, от 1 до 1000000; новые сверх этого теряются (метрика `analytics.events.dropped`) |
| `Analytics:ClickHouse:Url` | `Analytics__ClickHouse__Url` | нет | нет | — | HTTP-интерфейс ClickHouse для чтения статистики, как у воркеров; без него статистика недоступна; в Development — `http://127.0.0.1:8123` |
| `Analytics:ClickHouse:Database` | `Analytics__ClickHouse__Database` | нет | нет | `platform` | база событий |
| `Analytics:ClickHouse:User` | `Analytics__ClickHouse__User` | нет | нет | `platform` | пользователь; API только читает |
| `Analytics:ClickHouse:Password` | `Analytics__ClickHouse__Password` | да | нет | — | пароль пользователя |

### Темы: модуль Blogs в API

Создание темы человеком — [ADR-0084](adr/0084-topic-creation-by-people.md).

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `Blogs:Topics:MaxPerAccount` | `Blogs__Topics__MaxPerAccount` | нет | нет | `5` | сколько тем один аккаунт может создать и держать за собой |
| `Blogs:Topics:StopWords` | `Blogs__Topics__StopWords` | нет | нет | `admin,moderator,official,support,администр,модератор,официальн,поддержк` | первые значения стоп-листа названий и адресов тем через запятую; читаются один раз, дальше список правят в админ-панели |

`Blogs:Topics:MaxPerAccount` — целое число от 1 до 1000; иное останавливает API при старте. Уменьшение не трогает уже
созданные темы: новых не создать, пока их больше предела.

`Blogs:Topics:StopWords` заполняет стоп-лист в базе один раз: при первом обращении API к списку
([ADR-0176](adr/0176-admin-topics-and-dictionaries.md)). После этого смена настройки ничего не меняет — список правит
администратор в «Справочниках», и удалённое там слово при перезапуске не возвращается. Слово названия или адреса, которое
начинается с записи списка, не принимается; регистр не важен, `ё` считается как `е`. Записи из нескольких слов или
длиннее 32 символов ни с чем не совпадают и не переносятся. Пустое значение — список сначала пуст (зарезервированные
адреса страниц сайта отклоняются всегда). Значение по умолчанию — предложение (ADR-0084); настоящий список задаётся по
политике контента.

### «Горячесть» и лента «Популярное»: модуль Posts в API

Очки «горячести» пересчитывает фоновый проход в API —
[ADR-0086](adr/0086-hotness-and-popular-feed.md). Коэффициенты формулы читаются заново перед каждым проходом: правка
источника, который перечитывается на лету (файл настроек), действует со следующего прохода без перезапуска, правка
переменной окружения — после перезапуска, без выкладки. Смена весов или затухания пересчитывает все очки из
сохранённых входных данных. Значения по умолчанию — предложение, требует подтверждения владельца.

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `Posts:Hotness:IntervalSeconds` | `Posts__Hotness__IntervalSeconds` | нет | нет | `60` | раз в сколько секунд экземпляр API пересчитывает «горячесть»; `0` — не пересчитывает (в тестах так и стоит) |
| `Posts:Hotness:WindowDays` | `Posts__Hotness__WindowDays` | нет | нет | `7` | сколько дней после публикации проход перечитывает реакции, комментарии и просмотры поста; потом очки замирают |
| `Posts:Hotness:RatingWeight` | `Posts__Hotness__RatingWeight` | нет | нет | `1` | очков за единицу рейтинга поста |
| `Posts:Hotness:CommentWeight` | `Posts__Hotness__CommentWeight` | нет | нет | `2` | очков за видимый комментарий |
| `Posts:Hotness:ViewWeight` | `Posts__Hotness__ViewWeight` | нет | нет | `0.02` | очков за открытие поста |
| `Posts:Hotness:DecayHours` | `Posts__Hotness__DecayHours` | нет | нет | `12.5` | сколько часов возраста весят столько же, сколько десятикратные очки |

### Рейтинг блогов: модуль Posts в воркерах

Места пересчитывает фоновый проход в воркерах при старте и затем по расписанию — [ADR-0206](adr/0206-blog-rating.md).
Неверное значение останавливает воркеры на старте.

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `Posts:TelegramAnnouncements:SiteUrl` | `Posts__TelegramAnnouncements__SiteUrl` | нет | нет | — | адрес сайта без пути, на который ведут анонсы постов в каналах Telegram (E19-19, ADR-0257), например `https://example.org`; читают воркеры. Без него анонс не отправляется и автор видит «Анонсы сейчас недоступны» |
| `Posts:TelegramImport:SweepSeconds` | `Posts__TelegramImport__SweepSeconds` | нет | нет | `10` | раз в сколько секунд воркеры проходят по идущим импортам каналов Telegram (первая страница, потерянные запросы и файлы), от `0` до `86400`; `0` — не проходят на этом экземпляре |
| `Posts:BlogRating:IntervalSeconds` | `Posts__BlogRating__IntervalSeconds` | нет | нет | `600` | раз в сколько секунд воркеры пересчитывают рейтинг блогов, от `0` до `86400`; `0` — не пересчитывают на этом экземпляре |

### Краткое содержание постов: модуль Posts в воркерах

Краткое содержание длинного поста пишет модель за интерфейсом `ISummaryProvider` — [ADR-0271](adr/0271-ai-post-summaries.md).
Событие поста просит его один раз на текст, фоновый проход в воркерах отправляет текст поставщику с таймаутом,
повторами и часовым бюджетом. Боевого поставщика пока нет: его выбирает владелец (ADR-0271, «Открытые вопросы»); когда
он появится, его ключ — секрет и задаётся только переменной окружения или файлом секретов. Неверное значение
останавливает воркеры на старте.

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `Posts:Summaries:Provider` | `Posts__Summaries__Provider` | нет | нет | `None` | поставщик кратких содержаний: `None` — их нет (так на стендах, пока владелец не выбрал поставщика), `Fake` — фейк для тестов и машины разработчика (первые предложения текста, без сети; так в `appsettings.Development.json` воркеров) |
| `Posts:Summaries:MinLength` | `Posts__Summaries__MinLength` | нет | нет | `3000` | с какой длины текста поста (заголовок и текст блоков, в символах) пишется краткое содержание, от `200` до `100000` |
| `Posts:Summaries:IntervalSeconds` | `Posts__Summaries__IntervalSeconds` | нет | нет | `30` | раз в сколько секунд воркеры отправляют поставщику ждущие тексты, от `0` до `86400`; `0` — не отправляют на этом экземпляре |
| `Posts:Summaries:TimeoutSeconds` | `Posts__Summaries__TimeoutSeconds` | нет | нет | `30` | сколько секунд ждать один ответ поставщика, от `1` до `600`; не ответил — попытка неудачна |
| `Posts:Summaries:HourlyLimit` | `Posts__Summaries__HourlyLimit` | нет | нет | `120` | сколько попыток в час воркеры начинают самое большее — бюджет поставщика, от `0` до `100000`; `0` — ни одной |

### Озвучка постов: модуль Posts в воркерах

Озвучку длинного поста делает синтез речи за интерфейсом `ISpeechProvider` — [ADR-0272](adr/0272-post-audio.md).
Событие поста просит её один раз на текст, фоновый проход в воркерах отправляет текст поставщику с таймаутом, повторами
и часовым бюджетом и кладёт готовый файл в хранилище медиа (предел — `Media:MaxBytes:Audio`). Боевого поставщика пока
нет: его выбирает владелец (ADR-0272, «Открытые вопросы»); когда он появится, его ключ — секрет и задаётся только
переменной окружения или файлом секретов. Неверное значение останавливает воркеры на старте.

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `Posts:Audio:Provider` | `Posts__Audio__Provider` | нет | нет | `None` | поставщик озвучки: `None` — её нет (так на стендах, пока владелец не выбрал поставщика), `Fake` — фейк для тестов и машины разработчика (секунда тишины в WAV, без сети; так в `appsettings.Development.json` воркеров) |
| `Posts:Audio:Voice` | `Posts__Audio__Voice` | нет | нет | пусто | голос, которым поставщик читает посты, до 64 символов; пусто — голос поставщика по умолчанию |
| `Posts:Audio:MinLength` | `Posts__Audio__MinLength` | нет | нет | `3000` | с какой длины текста поста (заголовок и текст блоков, в символах) пост озвучивается, от `200` до `200000` |
| `Posts:Audio:MaxLength` | `Posts__Audio__MaxLength` | нет | нет | `30000` | до какой длины текста пост озвучивается — цена одной озвучки, от `200` до `200000`, не меньше `MinLength`; длиннее — без озвучки |
| `Posts:Audio:IntervalSeconds` | `Posts__Audio__IntervalSeconds` | нет | нет | `30` | раз в сколько секунд воркеры отправляют поставщику ждущие тексты, от `0` до `86400`; `0` — не отправляют на этом экземпляре |
| `Posts:Audio:TimeoutSeconds` | `Posts__Audio__TimeoutSeconds` | нет | нет | `120` | сколько секунд ждать один ответ поставщика, от `1` до `900`; не ответил — попытка неудачна |
| `Posts:Audio:HourlyLimit` | `Posts__Audio__HourlyLimit` | нет | нет | `30` | сколько попыток в час воркеры начинают самое большее — бюджет поставщика, от `0` до `100000`; `0` — ни одной |

### Карма и пороги действий: модуль Reactions в API

Карму автора — сумму рейтингов его постов и комментариев — пересчитывает фоновый проход в API,
[ADR-0185](adr/0185-karma-and-thresholds.md). Пороги читаются заново при каждой проверке: правка источника, который
перечитывается на лету, действует сразу. Действие разрешено, если карма не ниже порога. Значения по умолчанию —
предложение, требует подтверждения владельца.

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `Reactions:Karma:IntervalSeconds` | `Reactions__Karma__IntervalSeconds` | нет | нет | `60` | раз в сколько секунд экземпляр API пересчитывает карму, от `0` до `3600`; `0` — не пересчитывает (в тестах так и стоит) |
| `Reactions:Karma:Thresholds:React` | `Reactions__Karma__Thresholds__React` | нет | нет | `0` | наименьшая карма, с которой можно ставить реакции (снять свою можно всегда); целое от `-1000000` до `1000000` |
| `Reactions:Karma:Thresholds:CreateTopic` | `Reactions__Karma__Thresholds__CreateTopic` | нет | нет | `0` | наименьшая карма, с которой можно создать тему; целое от `-1000000` до `1000000` |

Веса — числа с точкой от 0 до 1000, затухание — больше 0 и не больше 8760 часов, окно — целое от 1 до 365 дней,
пауза — целое от 0 до 3600 секунд. Неверное значение при старте останавливает API; ставшее неверным на ходу —
пропускает проходы с ошибкой в журнале, очки остаются прежними.

### Подсказки поиска: модуль Search в API

Подсказки поиска в шапке (`GET /api/v1/search/suggestions`, [ADR-0097](adr/0097-search-suggestions-and-history.md))
читают те же индексы, что пишут воркеры, поэтому API читает и `Search:Provider`, и `Search:OpenSearch:Url` из
раздела [воркеров](#поиск-модуль-search-в-воркерах) — значения в обоих хостах должны совпадать. Своя политика лимита
частоты — сверх `Default`; значения по умолчанию — предложение, требует подтверждения владельца.

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `RateLimiting:Policies:search.suggestions:PermitLimit` | `RateLimiting__Policies__search.suggestions__PermitLimit` | нет | нет | `120` | политика `search.suggestions` — подсказки поиска при наборе запроса (`GET /api/v1/search/suggestions`, E14-02): сколько запросов за окно |
| `RateLimiting:Policies:search.suggestions:WindowSeconds` | `RateLimiting__Policies__search.suggestions__WindowSeconds` | нет | нет | `60` | длина окна политики `search.suggestions` в секундах |
| `RateLimiting:Policies:search.suggestions:Partition` | `RateLimiting__Policies__search.suggestions__Partition` | нет | нет | `Account` | кого считает один счётчик `search.suggestions`: `Account` (аккаунт; гостя — по IP) или `Ip` |

### Антиспам: модуль Moderation в API и воркерах

Повторы одного текста при публикации постов и комментариев — [ADR-0172](adr/0172-antispam.md). Списки стоп-слов,
спам-доменов и сокращателей ссылок живут в базе и правятся в админ-панели, а не здесь. Воркеры читают те же настройки:
новый пост канала Telegram в режиме «автоматически» проходит антиспам
([ADR-0242](adr/0242-telegram-relay.md)).

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `Moderation:Antispam:DuplicateWindowMinutes` | `Moderation__Antispam__DuplicateWindowMinutes` | нет | нет | `10` | сколько минут тот же текст того же автора в другом посте или комментарии отклоняется с кодом `moderation.duplicate` |
| `Moderation:Antispam:CrossAuthorThreshold` | `Moderation__Antispam__CrossAuthorThreshold` | нет | нет | `3` | от скольких разных авторов тот же текст уходит на проверку |
| `Moderation:Antispam:CrossAuthorWindowMinutes` | `Moderation__Antispam__CrossAuthorWindowMinutes` | нет | нет | `60` | за сколько минут считаются эти авторы |
| `Moderation:Antispam:DuplicateMinLength` | `Moderation__Antispam__DuplicateMinLength` | нет | нет | `30` | текст короче стольких символов после нормализации на повторы не проверяется: «Спасибо!» под многими постами — не спам |
| `Moderation:Premoderation:FirstPosts` | `Moderation__Premoderation__FirstPosts` | нет | нет | `3` | сколько первых постов нового аккаунта ждут одобрения модератора и до него видны только автору ([ADR-0188](adr/0188-premoderation-of-new-accounts.md)); `0` выключает премодерацию, предел — 1000 |

Окна — целые числа от 1 до 10080 (неделя), порог авторов — от 2 до 1000, длина — от 1 до 1000000; иное значение
останавливает API при старте. Отпечатки текстов хранятся не дольше большего из окон. В тестах API длина по умолчанию
поднята до предела, то есть проверка повторов выключена: её включает только тест антиспама.

### Антиспам в сообщениях: модуль Messages в API

Лимит новых диалогов и рассылка одного текста — [ADR-0218](adr/0218-message-antispam.md). Кто новый, решает
`Moderation:Premoderation:FirstPosts` (при `0` — аккаунт без опубликованных постов), какой текст слишком короток для
сравнения — `Moderation:Antispam:DuplicateMinLength`.

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `Messages:Antispam:NewDialogsPerDay` | `Messages__Antispam__NewDialogsPerDay` | нет | нет | `10` | сколько диалогов новый аккаунт начинает за 24 часа, от 0 до 1000; `0` — без лимита |
| `Messages:Antispam:RepeatRecipients` | `Messages__Antispam__RepeatRecipients` | нет | нет | `5` | сколько людей получат один и тот же текст до отказа, от 0 до 1000; `0` — без проверки |
| `Messages:Antispam:RepeatWindowMinutes` | `Messages__Antispam__RepeatWindowMinutes` | нет | нет | `1440` | за сколько минут считаются эти люди, от 1 до 10080 |

Иное значение останавливает API при старте.

## Воркеры (`backend/src/Workers`)

Плюс настройки наблюдаемости (выше).

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `ConnectionStrings:Platform` | `ConnectionStrings__Platform` | да | да | — | PostgreSQL платформы, как у мигратора: блоги и inbox потребителей модуля Blogs в схеме `blogs` ([ADR-0025](adr/0025-blogs-subsite-and-profile.md)) |
| `Messaging:Transport` | `Messaging__Transport` | нет | нет | `RabbitMq` | транспорт шины: `RabbitMq` или `InMemory` (для тестов) |
| `ConnectionStrings:RabbitMq` | `ConnectionStrings__RabbitMq` | да | при транспорте `RabbitMq` | — | брокер: `amqp://user:password@host:port/vhost` |
| `Cache:Provider` | `Cache__Provider` | нет | нет | `Redis` | хранилище кэша: `Redis` или `InMemory` (для тестов) |
| `ConnectionStrings:Redis` | `ConnectionStrings__Redis` | да | при кэше `Redis` | — | Redis в формате StackExchange.Redis: `host:port,password=...` |
| `Mail:Provider` | `Mail__Provider` | нет | нет | `Smtp` | почтовый сервис ([ADR-0017](adr/0017-mail.md)): `Smtp` или `InMemory` (фейк для тестов, письма остаются в памяти) |
| `Mail:Smtp:Host` | `Mail__Smtp__Host` | нет | при почте `Smtp` | — | SMTP-сервер; в Development — Mailpit, `127.0.0.1` |
| `Mail:Smtp:Port` | `Mail__Smtp__Port` | нет | нет | `587` | порт SMTP: `587` со `StartTls`, `465` с `SslOnConnect`; в Development — `1025` (Mailpit) |
| `Mail:Smtp:Security` | `Mail__Smtp__Security` | нет | нет | `StartTls` | защита соединения: `StartTls`, `SslOnConnect` или `None` (только для Mailpit) |
| `Mail:Smtp:Username` | `Mail__Smtp__Username` | нет | нет | — | логин SMTP; без него сервер используется без входа |
| `Mail:Smtp:Password` | `Mail__Smtp__Password` | да | нет | — | пароль SMTP или ключ почтового сервиса |
| `Mail:From:Address` | `Mail__From__Address` | нет | при почте `Smtp` | — | адрес отправителя всех писем, например `noreply@example.org`; в Development — `noreply@localhost` |
| `Mail:From:Name` | `Mail__From__Name` | нет | нет | название из `brand/brand.json` | имя отправителя |

Письма в Development ловит Mailpit из `compose.yaml`: веб-интерфейс — `http://localhost:8025` (порт
`MAILPIT_UI_PORT` из `.env`).

### События для аналитики: воркеры

Доставка событий в ClickHouse пакетами ([ADR-0234](adr/0234-view-events-in-clickhouse.md)). Таблицы воркеры создают сами,
база и пользователь должны быть; пользователю нужны права `CREATE TABLE`, `ALTER TABLE` и `INSERT` в этой базе. Если
база не отвечает, воркеры работают, а события ждут в Redis.

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `Analytics:Provider` | `Analytics__Provider` | нет | нет | `Off` | как в API; `Off` — ничего не доставляется |
| `Analytics:DeliverySeconds` | `Analytics__DeliverySeconds` | нет | нет | `5` | пауза между доставками в секундах, от 1 до 3600; после неудачи удваивается, до 5 минут |
| `Analytics:ClickHouse:Url` | `Analytics__ClickHouse__Url` | нет | при `ClickHouse` | — | HTTP-интерфейс ClickHouse: `http://clickhouse:8123`; в Development — `http://127.0.0.1:8123` |
| `Analytics:ClickHouse:Database` | `Analytics__ClickHouse__Database` | нет | нет | `platform` | база событий |
| `Analytics:ClickHouse:User` | `Analytics__ClickHouse__User` | нет | нет | `platform` | пользователь |
| `Analytics:ClickHouse:Password` | `Analytics__ClickHouse__Password` | да | при `ClickHouse` | — | пароль пользователя |

### Мост с Telegram: воркеры

Сторона ядра ([ADR-0236](adr/0236-telegram-gateway-delivery.md)). Без строки подключения мост выключен. Если брокер моста не
отвечает, воркеры работают без него.

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `ConnectionStrings:TelegramRabbitMq` | `ConnectionStrings__TelegramRabbitMq` | да | нет | — | брокер между ядром и шлюзом: `amqp://` или `amqps://user:password@host:port/vhost`; может быть тем же, что у ядра |
| `Telegram:RabbitMq:CaFile` | `Telegram__RabbitMq__CaFile` | нет | нет | — | для `amqps://`: файл PEM центра сертификации, который подписал сертификат брокера; без него — центры, которым доверяет система |
| `Telegram:RabbitMq:CertificateFile` | `Telegram__RabbitMq__CertificateFile` | нет | вместе с `KeyFile` | — | файл PEM сертификата клиента, если брокер его требует |
| `Telegram:RabbitMq:KeyFile` | `Telegram__RabbitMq__KeyFile` | нет | вместе с `CertificateFile` | — | файл PEM его закрытого ключа |

### Поиск: модуль Search в воркерах

Индексы постов, блогов и тем ([ADR-0094](adr/0094-search-indexing.md)). Полная переиндексация —
`dotnet run --project backend/src/Workers -- search-reindex` (на стенде — `docker compose run --rm workers search-reindex`).

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Описание |
| --- | --- | --- | --- | --- | --- |
| `Search:Provider` | `Search__Provider` | нет | нет | `OpenSearch` | поисковый движок: `OpenSearch` или `InMemory` (фейк для тестов, индексы в памяти) |
| `Search:OpenSearch:Url` | `Search__OpenSearch__Url` | нет | нет | `http://127.0.0.1:9200` | REST API OpenSearch: по умолчанию — сервис `opensearch` из `compose.yaml`; на стенде — `http://opensearch:9200` |

### Браузерные push: модуль Notifications в API и воркерах

Web Push с ключами VAPID ([ADR-0200](adr/0200-web-push.md)). API отдаёт публичный ключ и сохраняет подписки браузеров,
воркеры отправляют push; оба процесса читают одни и те же настройки. В `appsettings.Development.json` обоих — `Fake`.

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `Notifications:WebPush:Provider` | `Notifications__WebPush__Provider` | нет | нет | `Off` | доставка push: `Off` — выключено, ключ не выдаётся, кнопки «Включить» нет; `Vapid` — настоящие push-сервисы браузеров с ключами владельца; `Fake` — фейк для тестов и машины разработчика: подписки сохраняются, ничего не отправляется |
| `Notifications:WebPush:PublicKey` | `Notifications__WebPush__PublicKey` | нет | при `Vapid` | — | публичный ключ VAPID: base64url несжатой точки P-256 (65 байт) |
| `Notifications:WebPush:PrivateKey` | `Notifications__WebPush__PrivateKey` | да | при `Vapid` | — | закрытый ключ VAPID той же пары: base64url скаляра P-256 (32 байта) |
| `Notifications:WebPush:Subject` | `Notifications__WebPush__Subject` | нет | при `Vapid` | — | контакт оператора для push-сервисов: `mailto:адрес` или адрес `https:` |

Пару ключей создаёт владелец один раз, например `npx web-push generate-vapid-keys`. Смена пары делает недействительными
все подписки: браузерам придётся подписаться заново.

### Письма об уведомлениях и подборка: модуль Notifications в API и воркерах

Письма о непрочитанном и еженедельная подборка ([ADR-0213](adr/0213-notification-mails-and-digest.md)). API по адресу сайта
решает, показывать ли столбец «Почта» в настройках; воркеры отправляют письма через `Mail:*`. В
`appsettings.Development.json` обоих — `http://localhost:3000` и ключ для разработки, на стенде — `SITE_URL` и
`MAIL_UNSUBSCRIBE_KEY`.

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `Notifications:Mail:SiteUrl` | `Notifications__Mail__SiteUrl` | нет | нет | — | адрес сайта без пути для ссылок в письмах, например `https://example.org`. Без него эти письма и подборка выключены; письма с кодами входа от него не зависят |
| `Notifications:Mail:UnsubscribeKey` | `Notifications__Mail__UnsubscribeKey` | да | если задан `SiteUrl` | — | ключ подписи ссылок «Отписаться» ([ADR-0214](adr/0214-unsubscribe-link-and-muted-threads.md)), не короче 32 символов: `openssl rand -base64 32`. Один и тот же в API и воркерах |
| `Notifications:Mail:PreviousUnsubscribeKey` | `Notifications__Mail__PreviousUnsubscribeKey` | да | нет | — | прежний ключ после смены: ссылки уже отправленных писем продолжают отписывать; новые им не подписываются |
| `Notifications:Mail:IntervalSeconds` | `Notifications__Mail__IntervalSeconds` | нет | нет | `60` | только воркеры: как часто искать письма к отправке, в секундах; `0` — не искать на этом экземпляре |

## Шлюз Telegram (`backend/src/Telegram/Gateway`)

[ADR-0236](adr/0236-telegram-gateway-delivery.md). Плюс настройки наблюдаемости (выше). В Development — фейк и брокер из
`compose.yaml`: `dotnet run --project backend/src/Telegram/Gateway`. Запускается в одном экземпляре на бота.

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `Telegram:Gateway:Provider` | `Telegram__Gateway__Provider` | нет | нет | `BotApi` | откуда события: `BotApi` или `Fake` — записанные сценарии, Telegram не вызывается |
| `Telegram:Gateway:BotToken` | `Telegram__Gateway__BotToken` | да | при `BotApi` | — | токен бота моста; это не бот входа (`Identity:External:Telegram:BotToken`) |
| `Telegram:Gateway:ApiUrl` | `Telegram__Gateway__ApiUrl` | нет | нет | `https://api.telegram.org` | адрес Bot API: Telegram или свой сервер Bot API |
| `Telegram:Gateway:Scenarios` | `Telegram__Gateway__Scenarios` | нет | нет | все | сценарии фейка через запятую: имена файлов `Fake/Scenarios` без `.json` |
| `Telegram:Gateway:FilesFolder` | `Telegram__Gateway__FilesFolder` | нет | нет | `platform-telegram-files` во временной папке системы | куда шлюз скачивает файлы сообщений перед отправкой в хранилище ([ADR-0240](adr/0240-telegram-media-copy.md)); прерванное скачивание продолжается с того, что уже лежит здесь, в том числе после перезапуска. Нужно место под самый большой файл каждой одновременной копии |
| `ConnectionStrings:TelegramRabbitMq` | `ConnectionStrings__TelegramRabbitMq` | да | да | — | брокер моста, тот же виртуальный хост, что у воркеров |
| `Telegram:RabbitMq:CaFile` | `Telegram__RabbitMq__CaFile` | нет | нет | — | для `amqps://`: файл PEM центра сертификации, который подписал сертификат брокера; без него — центры, которым доверяет система |
| `Telegram:RabbitMq:CertificateFile` | `Telegram__RabbitMq__CertificateFile` | нет | вместе с `KeyFile` | — | файл PEM сертификата клиента, если брокер его требует |
| `Telegram:RabbitMq:KeyFile` | `Telegram__RabbitMq__KeyFile` | нет | вместе с `CertificateFile` | — | файл PEM его закрытого ключа |

## Мигратор (`backend/src/Migrator`)

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `ConnectionStrings:Platform` | `ConnectionStrings__Platform` | да | да | — | PostgreSQL платформы в формате Npgsql: `Host=...;Port=...;Database=...;Username=...;Password=...` |

Кроме migrate, status и 
ollback мигратор выполняет команды оператора без новых настроек: lags (фича-флаги,
ADR-0125) и 
oles (роли платформы, [ADR-0168](adr/0168-roles-and-permissions.md); первый администратор —
[DEPLOY.md](DEPLOY.md#роли)). Роли не попадают в токен доступа и не настраиваются: их читает политика при каждом запросе.

## Сидер демо-данных (`backend/tools/Seed`)

Сначала применяет миграции всех модулей, потом пишет демо-данные (ADR-0009). В `Staging` и `Production` без
`Seed:AllowProtectedEnvironment=true` не пишет ничего и выходит с кодом 3.

| Ключ | Переменная окружения | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `ConnectionStrings:Platform` | `ConnectionStrings__Platform` | да | да | — | PostgreSQL платформы, как у мигратора |
| `Seed:RandomSeed` | `Seed__RandomSeed` | нет | нет | `20260115` | зерно демо-данных: одно зерно — одни и те же данные |
| `Seed:Scale` | `Seed__Scale` | нет | нет | `1` | во сколько раз повторить демо-данные для нагрузочного стенда, 1–500: 100 — 2000 аккаунтов, 4000 постов, 24 000 комментариев и около 70 000 реакций; `1` — обычные демо-данные. В `Production` больше 1 не пишется никогда (код 3) |
| `Seed:AllowProtectedEnvironment` | `Seed__AllowProtectedEnvironment` | нет | нет | `false` | `true` разрешает писать демо-данные в `Staging` и `Production` |

## Резервные копии базы (сервисы стенда `backup` и `backup-offsite`)

Скрипты, а не процессы .NET: их переменные задаёт `deploy/compose.stage.yaml`, значения стенда — env-файл
(`deploy/stage.env.example`, GitHub-окружение — `docs/DEPLOY.md`). Решение — [ADR-0267](adr/0267-backups-alerts-and-recovery.md),
инструкция — [RUNBOOK.md](RUNBOOK.md).

| Переменная стенда | Переменная скрипта | Секрет | Обязательна | По умолчанию | Что это |
| --- | --- | --- | --- | --- | --- |
| `BACKUP_INTERVAL_HOURS` | `BACKUP_INTERVAL_HOURS` | нет | нет | `6` | как часто `backup` делает `pg_dump` базы, в часах (RPO); неудачную попытку он повторяет через 15 минут |
| `BACKUP_RETENTION_DAYS` | `BACKUP_RETENTION_DAYS` | нет | нет | `14` | сколько дней копии хранятся в томе `backups`; старые удаляются только после удачной копии |
| — | `BACKUP_DIR` | нет | нет | `/backups` | каталог копий внутри контейнера |
| — | `BACKUP_METRICS_URL` | нет | нет | `http://otel-collector:4318/v1/metrics` на стенде | куда скрипты раз в минуту шлют метрики `kitabber_backup_*` (OTLP/HTTP, JSON); пусто — не шлют |
| — | `PGHOST`, `PGUSER`, `PGPASSWORD`, `PGDATABASE` | `PGPASSWORD` — да | да | `postgres`, `platform`, из `POSTGRES_PASSWORD`, `platform` | какую базу копировать и куда восстанавливать (стандартные переменные libpq) |
| `BACKUP_STORAGE_BUCKET` | `BACKUP_STORAGE_BUCKET` | нет | для `backup-offsite` | — | бакет S3 для копий вне сервера; с ним выкладка включает профиль `backup-offsite`; копии лежат под `postgres/` |
| `BACKUP_STORAGE_URL` | `RCLONE_CONFIG_OFFSITE_ENDPOINT` | нет | с бакетом | — | адрес S3 API хранилища копий |
| `BACKUP_STORAGE_REGION` | `RCLONE_CONFIG_OFFSITE_REGION` | нет | нет | — | регион S3 |
| `BACKUP_STORAGE_ACCESS_KEY` | `RCLONE_CONFIG_OFFSITE_ACCESS_KEY_ID` | нет | с бакетом | — | идентификатор ключа к бакету копий |
| `BACKUP_STORAGE_SECRET_KEY` | `RCLONE_CONFIG_OFFSITE_SECRET_ACCESS_KEY` | да | с бакетом | — | секретный ключ к бакету копий |

`postgres-exporter` стенда читает базу пользователем `platform` (`DATA_SOURCE_*` из `POSTGRES_PASSWORD`) и свой запрос
`kitabber_outbox` из inline-конфига `postgres-exporter-queries`.

## Локальное окружение и клиенты

- `.env.example` — порты и пароли инфраструктуры в `compose.yaml` (E01-04); копия `.env` в git не попадает.
  Значения там — только для локальной машины. `appsettings.Development.json` хостов указывают на те же пароли.
- Сайт (`frontend/`, сервер Nuxt) берёт настройки из `runtimeConfig` через переменные `NUXT_*`:

  | Переменная | Секрет | По умолчанию | Что это |
  | --- | --- | --- | --- |
  | `NUXT_API_BASE` | нет | — | адрес API для отрисовки на сервере; на стенде `http://api:8080` |
  | `NUXT_PUBLIC_API_BASE` | нет | тот же адрес сайта | адрес API для браузера |
  | `NUXT_PUBLIC_SITE_URL` | нет | адрес запроса | один адрес сайта для канонических ссылок, `og:url`, sitemap и RSS ([ADR-0208](adr/0208-sitemap-rss-canonical.md)); на стенде — `SITE_URL` |
  | `NUXT_PUBLIC_TELEGRAM_BOT` | нет | пусто | имя бота платформы без «@» для инструкции привязки канала (#225, [ADR-0238](adr/0238-telegram-channel-link.md)); пусто — «бот платформы» без ссылки |
  | `NUXT_OIDC_ISSUER` | нет | в `nuxt dev` — `http://localhost:5103/` | провайдер входа (E18-02), на стенде — адрес сайта со слешем; должен совпадать с `Identity:Issuer` |
  | `NUXT_OIDC_CLIENT_ID` | нет | `web` | клиент сайта у провайдера |
  | `NUXT_OIDC_REDIRECT_URI` | нет | в `nuxt dev` — `http://localhost:3000/auth/callback` | адрес `/auth/callback` сайта, ровно как в `Identity:Clients:Web:RedirectUris` |
  | `NUXT_SESSION_PASSWORD` | да | в `nuxt dev` создаётся при старте | ключ шифрования cookie сессии и входа, не короче 32 символов; без него собранный сайт не впускает |
  | `NUXT_SESSION_REDIS_URL` | нет | — (память процесса) | Redis сессий сайта (ADR-0024), на стенде `redis://redis:6379`; без него сессии в памяти и кончаются с процессом, собранный сайт пишет об этом предупреждение |
  | `NUXT_SESSION_REDIS_PASSWORD` | да | — | пароль этого Redis, отдельно от адреса — экранировать не нужно |
  | `NUXT_CSP_MODE` | нет | `enforce`; в `nuxt dev` — `off` | Content-Security-Policy страниц ([ADR-0141](adr/0141-content-security-policy.md)): `enforce` — заголовок `Content-Security-Policy`, `report-only` — `Content-Security-Policy-Report-Only` (браузер только пишет нарушения в консоль), `off` — без политики |
  | `NUXT_CSP_IMAGE_ORIGINS` | нет | — | ещё адреса картинок через запятую (берётся только origin): imgproxy или CDN на своём адресе. Свой адрес сайта и `NUXT_PUBLIC_API_BASE` входят и так; на стенде imgproxy под `/img` сайта — не нужна |

  Остальные источники политики берутся из уже названных настроек: API (`connect-src` с `ws(s)`, `img-src`,
  `media-src`) — из `NUXT_PUBLIC_API_BASE`, провайдер входа (`form-action`) — из `NUXT_OIDC_ISSUER`.

  Токены хранит только сервер Nuxt — в Redis под ключами `site:auth-sessions:*` со сроком жизни сессии (ADR-0024);
  браузер получает cookie `auth.session` (HttpOnly, SameSite=Lax, Secure на HTTPS) с одним случайным идентификатором
  сессии. Рядом, под `site:auth-sessions:theme:*`, — темы аккаунтов на 7 дней (ADR-0210), под
  `site:auth-sessions:reading-font:*` и `site:auth-sessions:reading-size:*` — шрифт чтения и размер текста (ADR-0230); их можно
  удалять.
  Под `site:auth-sessions:ended:*` — отметки о выходе на 10 минут (ADR-0024).
- `admin/` настроек не читает: API, discovery и токены провайдера она зовёт на своём адресе — на стенде их
  передаёт Caddy, локально прокси Vite на `http://localhost:5103` (`ADMIN_API_PROXY` меняет адрес; так сквозные тесты
  подменяют его фейком), а адреса входа и выхода берёт из discovery (ADR-0170). Клиент `admin` регистрирует
  `Identity:Clients:Admin:RedirectUris` (на стенде `https://<ADMIN_ADDRESS>/auth/callback`, в Development
  `http://localhost:5173/auth/callback`). Секретов в админке нет. Её Content-Security-Policy постоянна
  (`admin/csp.ts`, только свои источники, ADR-0141).
