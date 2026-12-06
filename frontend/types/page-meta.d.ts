// What a page tells the default layout through definePageMeta.
declare module '#app' {
  interface PageMeta {
    /**
     * `false` hides the phone's floating «Написать» (E07-04, docs/ui/post.md): the post page keeps the place above the
     * bottom bar for its action panel.
     */
    writeButton?: boolean
    /** `true` puts the sections of the settings in the desktop's right column (E04-08, docs/ui/settings.md). */
    settingsNav?: boolean
    /** `true` on the preview of a post (E05-23, ADR-0149): a page framed by the editor, without the cookie banner. */
    preview?: boolean
    /**
     * `true` gives the page the whole screen of a phone (E13-10, ADR-0205): below 925 px the header, the bottom bar and
     * the floating «Написать» leave, and the page brings its own «назад». A wide screen keeps the shell.
     */
    fullscreen?: boolean
  }
}

export {}
