<script setup lang="ts">
// The feed «Популярное» at its own address (E08-05a, FR-FEED, docs/ui/feed.md): the menu leads here, and here it is shown
// whatever the person's home feed is (ADR-0110). Guests and search engines see the same at `/`, the canonical one
// (utils/indexing.ts, ADR-0222).
import PopularFeed from '~/components/feed/PopularFeed.vue'
import { t } from '../i18n'

useHead({ title: t('nav.popular') })
</script>

<template>
  <PopularFeed name="popular" />
</template>
