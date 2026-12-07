// The «…» menu of a message (E13-05, FR-MSG, docs/ui/messages.md, ADR-0216): «Скопировать текст» for any message that has
// one, whoever wrote it and even when it was not sent; for the person's own kept message also «Редактировать» while the
// time to change it lasts and «Удалить» at any time. The reader's report comes with its own task, into this same list.
import { Copy, Pencil, Trash2 } from 'lucide-vue-next'
import type { ChatMessage } from '../api/messages'
import type { MenuItem } from '../types/ui'
import { t } from '../i18n'

export type MessageMenuAction = 'copy' | 'edit' | 'delete'

export interface MessageMenuItem extends MenuItem {
  id: MessageMenuAction
}

export function messageMenuItems(message: ChatMessage, own: boolean, now: number): MessageMenuItem[] {
  const items: MessageMenuItem[] = message.text
    ? [{ id: 'copy', label: t('messages.actions.copy'), icon: Copy }]
    : []
  if (!own || message.state) return items
  if (Date.parse(message.editableUntil) > now)
    items.push({ id: 'edit', label: t('actions.edit'), icon: Pencil })
  items.push({ id: 'delete', label: t('actions.delete'), icon: Trash2, danger: true })
  return items
}
