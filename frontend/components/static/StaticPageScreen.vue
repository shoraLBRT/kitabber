<script setup lang="ts">
// The screen of one static page (E15-15, ADR-0178) for /about, /rules, /privacy and /recommendations: the first render
// is on the site's server, so a guest and a search engine get the whole text in the HTML; a move between the pages in
// the browser asks /bff/static-page. A failed load is a 500 on the server and «Повторить» in place.
import StaticPageView from './StaticPageView.vue'
import { loadStaticPage, type StaticPageLookup, type StaticPageSlug } from '../../api/static-pages'
import { staticNavLabel } from '../../utils/navigation'

const props = defineProps<{ slug: StaticPageSlug }>()
const { $api } = useNuxtApp()

const { data, pending, refresh } = await useAsyncData(
  `static-page:${props.slug}`,
  (): Promise<StaticPageLookup> =>
    import.meta.server
      ? loadStaticPage($api, props.slug)
      : $fetch<StaticPageLookup>('/bff/static-page', { query: { slug: props.slug } }).catch(() => ({
          status: 'error' as const,
        })),
)

const state = computed(() => {
  if (pending.value && !data.value) return 'loading' as const
  return data.value?.status === 'found' ? ('found' as const) : ('error' as const)
})
const page = computed(() => (data.value?.status === 'found' ? data.value.page : null))
const title = staticNavLabel(props.slug)

if (import.meta.server && data.value?.status !== 'found') setResponseStatus(useRequestEvent()!, 500)

useHead(() => ({ title: page.value?.title ?? title }))
</script>

<template>
  <StaticPageView :state="state" :page="page" :fallback-title="title" @retry="refresh()" />
</template>
