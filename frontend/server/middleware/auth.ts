// Every request learns whether the person is signed in (E18-02): event.context.auth holds the server-side session,
// so pages render the signed-in shell and the API client sends the access token from the server (plugins/api.ts).
// The account's appearance is read only by the pages that render it (plugins/theme.server.ts, ADR-0210, ADR-0230).
export default defineEventHandler(async (event) => {
  const auth = await readSession(event)
  event.context.auth = auth
  if (auth)
    event.context.readAppearance = (load) =>
      accountAppearance(useStorage(sessionStorageMount), auth.accountId, load)
})
