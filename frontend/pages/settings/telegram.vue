<script setup lang="ts">
// The Telegram channels of the own blog (E19-20, FR-TG-1, FR-TG-2, docs/ui/settings.md) at /settings/telegram, opened
// from the blog settings: linking a channel by a one-time code and carrying its history over (ChannelWizard). Every call
// goes through the site's server with the person's access token (server/routes/bff/telegram-channels*, ADR-0018). A guest
// signs in first and comes back here.
import ChannelWizard from '~/components/telegram/ChannelWizard.vue'
import { telegramChannelsApi } from '~/api/telegram-channels'
import { t } from '../../i18n'

const signIn = '/auth/sign-in?returnTo=/settings/telegram'
definePageMeta({ settingsNav: true })
useHead({ title: t('telegram.title') })

const account = useAccount()
if (!account.value.signedIn) await navigateTo(signIn, { external: true })

const api = telegramChannelsApi()
const { data: topics } = useTopics()
const bot = String(useRuntimeConfig().public.telegramBot ?? '')

function onUnauthorized() {
  window.location.assign(signIn)
}
</script>

<template>
  <section class="settings" aria-labelledby="settings-title">
    <header class="settings__header">
      <NuxtLink to="/settings/blog" class="settings__back" :aria-label="t('settings.blogSection')"
        >←</NuxtLink
      >
      <h1 id="settings-title" class="settings__title">{{ t('telegram.title') }}</h1>
    </header>
    <div class="settings__card">
      <ChannelWizard :api="api" :bot="bot" :topics="topics" @unauthorized="onUnauthorized" />
    </div>
  </section>
</template>

<style scoped>
.settings {
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
  min-width: 0;
}

.settings__header {
  display: flex;
  align-items: center;
  gap: var(--space-2);
}

.settings__back {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  min-width: var(--size-touch);
  min-height: var(--size-touch);
  color: var(--color-text);
  font-size: var(--font-size-xl);
  text-decoration: none;
}

.settings__title {
  margin: 0;
  overflow-wrap: anywhere;
  font-size: var(--font-size-2xl);
  font-weight: var(--font-weight-bold);
}

.settings__card {
  display: flex;
  flex-direction: column;
  gap: var(--space-5);
  padding: var(--space-5);
  border-radius: var(--radius-lg);
  background: var(--color-surface);
}

@media (max-width: 639px) {
  .settings__card {
    padding: var(--space-4);
  }
}

/* The page has no side margins on a phone: what stands outside the cards keeps its own. */
@media (max-width: 639px) {
  .settings__header {
    padding: 0 var(--space-2);
  }

  .settings__title:first-child {
    padding: 0 var(--space-2);
  }
}
</style>
