<script setup lang="ts">
// What a browser does by itself when it loads a page and an app has to do when it changes one in place (E02-11, WCAG
// 2.4.3 and 4.1.3). After a move to another path the title of the new page is said politely to a screen reader, and
// the focus goes to the content if the link that had it is gone with the old page: otherwise Tab goes on from nowhere.
// A focus the new page has set (the editor, a form) or that stayed on the menu is left alone; so is an address with a
// fragment, which the page scrolls to itself. A change of the query (a filter, a tab) is not a new page.
import { onBeforeUnmount, onMounted, ref } from 'vue'

const said = ref('')
const nuxtApp = useNuxtApp()
const router = useRouter()

let moved: { hash: string } | null = null
let timer: ReturnType<typeof setTimeout> | undefined
const stop: (() => void)[] = []

onMounted(() => {
  stop.push(
    router.afterEach((to, from, failure) => {
      if (failure || to.path === from.path) return
      moved = { hash: to.hash }
      said.value = ''
    }),
    nuxtApp.hook('page:finish', () => {
      if (!moved) return
      const { hash } = moved
      moved = null
      clearTimeout(timer)
      // The head of the new page is written just after its content.
      timer = setTimeout(() => {
        said.value = document.title
        if (!hash && (!document.activeElement || document.activeElement === document.body))
          document.getElementById('content')?.focus({ preventScroll: true })
      }, 100)
    }),
  )
})

onBeforeUnmount(() => {
  clearTimeout(timer)
  stop.forEach((off) => off())
})
</script>

<template>
  <span class="visually-hidden" aria-live="polite" data-testid="route-announcer">{{ said }}</span>
</template>
