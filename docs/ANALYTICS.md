# События в аналитической базе

Аналитическая база — ClickHouse ([ADR-0001](adr/0001-stack.md)). Здесь описано, какие события в неё попадают, что в них
есть и как их читать. Устройство доставки — [ADR-0234](adr/0234-view-events-in-clickhouse.md), настройки —
[CONFIG.md](CONFIG.md), включение на стенде — [DEPLOY.md](DEPLOY.md).

## Общие правила

- Событие описывает поток (`AnalyticsStreamDefinition`): имя, таблица и операторы схемы. Поток объявляет модуль —
  хозяин события: `ViewEvents.Stream` модуля Posts и `FunnelEvents.Stream` модуля ProductAnalytics.
- Схему применяют воркеры перед первой вставкой процесса, а не при старте. Каждый оператор повторяемый
  (`CREATE TABLE IF NOT EXISTS`, `ALTER TABLE … ADD COLUMN IF NOT EXISTS`). Изменение — новый оператор в конце списка и
  правка этого файла; тест `TheDocumentDescribesTheSchema` сверяет таблицу колонок с настоящей базой.
- **Личных данных в событиях нет**, если задача прямо не обоснует обратное в ADR: ни аккаунта, ни псевдонима, ни адреса,
  ни строки браузера. Единственное исключение — случайный номер попытки в `funnel_events`
  ([ADR-0268](adr/0268-product-analytics-funnels.md)). Событие, которому нужно согласие «Аналитические»
  ([ADR-0066](adr/0066-cookie-consent.md)), без согласия не отправляется с сайта.
- Событие попадает в базу с задержкой около 10 секунд. Если база недоступна, события ждут в Redis (не больше
  `Analytics:MaxPending` на поток); те, что не поместились, теряются — это видно по метрике `analytics.events.dropped`.
  Поэтому точный счётчик просмотров — в PostgreSQL (`posts.view_count`), а аналитическая база — для разрезов по времени.

## `view_events`

Строка — один засчитанный показ карточки в ленте, одно засчитанное открытие поста или одно дочитывание (E16-19,
[ADR-0251](adr/0251-post-stats.md)). Правила учёта — те же, что у
счётчика поста ([ADR-0071](adr/0071-post-view-counting.md)): читатель даёт посту не больше одного показа, одного
открытия и одного дочитывания за сутки UTC; боты, предзагрузка и сам автор не считаются; пост опубликован и не удалён.

| Колонка | Тип | Что это |
| --- | --- | --- |
| `event_id` | `UUID` | случайный номер события (UUID версии 4); нужен, чтобы узнать повтор, и ни к кому не ведёт |
| `kind` | `Enum8('impression' = 1, 'open' = 2, 'read' = 3)` | `impression` — карточку увидели в ленте, `open` — открыли страницу поста, `read` — увидели конец текста (только с согласием «Аналитические») |
| `post_id` | `UUID` | пост; нужен статистике поста |
| `blog_id` | `UUID` | блог, в котором пост был в момент учёта; нужен статистике блога без обращения к PostgreSQL |
| `hour` | `DateTime('UTC')` | начало часа просмотра по UTC; минуты не хранятся |
| `source` | `LowCardinality(String)` | у открытия — откуда пришёл читатель: `feed`, `blog`, `search`, `post`, `site`, `telegram`, `external`, `direct`; пусто — неизвестно (и у событий до E16-19) |

- **Чего нет и почему.** Зрителя нет: статистике (FR-STATS) нужно число показов и открытий, а не кто смотрел; от повторов
  защищает учёт до отправки. Час вместо точного времени не даёт сопоставить событие со строкой `posts.post_views` по
  моменту. Времени чтения нет: FR-STATS его не просит, а наибольшее время на читателя без зрителя не посчитать; оно
  остаётся в `posts.post_views`.
- **Источник — вид страницы, а не адрес.** Сайт сам относит прошлую страницу к одному из восьми видов; адрес и
  `Referer` не хранятся нигде.
- **Срок хранения** — 24 месяца (`TTL`), чтобы сравнить год с предыдущим; дальше ClickHouse удаляет строки сам.
- **Удаление аккаунта** ([ADR-0180](adr/0180-account-freeze-and-deletion.md)). О читателе в таблице ничего нет, стирать нечего.
  События постов удалённого автора остаются до конца срока: номера стёртых поста и блога ни к кому не ведут.
- **Движок** — `ReplacingMergeTree`, разделы по месяцам, порядок `(blog_id, post_id, kind, hour, event_id)`.

Читать — с `FINAL`: повтор пакета база отбрасывает сама по метке вставки, а `FINAL` убирает и те редкие повторы, что
пришли, когда метка уже забыта.

