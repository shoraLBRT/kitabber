// The RSS feed of a blog and of a topic (E17-02, spec.md §6, ADR-0208) at `<its address>/rss.xml`: the latest posts as a
// guest sees them, each with its title, its link, the beginning of its text and its picture. The text is cut as the
// description of the page is, so a spoiler is not given away; the post itself is read on the site.
import { feedItemPath, type FeedPost } from '../api/feeds'
import { subsitePath } from '../api/posts'
import { blogTitle, type Profile } from '../api/profiles'
import { locale, t } from '../i18n'
import { blogMeta, postExcerpt, postTitle } from './seo'
import { escapeXml } from './xml'

/** The most posts of a feed. */
export const rssItems = 20

/** The longest text of a post in a feed, in characters people see. */
export const rssTextLength = 500

/** The address of the feed of a blog or a topic. */
export const rssPath = (blog: Pick<Profile, 'id' | 'nickname' | 'type'>) => `${subsitePath(blog)}/rss.xml`

function item(entry: FeedPost, origin: string): string {
  const { post, author, original } = entry
  const shown = original?.post ?? post
  const title = original ? t('seo.repost', { title: postTitle(shown) }) : postTitle(post)
  const text = (post.repostText && postExcerpt(post, rssTextLength)) || postExcerpt(shown, rssTextLength)
  const image = shown.openGraphImage ?? shown.cover?.openGraphImage
  return [
    '<item>',
    `<title>${escapeXml(title)}</title>`,
    `<link>${escapeXml(origin + feedItemPath(entry))}</link>`,
    // The id, not the address: the address follows the title and the nickname, and a new one would be a new item.
    `<guid isPermaLink="false">${escapeXml(post.id)}</guid>`,
    post.publishedAt ? `<pubDate>${new Date(post.publishedAt).toUTCString()}</pubDate>` : '',
    author ? `<dc:creator>${escapeXml(blogTitle(author))}</dc:creator>` : '',
    // Readers take the description for HTML, so plain text is escaped once for them and once for XML.
    text ? `<description>${escapeXml(escapeXml(text))}</description>` : '',
    image ? `<media:content url="${escapeXml(image)}" medium="image"/>` : '',
    '</item>',
  ]
    .filter(Boolean)
    .join('\n')
}

/** The feed of a blog that is not hidden, with the first page of its posts as the API gives it to a guest. */
export function blogRss(blog: Profile, posts: FeedPost[], origin: string): string {
  const { title, description } = blogMeta(blog, origin)
  // The pinned post leads the page (ADR-0126); here it takes its place by date, or leaves when it is older than the rest.
  const latest = [...posts]
    .sort((a, b) => Date.parse(b.post.publishedAt ?? '') - Date.parse(a.post.publishedAt ?? ''))
    .slice(0, rssItems)
  return [
    '<?xml version="1.0" encoding="UTF-8"?>',
    '<rss version="2.0" xmlns:atom="http://www.w3.org/2005/Atom" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:media="http://search.yahoo.com/mrss/">',
    '<channel>',
    `<title>${escapeXml(title)}</title>`,
    `<link>${escapeXml(origin + subsitePath(blog))}</link>`,
    `<description>${escapeXml(description)}</description>`,
    `<language>${locale}</language>`,
    `<atom:link href="${escapeXml(origin + rssPath(blog))}" rel="self" type="application/rss+xml"/>`,
    ...latest.map((entry) => item(entry, origin)),
    '</channel>',
    '</rss>',
    '',
  ].join('\n')
}
