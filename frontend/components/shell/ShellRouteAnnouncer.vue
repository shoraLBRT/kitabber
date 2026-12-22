<script setup lang="ts">
// What a browser does by itself when it loads a page and an app has to do when it changes one in place (E02-11, WCAG
// 2.4.3 and 4.1.3). After a move to another path the title of the new page is said politely to a screen reader, and
// the focus goes to the content if the link that had it is gone with the old page: otherwise Tab goes on from nowhere.
// A focus the new page has set (the editor, a form) or that stayed on the menu is left alone; so is an address with a
// fragment, which the page scrolls to itself. A change of the query (a filter, a tab) is not a new page.
// A page drawn before its data (a post, a blog) has its own title only when the data comes, at any time after the move:
// the title is followed until the next move, and said again when it changes (#604).
import { onBeforeUnmount, onMounted, ref } from 'vue'

const said = ref('')
const nuxtApp = useNuxtApp()
const router = useRouter()

let moved: { hash: string } | null = null
let timer: ReturnType<typeof setTimeout> | undefined
let titles: MutationObserver | undefined
const stop: (() => void)[] = []

function say() {
  said.value = document.title
}

onMounted(() => {
  titles = new MutationObserver(say)
  stop.push(
    router.afterEach((to, from, failure) => {
      if (failure) return
      // A title that changes with the query is not said.
      titles?.disconnect()
      if (to.path === from.path) return
      clearTimeout(timer)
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
        say()
        titles?.observe(document.head, { childList: true, characterData: true, subtree: true })
        if (!hash && (!document.activeElement || document.activeElement === document.body))
          document.getElementById('content')?.focus({ preventScroll: true })
      }, 100)
    }),
  )
})

onBeforeUnmount(() => {
  clearTimeout(timer)
  titles?.disconnect()
  stop.forEach((off) => off())
})
</script>

<template>
  <span class="visually-hidden" aria-live="polite" data-testid="route-announcer">{{ said }}</span>
</template>
