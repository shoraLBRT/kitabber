<script setup lang="ts">
// The shell of the panel (#160): the header with the account and the sign-out, the navigation of the sections the
// account's rights open, and the open section. On a phone the navigation is a row of tabs above the section.
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import {
  Award,
  BookOpen,
  ChartColumn,
  ClipboardCheck,
  FileText,
  Hash,
  Landmark,
  LogOut,
  Scale,
  ScrollText,
  ShieldAlert,
  Newspaper,
  ShieldBan,
  TriangleAlert,
  Users,
} from 'lucide-vue-next'
import BrandLogo from './BrandLogo.vue'
import AchievementsSection from './AchievementsSection.vue'
import AntispamSection from './AntispamSection.vue'
import DictionariesSection from './DictionariesSection.vue'
import PagesSection from './PagesSection.vue'
import TopicsSection from './TopicsSection.vue'
import JournalSection from './JournalSection.vue'
import MetricsSection from './MetricsSection.vue'
import LegalBlocksSection from './LegalBlocksSection.vue'
import EditorialSection from './EditorialSection.vue'
import WarningsSection from './WarningsSection.vue'
import ReviewSection from './ReviewSection.vue'
import AppealsSection from './AppealsSection.vue'
import UsersSection from './UsersSection.vue'
import type { ApiClient } from '../api/client'
import { accountFor, roleTitle, sectionFor, visibleSections, type SectionId } from '../access'

const props = defineProps<{
  api: ApiClient
  roles: string[]
  permissions: string[]
  busy?: boolean
}>()
defineEmits<{ 'sign-out': [] }>()

const icons = {
  moderation: ShieldAlert,
  review: ClipboardCheck,
  appeals: Scale,
  warnings: TriangleAlert,
  antispam: ShieldBan,
  users: Users,
  topics: Hash,
  dictionaries: BookOpen,
  achievements: Award,
  pages: FileText,
  legal: Landmark,
  editorial: Newspaper,
  journal: ScrollText,
  metrics: ChartColumn,
} satisfies Record<SectionId, unknown>
const nav = computed(() => visibleSections(props.permissions))
const hash = ref(window.location.hash)
const current = computed(() => sectionFor(hash.value, props.permissions))
const account = computed(() => accountFor(hash.value))
const onHash = () => (hash.value = window.location.hash)
onMounted(() => window.addEventListener('hashchange', onHash))

// On a phone the sections are one line that scrolls sideways: the current one is brought into it.
const menu = ref<HTMLElement>()
function showCurrent() {
  const link = menu.value?.querySelector<HTMLElement>('[aria-current]')
  if (!menu.value || !link) return
  menu.value.scrollLeft = link.offsetLeft - (menu.value.clientWidth - link.offsetWidth) / 2
}
onMounted(showCurrent)
watch(current, showCurrent, { flush: 'post' })
onBeforeUnmount(() => window.removeEventListener('hashchange', onHash))
</script>

<template>
  <div class="shell">
    <header class="shell__header">
      <BrandLogo />
      <div class="shell__account">
        <span class="shell__role" data-testid="account-role">{{ roleTitle(roles) }}</span>
        <button type="button" class="shell__sign-out" :disabled="busy" @click="$emit('sign-out')">
          <LogOut :size="16" aria-hidden="true" />
          Выйти
        </button>
      </div>
    </header>
    <nav ref="menu" class="shell__nav" aria-label="Разделы">
      <a
        v-for="section in nav"
        :key="section.id"
        class="shell__link"
        :href="`#${section.id}`"
        :aria-current="section.id === current?.id ? 'page' : undefined"
      >
        <component :is="icons[section.id]" :size="18" aria-hidden="true" />
        {{ section.title }}
      </a>
    </nav>
    <main v-if="current" class="shell__main">
      <h1 class="shell__title">{{ current.title }}</h1>
      <JournalSection v-if="current.id === 'journal'" :api="api" />
      <UsersSection
        v-else-if="current.id === 'users'"
        :api="api"
        :permissions="permissions"
        :account-id="account"
      />
      <ReviewSection v-else-if="current.id === 'review'" :api="api" :permissions="permissions" />
      <AppealsSection v-else-if="current.id === 'appeals'" :api="api" />
      <AntispamSection v-else-if="current.id === 'antispam'" :api="api" />
      <TopicsSection v-else-if="current.id === 'topics'" :api="api" />
      <DictionariesSection v-else-if="current.id === 'dictionaries'" :api="api" />
      <AchievementsSection v-else-if="current.id === 'achievements'" :api="api" />
      <PagesSection v-else-if="current.id === 'pages'" :api="api" />
      <LegalBlocksSection v-else-if="current.id === 'legal'" :api="api" />
      <EditorialSection v-else-if="current.id === 'editorial'" :api="api" />
      <WarningsSection v-else-if="current.id === 'warnings'" :api="api" />
      <MetricsSection v-else-if="current.id === 'metrics'" :api="api" />
      <p v-else class="shell__placeholder" :data-issue="current.issue">
        Раздел появится в следующих версиях панели.
      </p>
    </main>
  </div>
</template>

<style scoped>
.shell {
  display: grid;
  grid-template-areas:
    'header header'
    'nav main';
  grid-template-rows: auto 1fr;
  grid-template-columns: var(--size-menu) minmax(0, 1fr);
  min-height: 100vh;
}

.shell__header {
  display: flex;
  grid-area: header;
  gap: var(--space-4);
  align-items: center;
  justify-content: space-between;
  padding: var(--space-3) var(--space-4);
  border-bottom: var(--size-border) solid var(--color-border);
  background: var(--color-surface);
}

.shell__account {
  display: flex;
  gap: var(--space-3);
  align-items: center;
  min-width: 0;
}

.shell__role {
  overflow: hidden;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.shell__sign-out {
  display: inline-flex;
  flex: none;
  gap: var(--space-2);
  align-items: center;
  min-height: var(--size-touch);
  padding: 0 var(--space-3);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: transparent;
  color: var(--color-text);
  font: inherit;
  cursor: pointer;
}

.shell__nav {
  position: relative;
  display: flex;
  flex-direction: column;
  grid-area: nav;
  gap: var(--space-1);
  padding: var(--space-4) var(--space-3);
  border-right: var(--size-border) solid var(--color-border);
}

.shell__link {
  display: flex;
  gap: var(--space-3);
  align-items: center;
  min-height: var(--size-touch);
  padding: 0 var(--space-3);
  border-radius: var(--radius-md);
  color: var(--color-text);
  text-decoration: none;
}

.shell__link:hover {
  background: var(--color-surface-subtle);
}

.shell__link[aria-current='page'] {
  background: var(--color-surface-subtle);
  font-weight: var(--font-weight-medium);
}

.shell__main {
  grid-area: main;
  min-width: 0;
  padding: var(--space-6);
}

.shell__title {
  margin: 0 0 var(--space-5);
  font-size: var(--font-size-2xl);
  line-height: var(--line-height-tight);
}

.shell__placeholder {
  color: var(--color-muted);
}

@media (width < 768px) {
  .shell {
    grid-template-areas:
      'header'
      'nav'
      'main';
    grid-template-columns: minmax(0, 1fr);
    grid-template-rows: auto auto 1fr;
  }

  .shell__nav {
    flex-direction: row;
    padding: var(--space-2) var(--space-3);
    overflow-x: auto;
    border-right: 0;
    border-bottom: var(--size-border) solid var(--color-border);
  }

  .shell__link {
    flex: none;
  }

  .shell__main {
    padding: var(--space-4);
  }
}
</style>
