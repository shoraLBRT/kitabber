<script setup lang="ts">
// «Подписаться» / «Вы подписаны» of the topic or blog of a post (E11-03a, FR-SUB, ADR-0227): on a feed card (quiet,
// without a fill) and in the post's header. Its name says which blog it is about. None on the reader's own blog. Until a
// signed-in person's mark is read the button keeps its place unseen, so it does not change under the hand.
import { computed } from 'vue'
import UiButton from '../ui/UiButton.vue'
import { blogTitle } from '../../api/profiles'
import type { FeedBlog } from '../../api/feeds'
import type { BlogSubscriptions } from '../../composables/useBlogSubscriptions'
import { t } from '../../i18n'

const props = defineProps<{
  blog: Pick<FeedBlog, 'id' | 'name' | 'nickname'>
  subscriptions: BlogSubscriptions
  quiet?: boolean
}>()

const mark = computed(() => props.subscriptions.of(props.blog.id))
const subscribed = computed(() => mark.value?.subscribed === true)
const offered = computed(() => mark.value === null || mark.value.subscribed || mark.value.canSubscribe)
const label = computed(() =>
  t(subscribed.value ? 'subscription.subscribedTo' : 'subscription.subscribeTo', {
    name: blogTitle(props.blog),
  }),
)
const variant = computed(() => (props.quiet ? 'ghost' : subscribed.value ? 'secondary' : 'primary'))
</script>

<template>
  <UiButton
    v-if="offered"
    :class="[
      'subscribe',
      {
        'subscribe--quiet': quiet,
        'subscribe--on': subscribed,
        'subscribe--unknown': mark === null,
      },
    ]"
    :variant="variant"
    size="sm"
    :aria-pressed="subscribed ? 'true' : 'false'"
    :aria-label="label"
    :title="label"
    :busy="subscriptions.isBusy(blog.id)"
    @click="subscriptions.toggle(blog.id)"
  >
    {{ subscribed ? t('subscription.subscribed') : t('subscription.subscribe') }}
  </UiButton>
</template>

<style scoped>
.subscribe {
  flex: none;
}

.subscribe.subscribe--quiet {
  color: var(--color-accent);
}

.subscribe.subscribe--quiet.subscribe--on {
  color: var(--color-muted);
}

.subscribe--unknown {
  visibility: hidden;
}
</style>
