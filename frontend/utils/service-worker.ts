// The site's one service worker (ADR-0209): push (utils/push-worker.ts, E12-06) and the offline page
// (utils/shell-worker.ts, E17-03) in one script, because a scope has one worker. Its address and scope never change:
// push subscriptions belong to the registration, and the browsers that subscribed before update to a new script at the
// same address by themselves.
export const serviceWorkerPath = '/push-sw.js'

/** Registers the worker, or finds it registered already; it asks the person for nothing. */
export function registerServiceWorker(
  container: Pick<ServiceWorkerContainer, 'register'>,
): Promise<ServiceWorkerRegistration> {
  return container.register(serviceWorkerPath, { scope: '/' })
}
