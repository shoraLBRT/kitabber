<script setup lang="ts">
// The page's content hydrates in a task of its own, after the shell (#689, ADR-0264): Vue hydrates a page in one task,
// and on a slow phone the shell and a post together blocked the main thread far longer than the 50 ms a task may take.
// The setup waits for the next task only while the page is being hydrated; a page opened in the site renders at once.
import { breakHydration } from '../utils/deferred-hydration'

await breakHydration(useNuxtApp().isHydrating === true)
</script>

<template>
  <slot />
</template>
