<script setup lang="ts">
// Left menu of the desktop shell (E02-05, docs/spec.md section 5): feeds, messages, rating, the topic list with
// "Показать все", service links and the colour theme switch. The current screen is marked with aria-current. An item
// with something unread carries its counter («99+» above 99), such as «Сообщения» (E13-02, ADR-0202).
import { isActive, mainNav, newTopicPath, serviceNav, topicsPath, type NavItem } from '../../utils/navigation'
import ShellThemeSwitch from './ShellThemeSwitch.vue'
import { t } from '../../i18n'

const props = withDefaults(
  defineProps<{
    /** Path of the current route. */
    currentPath: string
    /** The menu's topics: the person's subscribed ones or the popular ones (E11-02, ADR-0088); empty while they load. */
    topics?: NavItem[]
    /** Unread counters by item id, e.g. { messages: 3 }. */
    counts?: Partial<Record<string, number>>
  }>(),
  { topics: () => [], counts: () => ({}) },
)

const countOf = (item: NavItem) => props.counts[item.id] ?? 0
const badge = (count: number) => (count > 99 ? '99+' : String(count))
</script>

<template>
  <nav class="shell-nav" :aria-label="t('shell.mainNav')" data-testid="shell-nav">
    <ul class="shell-nav__list">
      <li v-for="item in mainNav" :key="item.id">
        <NuxtLink
          :to="item.to"
          class="shell-nav__link"
          :aria-current="isActive(item, currentPath) ? 'page' : undefined"
          :data-nav="item.id"
        >
          <component :is="item.icon" class="shell-nav__icon" aria-hidden="true" />
          {{ item.label }}
          <span
            v-if="countOf(item) > 0"
            class="shell-nav__badge"
            aria-hidden="true"
            data-testid="nav-badge"
            >{{ badge(countOf(item)) }}</span
          >
          <span v-if="countOf(item) > 0" class="visually-hidden">{{
            t('shell.unread', { count: countOf(item) })
          }}</span>
        </NuxtLink>
      </li>
    </ul>

    <section class="shell-nav__section" aria-labelledby="shell-nav-topics">
      <h2 id="shell-nav-topics" class="shell-nav__heading">{{ t('common.topics') }}</h2>
      <ul v-if="topics.length" class="shell-nav__list">
        <li v-for="topic in topics" :key="topic.id">
          <NuxtLink
            :to="topic.to"
            class="shell-nav__link"
            :aria-current="isActive(topic, currentPath) ? 'page' : undefined"
          >
            {{ topic.label }}
          </NuxtLink>
        </li>
      </ul>
      <NuxtLink :to="topicsPath" class="shell-nav__more" data-nav="topics">{{
        t('common.showAll')
      }}</NuxtLink>
      <NuxtLink :to="newTopicPath" class="shell-nav__more" data-nav="new-topic">{{
        t('topicCreate.create')
      }}</NuxtLink>
    </section>

    <ul class="shell-nav__service">
      <li v-for="item in serviceNav" :key="item.id">
        <NuxtLink
          :to="item.to"
          class="shell-nav__service-link"
          :aria-current="isActive(item, currentPath) ? 'page' : undefined"
          :data-nav="item.id"
        >
          {{ item.label }}
        </NuxtLink>
      </li>
    </ul>

    <ShellThemeSwitch />
  </nav>
</template>

<style scoped>
.shell-nav {
  display: flex;
  flex-direction: column;
  gap: var(--space-6);
}

.shell-nav__list,
.shell-nav__service {
  margin: 0;
  padding: 0;
  list-style: none;
}

.shell-nav__link {
  display: flex;
  align-items: center;
  gap: var(--space-3);
  padding: var(--space-2) var(--space-3);
  border-radius: var(--radius-md);
  color: var(--color-text);
  font-weight: var(--font-weight-medium);
  overflow-wrap: anywhere;
  text-decoration: none;
}

.shell-nav__badge {
  min-width: var(--space-5);
  box-sizing: border-box;
  margin-left: auto;
  padding: 0 var(--space-1);
  border-radius: var(--radius-full);
  background: var(--color-accent);
  color: var(--color-on-accent);
  font-size: var(--font-size-xs);
  line-height: var(--line-height-normal);
  text-align: center;
}

.shell-nav__link:hover {
  background: var(--color-surface-subtle);
  color: var(--color-text);
}

.shell-nav__link[aria-current='page'] {
  background: var(--color-surface);
  color: var(--color-accent);
}

.shell-nav__icon {
  flex: none;
  width: var(--size-icon-md);
  height: var(--size-icon-md);
}

.shell-nav__section {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
}

.shell-nav__heading {
  margin: 0;
  padding: 0 var(--space-3);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
  font-weight: var(--font-weight-medium);
}

.shell-nav__more {
  padding: var(--space-2) var(--space-3);
  font-size: var(--font-size-sm);
}

.shell-nav__service {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2) var(--space-4);
  padding: 0 var(--space-3);
  font-size: var(--font-size-sm);
}

.shell-nav__service-link {
  color: var(--color-muted);
  text-decoration: none;
}

.shell-nav__service-link:hover,
.shell-nav__service-link[aria-current='page'] {
  color: var(--color-text);
}

.shell-nav > :deep(.theme-switch) {
  padding: 0 var(--space-3);
}
</style>
