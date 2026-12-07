// The description, the Open Graph tags and the RSS feed (E17-02, ADR-0208) of a blog's or a topic's page (E17-01,
// ADR-0207), rendered on the server for search engines, link previews and feed readers. `profile` is null while there is nothing to tell: the page is loading or failed, or
// the blog is hidden (ADR-0128); the page then has only its title and the site's description.
import type { Profile } from '~/api/profiles'
import { rssPath } from '~/utils/rss'
import { blogMeta } from '~/utils/seo'

export function useBlogSeo(profile: () => Profile | null) {
  const origin = useSiteOrigin()
  const shown = computed(() => {
    const found = profile()
    return found && !found.hidden ? found : null
  })
  const meta = computed(() => (shown.value ? blogMeta(shown.value, origin) : null))
  useHead(() => ({
    link: shown.value
      ? [
          {
            key: 'rss',
            rel: 'alternate',
            type: 'application/rss+xml',
            title: meta.value?.title,
            href: `${origin}${rssPath(shown.value)}`,
          },
        ]
      : [],
  }))
  useSeoMeta({
    description: () => meta.value?.description,
    ogType: () => meta.value?.ogType,
    ogTitle: () => meta.value?.ogTitle,
    ogDescription: () => meta.value?.ogDescription,
    ogUrl: () => meta.value?.ogUrl,
    ogImage: () => meta.value?.ogImage,
    ogImageWidth: () => meta.value?.ogImageWidth,
    ogImageHeight: () => meta.value?.ogImageHeight,
    twitterCard: () => meta.value?.twitterCard,
  })
}
