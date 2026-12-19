// What the signed-in account may open in the panel (#160, ADR-0170). The rights come from GET /api/v1/account/roles
// (ADR-0168): the panel shows a section only to an account with one of its rights, and an account with none of them
// sees «Нет доступа». The API checks every right again on each request; this only decides what is shown.

export type SectionId =
  | 'moderation'
  | 'review'
  | 'appeals'
  | 'warnings'
  | 'antispam'
  | 'users'
  | 'topics'
  | 'dictionaries'
  | 'achievements'
  | 'pages'
  | 'legal'
  | 'editorial'
  | 'journal'
  | 'metrics'

export interface Section {
  id: SectionId
  title: string
  /** Any one of these rights opens the section. */
  permissions: readonly string[]
  /** The issue that fills a placeholder section in; absent for a working one. */
  issue?: number
}

export const sections: readonly Section[] = [
  {
    id: 'moderation',
    title: 'Модерация',
    permissions: [
      'reports.handle',
      'posts.unpublish',
      'posts.delete',
      'feeds.exclude',
      'posts.warn',
      'accounts.ban',
    ],
    // E15-03 the report queue.
    issue: 161,
  },
  // The antispam's review queue and its lists (#537, ADR-0175); the lists are an admin's.
  { id: 'review', title: 'Проверка', permissions: ['review.queue'] },
  // The appeals of moderators' decisions (#180, ADR-0192): another moderator than the one who decided rules on them.
  { id: 'appeals', title: 'Обжалования', permissions: ['reports.handle'] },
  // The moderation warnings over posts (#187, ADR-0198): a platform moderator's explanation above a post on the site.
  { id: 'warnings', title: 'Предупреждения', permissions: ['posts.warn'] },
  { id: 'antispam', title: 'Антиспам', permissions: ['antispam.manage'] },
  // The users with their card, roles and bans (#167, ADR-0174); roles are granted on the card.
  { id: 'users', title: 'Пользователи', permissions: ['accounts.view', 'roles.manage'] },
  // The topics and the directories (#168, ADR-0176): an admin's.
  { id: 'topics', title: 'Темы', permissions: ['topics.manage'] },
  { id: 'dictionaries', title: 'Справочники', permissions: ['dictionaries.manage'] },
  // The rules of the achievements (#686, ADR-0260): an admin's.
  { id: 'achievements', title: 'Ачивки', permissions: ['achievements.manage'] },
  // The static pages of the site with their history (#169, ADR-0178): an admin's, under the platform's settings.
  { id: 'pages', title: 'Страницы', permissions: ['settings.manage'] },
  // Posts blocked on a request of an authority, with the ground (#179, ADR-0191): an admin's.
  { id: 'legal', title: 'Требования закона', permissions: ['posts.legal.block'] },
  // The materials of the platform and the pin on the main feeds (#183, ADR-0194): the editorial staff's.
  { id: 'editorial', title: 'Редакция', permissions: ['editorial.publish', 'home.pin'] },
  { id: 'journal', title: 'Журнал', permissions: ['audit.read'] },
  // The platform's metrics over a period (#188, ADR-0199): registrations, posts, review load, reaction time; an admin's.
  { id: 'metrics', title: 'Метрики', permissions: ['metrics.view'] },
]

/** The sections the rights open, in the order of the navigation. */
export function visibleSections(permissions: readonly string[]): Section[] {
  const granted = new Set(permissions)
  return sections.filter((section) => section.permissions.some((p) => granted.has(p)))
}

/** Whether the rights open the panel at all: at least one section. */
export function hasPanelAccess(permissions: readonly string[]): boolean {
  return visibleSections(permissions).length > 0
}

/**
 * The section a location hash (#journal, or #users/<id> for a user card) names, if the rights open it; else the first
 * one they open.
 */
export function sectionFor(hash: string, permissions: readonly string[]): Section | undefined {
  const visible = visibleSections(permissions)
  const [id] = hash.split('/')
  return visible.find((s) => `#${s.id}` === id) ?? visible[0]
}

/** The account a #users/<id> hash opens the card of. */
export function accountFor(hash: string): string | null {
  const match = /^#users\/([0-9a-f-]{36})$/i.exec(hash)
  return match?.[1] ?? null
}

/** The hash that opens the card of an account in «Пользователи». */
export const userCardHash = (accountId: string) => `#users/${accountId}`

const roleTitles: Record<string, string> = {
  moderator: 'Модератор платформы',
  editor: 'Редакция',
  admin: 'Администратор',
}

/** The highest role of the account as the header shows it (the API lists roles lowest first). */
export function roleTitle(roles: readonly string[]): string {
  const top = roles.at(-1)
  return top ? (roleTitles[top] ?? top) : 'Пользователь'
}
