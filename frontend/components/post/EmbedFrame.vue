<script setup lang="ts">
// The «Эмбед» block for reading (E05-14, ADR-0140). An embed is a facade first: the service's name, the title and
// «Загрузить содержимое <сервис>», drawn by the site with nothing from the service, so a reader's browser does not
// touch the service until they press it. Then the player is a sandboxed iframe whose address was built from the
// service and the id (utils/embeds.ts). A link the allow list does not embed is a card: its title and host, a link out.
import { ref } from 'vue'
import { t } from '../../i18n'
import { embedAllow, embedSandbox } from '../../utils/embeds'

const props = defineProps<{
  /** The service's name; null for a card. */
  service: string | null
  /** The player; null for a card. */
  player: string | null
  shape: 'video' | 'post'
  url: string
  host: string
  title: string
}>()

const loaded = ref(false)
</script>

<template>
  <div
    v-if="props.player && props.service"
    class="embed-frame"
    :data-shape="props.shape"
    data-testid="embed-frame"
  >
    <iframe
      v-if="loaded"
      class="embed-frame__iframe"
      :src="props.player"
      :title="t('post.embedFrame', { service: props.service })"
      :sandbox="embedSandbox"
      :allow="embedAllow"
      allowfullscreen
      referrerpolicy="strict-origin-when-cross-origin"
      loading="lazy"
      data-testid="embed-iframe"
    />
    <div v-else class="embed-frame__facade" data-testid="embed-facade">
      <span class="embed-frame__service">{{ props.service }}</span>
      <span v-if="props.title" class="embed-frame__title" dir="auto">{{ props.title }}</span>
      <button type="button" class="embed-frame__load" data-testid="embed-load" @click="loaded = true">
        {{ t('post.embedLoad', { service: props.service }) }}
      </button>
      <span class="embed-frame__note">{{ t('post.embedPrivacy', { service: props.service }) }}</span>
      <a class="embed-frame__link" :href="props.url" target="_blank" rel="nofollow ugc noopener noreferrer">
        {{ t('post.embedOpen', { host: props.host }) }}
      </a>
    </div>
  </div>
  <a
    v-else
    class="embed-card"
    :href="props.url"
    target="_blank"
    rel="nofollow ugc noopener noreferrer"
    data-testid="embed-card"
  >
    <span class="embed-card__title" dir="auto">{{ props.title || props.url }}</span>
    <span class="embed-card__host">{{ props.host }}</span>
  </a>
</template>

<style scoped>
.embed-frame {
  position: relative;
  width: 100%;
  aspect-ratio: 16 / 9;
  overflow: hidden;
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.embed-frame[data-shape='post'] {
  aspect-ratio: auto;
  height: calc(var(--space-16) * 8);
}

.embed-frame__iframe {
  display: block;
  width: 100%;
  height: 100%;
  border: 0;
}

.embed-frame__facade {
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  gap: var(--space-2);
  height: 100%;
  padding: var(--space-4);
  text-align: center;
}

.embed-frame__service {
  font-weight: var(--font-weight-medium);
}

.embed-frame__title {
  max-width: 100%;
  overflow-wrap: anywhere;
}

.embed-frame__load {
  min-height: var(--size-touch);
  padding: var(--space-2) var(--space-4);
  border: 0;
  border-radius: var(--radius-md);
  background: var(--color-accent);
  color: var(--color-on-accent);
  font: inherit;
  cursor: pointer;
}

.embed-frame__note,
.embed-frame__link,
.embed-card__host {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.embed-card {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  padding: var(--space-3) var(--space-4);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  color: inherit;
  text-decoration: none;
}

.embed-card__title {
  font-weight: var(--font-weight-medium);
  overflow-wrap: anywhere;
}
</style>
