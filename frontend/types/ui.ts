// Shared prop types of the UI components (E02-04, ADR-0013).
import type { Component } from 'vue'

export interface MenuItem {
  id: string
  label: string
  icon?: Component
  danger?: boolean
  disabled?: boolean
}

export interface TabItem {
  id: string
  label: string
  disabled?: boolean
}

/**
 * What stands in for a picture until it arrives (E06-03, ADR-0067): the dominant colour and a tiny version of the whole
 * picture as a data: link, computed by the server at upload.
 */
export interface ImagePreview {
  color: string
  image: string
}

/** One width of a responsive picture (ADR-0040): a link and the width in pixels it asks for, a srcset candidate. */
export interface ImageSource {
  url: string
  width: number
}

/** A picture shown by the full-screen viewer (E06-05, ADR-0134): its sources, its stand-in, its size and alt text. */
export interface ViewerPicture {
  sources: readonly ImageSource[]
  preview?: ImagePreview | null
  width: number
  height: number
  alt: string
}