```sql
-- Статистика поста (E16-19): показы, открытия, дочитывания и источники по дням (сутки по Москве)
SELECT toString(toDate(hour, 'Europe/Moscow')) AS day, toString(kind) AS kind, source, toUInt64(count()) AS n
FROM view_events FINAL
WHERE post_id = {post:UUID} AND hour >= {from:DateTime('UTC')} AND hour < {until:DateTime('UTC')}
GROUP BY day, kind, source;

-- Статистика блога (E16-20, ADR-0252): показы, открытия и дочитывания постов блога по дням (сутки по Москве)
SELECT toString(toDate(hour, 'Europe/Moscow')) AS day, toString(kind) AS kind, toUInt64(count()) AS n
FROM view_events FINAL
WHERE blog_id = {blog:UUID} AND hour >= {from:DateTime('UTC')} AND hour < {until:DateTime('UTC')}
GROUP BY day, kind;

-- Лучшие посты блога за период (E16-20): по открытиям, затем по показам
SELECT toString(post_id) AS post, toUInt64(countIf(kind = 'open')) AS opens,
    toUInt64(countIf(kind = 'impression')) AS impressions, toUInt64(countIf(kind = 'read')) AS reads
FROM view_events FINAL
WHERE blog_id = {blog:UUID} AND hour >= {from:DateTime('UTC')} AND hour < {until:DateTime('UTC')}
GROUP BY post_id
HAVING opens > 0
ORDER BY opens DESC, impressions DESC, post
LIMIT {limit:UInt32};
```

## `funnel_events`

Продуктовая аналитика (E17-09, [ADR-0268](adr/0268-product-analytics-funnels.md)): строка — один шаг воронки, до которого
дошла одна попытка. Шаги присылает сайт и **только с согласием «Аналитические»** ([ADR-0066](adr/0066-cookie-consent.md)):
браузер без согласия ничего не шлёт, сервер сайта без согласия в cookie `cookie_consent` ничего не передаёт. Ни сторонних
трекеров, ни cookie: шаг идёт браузер → сервер сайта (`/bff/funnel-step`) → наш API → буфер в Redis → наш ClickHouse.

Воронки (`Funnels.All` модуля ProductAnalytics; список сайта — `frontend/api/funnels.ts`):

- `signup` — `opened` (форма регистрации показана), `code-sent` (код отправлен), `confirmed` (почта подтверждена),
  `onboarded` (знакомство после регистрации пройдено);
- `publishing` — `editor-opened` (редактор нового поста открыт), `draft-saved` (черновик сохранён на сервере),
  `published` (пост опубликован).

| Колонка | Тип | Что это |
| --- | --- | --- |
| `event_id` | `UUID` | случайный номер события; нужен, чтобы узнать повтор, и ни к кому не ведёт |
| `funnel` | `LowCardinality(String)` | воронка: `signup` или `publishing` |
| `step` | `LowCardinality(String)` | шаг воронки |
| `attempt` | `UUID` | случайный номер попытки: браузер заводит его на первом шаге воронки в `sessionStorage` вкладки и забывает на последнем шаге, при закрытии вкладки или отзыве согласия |
| `day` | `Date` | сутки шага по UTC |

- **Чего нет и почему.** Ни аккаунта, ни адреса, ни строки браузера, ни точного времени: сервер сайта передаёт шаг без
  сессии, API берёт из запроса только воронку, шаг и номер попытки. Номер попытки связывает шаги одной попытки, иначе
  воронку не посчитать; он не живёт дольше вкладки и не связан ни с аккаунтом, ни с другими попытками того же человека.
- **Повтор.** Один и тот же шаг одной попытки в одни сутки хранится один раз (метка буфера), сайт и сам шлёт шаг раз за
  жизнь страницы — автосохранение черновика не множит строки.
- **Срок хранения** — 24 месяца (`TTL`). **Удаление аккаунта** — стирать нечего: строки ни к кому не ведут.
- **Движок** — `ReplacingMergeTree`, разделы по месяцам, порядок `(funnel, day, attempt, step, event_id)`.

```sql
-- Воронки за период (E17-09): наборы шагов попыток и сколько попыток дошло до каждого набора. Шаг засчитывает
-- попытку, если та прошла и все шаги до него (FunnelRules.Count); «дошли всего» — без этого условия.
SELECT funnel, steps, count() AS attempts
FROM
(
    SELECT funnel, attempt, arraySort(groupUniqArray(step)) AS steps
    FROM funnel_events FINAL
    WHERE day >= {from:Date} AND day <= {to:Date}
    GROUP BY funnel, attempt
)
GROUP BY funnel, steps;
```
