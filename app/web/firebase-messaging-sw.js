// Background push for web builds. Firebase Messaging registers this file when the app asks for a
// token; it shows notifications while no tab of the app is in front.
// Needs web/firebase-config.js (copy firebase-config.example.js) with the same values as the
// FIREBASE_* --dart-define settings. Without it push stays off and nothing else changes.

// Before Firebase's own handler: a click focuses an open tab of the app, or opens it.
self.addEventListener('notificationclick', (event) => {
  event.notification.close();
  event.waitUntil(
    clients.matchAll({ type: 'window', includeUncontrolled: true }).then((tabs) => {
      const tab = tabs.find((c) => c.url.startsWith(self.location.origin));
      return tab ? tab.focus() : clients.openWindow(new URL('./', self.location.href).href);
    }),
  );
});

try {
  importScripts('firebase-config.js');
  // Matches the Firebase JS SDK that firebase_core_web loads (supportedFirebaseJsSdkVersion).
  importScripts(
    'https://www.gstatic.com/firebasejs/13.1.0/firebase-app-compat.js',
    'https://www.gstatic.com/firebasejs/13.1.0/firebase-messaging-compat.js',
  );
  firebase.initializeApp(self.firebaseConfig);
  firebase.messaging(); // shows each message's notification title and body
} catch (e) {
  console.warn('Push is not configured for this web build', e);
}
