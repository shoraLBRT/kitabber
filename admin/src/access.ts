// What the signed-in account may open in the panel (#160, ADR-0170). The rights come from GET /api/v1/account/roles
// (ADR-0168): the panel shows a section only to an account with one of its rights, and an account with none of them
// sees «Нет доступа». The API checks every right again on each request; this only decides what is shown.

export type SectionId = 'moderation' | 'users' | 'journal'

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
      'review.queue',
      'posts.unpublish',
      'posts.delete',
      'feeds.exclude',
      'posts.warn',
      'accounts.ban',
    ],
    // E15-03 the report queue, E15-20 the review queue.
    issue: 161,
  },
  // The users with their card, roles and bans (#167, ADR-0174); roles are granted on the card.
  { id: 'users', title: 'Пользователи', permissions: ['accounts.view', 'roles.manage'] },
  { id: 'journal', title: 'Журнал', permissions: ['audit.read'] },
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

/** The section a location hash (#journal) names, if the rights open it; else the first one they open. */
export function sectionFor(hash: string, permissions: readonly string[]): Section | undefined {
  const visible = visibleSections(permissions)
  return visible.find((s) => `#${s.id}` === hash) ?? visible[0]
}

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
