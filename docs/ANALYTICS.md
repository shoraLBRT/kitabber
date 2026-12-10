# События в аналитической базе

Аналитическая база — ClickHouse ([ADR-0001](adr/0001-stack.md)). Здесь описано, какие события в неё попадают, что в них
есть и как их читать. Устройство доставки — [ADR-0234](adr/0234-view-events-in-clickhouse.md), настройки —
[CONFIG.md](CONFIG.md), включение на стенде — [DEPLOY.md](DEPLOY.md).

## Общие правила

- Событие описывает поток (`AnalyticsStreamDefinition`): имя, таблица и операторы схемы. Поток объявляет модуль —
  хозяин события; сейчас он один — `ViewEvents.Stream` модуля Posts.
- Схему применяют воркеры перед первой вставкой процесса, а не при старте. Каждый оператор повторяемый
  (`CREATE TABLE IF NOT EXISTS`, `ALTER TABLE … ADD COLUMN IF NOT EXISTS`). Изменение — новый оператор в конце списка и
  правка этого файла; тест `TheDocumentDescribesTheSchema` сверяет таблицу колонок с настоящей базой.
- **Личных данных в событиях нет**, если задача прямо не обоснует обратное в ADR: ни аккаунта, ни псевдонима, ни адреса,
  ни строки браузера. Событие, которому нужно согласие «Аналитические» ([ADR-0066](adr/0066-cookie-consent.md)), без
  согласия не отправляется с сайта.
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
