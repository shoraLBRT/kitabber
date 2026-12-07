// The description and the Open Graph tags of a blog's or a topic's page (E17-01, ADR-0207), rendered on the server for
// search engines and link previews. `profile` is null while there is nothing to tell: the page is loading or failed, or
// the blog is hidden (ADR-0128); the page then has only its title and the site's description.
import type { Profile } from '~/api/profiles'
import { blogMeta } from '~/utils/seo'

export function useBlogSeo(profile: () => Profile | null) {
  const origin = useRequestURL().origin
  const meta = computed(() => {
    const shown = profile()
    return shown && !shown.hidden ? blogMeta(shown, origin) : null
  })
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
