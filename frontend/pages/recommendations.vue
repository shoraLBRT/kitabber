<script setup lang="ts">
// The rules of recommendations (E15-15, FR-MOD, ADR-0178): a static page whose text the administration edits in the
// admin panel.
import StaticPageScreen from '~/components/static/StaticPageScreen.vue'
</script>

<template>
  <StaticPageScreen slug="recommendations" />
</template>
