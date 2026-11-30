// How «Пользователи» (#167) names roles, statuses and moments in Russian.

export const roleNames: Record<string, string> = {
  moderator: 'Модератор платформы',
  editor: 'Редакция',
  admin: 'Администратор',
}

export const statusNames: Record<string, string> = {
  active: 'Активен',
  pending: 'Ждёт подтверждения почты',
}

const time = new Intl.DateTimeFormat('ru-RU', {
  dateStyle: 'short',
  timeStyle: 'short',
  timeZone: 'Europe/Moscow',
})

/** A moment as the panel shows it, in Moscow time. */
export const when = (value: string) => time.format(new Date(value))

/** The name of the account as a list shows it: its name, its nickname, or its short id. */
export function displayName(item: {
  id: string
  profile?: { name?: string | null; nickname?: string | null } | null
}): string {
  return item.profile?.name || (item.profile?.nickname ? `@${item.profile.nickname}` : item.id.slice(0, 8))
}
