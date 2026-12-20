// Navigation of the shell (E02-05 desktop, E02-06 phone; docs/spec.md section 5, docs/ui/README.md). One place for
// every menu item and address: the left menu, the header, the bottom bar and the "Меню" screen all read it.
// Addresses are a proposal awaiting the owner's confirmation (docs/ui/README.md): the spec does not set them, so
// they live here and nowhere else.
import type { Component } from 'vue'
import {
  Bell,
  Bookmark,
  Clock,
  FileText,
  Flame,
  History,
  Menu,
  MessageCircle,
  Newspaper,
  Rss,
  Settings,
  Trophy,
  User,
  Users,
} from 'lucide-vue-next'
import { t } from '../i18n'

export interface NavItem {
  id: string
  label: string
  to: string
  icon?: Component
  /** Other paths that show the same screen, e.g. "/" is the default feed. */
  aliases?: string[]
  /** Sections of other paths whose pages belong to the item, e.g. the tops of a period (/top/week) to «Популярное». */
  sections?: string[]
}

/** The top of a period (/top/<period>, ADR-0104, ADR-0224) is a part of «Популярное». */
const topSection = '/top'

/** Main menu of the left column, in the order of docs/spec.md section 5. */
export const mainNav: NavItem[] = [
  {
    id: 'popular',
    label: t('nav.popular'),
    to: '/popular',
    icon: Flame,
    aliases: ['/'],
    sections: [topSection],
  },
  { id: 'new', label: t('nav.new'), to: '/new', icon: Clock },
  { id: 'my', label: t('nav.my'), to: '/my', icon: Newspaper },
  { id: 'messages', label: t('nav.messages'), to: '/messages', icon: MessageCircle },
  { id: 'rating', label: t('nav.rating'), to: '/rating', icon: Trophy },
]

/** The cookie choice (E02-13, ADR-0066): open to guests, so it is a service link and not an account item. */
export const cookieSettingsPath = '/settings/cookies'

/**
 * The static pages (E15-15, ADR-0178), each at `/<slug>` as the API names it: in the menu (the left column, the phone's
 * «Меню» screen) and in the footer of the right column.
 */
export const staticNav: NavItem[] = [
  { id: 'about', label: t('nav.about'), to: '/about' },
  { id: 'rules', label: t('nav.rules'), to: '/rules' },
  { id: 'privacy', label: t('nav.privacy'), to: '/privacy' },
  { id: 'recommendations', label: t('nav.recommendations'), to: '/recommendations' },
]

/** The menu's name of a static page. */
export function staticNavLabel(slug: string): string {
  return staticNav.find((item) => item.id === slug)?.label ?? ''
}

/** Service links at the bottom of the left column. */
export const serviceNav: NavItem[] = [
  ...staticNav,
  { id: 'cookies', label: t('nav.cookies'), to: cookieSettingsPath },
]

/** The settings list (E04-08): on a phone it is the first screen, a section opens as a screen of its own. */
export const settingsPath = '/settings'

/**
 * The sections of the settings (E04-08, docs/ui/settings.md, ADR-0070), each at an address of its own; the desktop
 * shows them in the right column, the phone as the list of /settings.
 */
export const settingsNav: NavItem[] = [
  { id: 'blog', label: t('settings.blogSection'), to: '/settings/blog' },
  { id: 'feeds', label: t('settings.feeds'), to: '/settings/feeds' },
  { id: 'general', label: t('settings.general'), to: '/settings/general' },
  { id: 'notifications', label: t('settings.notifications'), to: '/settings/notifications' },
  { id: 'privacy', label: t('settings.privacy'), to: '/settings/privacy' },
  { id: 'account', label: t('settings.account'), to: '/settings/account' },
  { id: 'cookies', label: t('nav.cookies'), to: cookieSettingsPath },
]

/** Address of the full topic list ("Показать все"). */
export const topicsPath = '/topics'

/** Address of the form of a new topic (E11-11, ADR-0084). */
export const newTopicPath = '/topics/new'

/** Addresses of the header actions; on phones they move to the floating button and the "Меню" screen. */
export const writePath = '/write'
// Sign-in starts on the Nuxt server (E18-02): a server route, not a page, so links to it leave the app router.
export const loginPath = '/auth/sign-in'
/** The sign-in that comes back to `returnTo`, a path of this site; the server checks it (safeReturnTo). */
export function signInPath(returnTo: string): string {
  return `${loginPath}?returnTo=${encodeURIComponent(returnTo)}`
}
/** The pages with the form itself, where the provider sends a person without a session (ADR-0018, ADR-0032). */
export function isSignInPage(path: string): boolean {
  return /^\/(login|register)\/*$/.test(path)
}
export const notificationsPath = '/notifications'
/** Address of the phone "Меню" screen, which replaces the left column below breakpoint.md. */
export const menuPath = '/menu'

const byId = (id: string): NavItem => mainNav.find((item) => item.id === id)!

/** The feeds, the tabs under the header of the phone shell (E08-04b, ADR-0224): the same items as in the left menu. */
export const feedNav: NavItem[] = [byId('popular'), byId('new'), byId('my')]

/** The feed a path shows, or undefined outside the feeds; the top of a period is «Популярное» (its `sections`). */
export function currentFeed(path: string): NavItem | undefined {
  return feedNav.find((item) => isActive(item, path))
}

/**
 * Bottom bar of the phone shell (docs/spec.md section 5): "Лента", "Рейтинг", "Уведомления", "Сообщения", "Меню".
 * "Лента" stands for all three feeds, which switch by tabs under the header on phones.
 */
export const tabBarNav: NavItem[] = [
  {
    id: 'feed',
    label: t('nav.feed'),
    to: '/',
    icon: Rss,
    aliases: ['/popular', '/new', '/my'],
    sections: [topSection],
  },
  byId('rating'),
  { id: 'notifications', label: t('nav.notifications'), to: notificationsPath, icon: Bell },
  byId('messages'),
  { id: 'menu', label: t('nav.menu'), to: menuPath, icon: Menu },
]

/**
 * Account items of the header's avatar menu and of the "Меню" screen. "Коллекция" and "подписка" are not shown
 * until they have an FR, donations never (docs/ui/README.md).
 */
export const accountNav: NavItem[] = [
  { id: 'profile', label: t('nav.profile'), to: '/profile', icon: User },
  { id: 'drafts', label: t('nav.drafts'), to: '/drafts', icon: FileText },
  { id: 'bookmarks', label: t('nav.bookmarks'), to: '/bookmarks', icon: Bookmark },
  { id: 'subscriptions', label: t('nav.subscriptions'), to: '/subscriptions', icon: Users },
  { id: 'viewed', label: t('nav.viewed'), to: '/viewed', icon: History },
  { id: 'settings', label: t('nav.settings'), to: '/settings', icon: Settings },
]

/** Whether the item is the current screen: its own screen or a page below one of its sections. */
export function isActive(item: NavItem, path: string): boolean {
  if (isOwnScreen(item, path)) return true
  const clean = path.length > 1 ? path.replace(/\/+$/, '') : path
  return item.sections?.some((section) => clean.startsWith(`${section}/`)) ?? false
}

/**
 * Whether the path is the item's own screen: its path, an alias, or a page below it, not a page of its sections. A tap
 * on the current tab scrolls its own screen to the top; from a section (the top of a period) it leads to the screen.
 */
export function isOwnScreen(item: NavItem, path: string): boolean {
  const clean = path.length > 1 ? path.replace(/\/+$/, '') : path
  if (clean === item.to || item.aliases?.includes(clean)) return true
  return item.to !== '/' && clean.startsWith(`${item.to}/`)
}
