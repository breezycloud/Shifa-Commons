# Video consults: built-in or Daily

Video consults can run on either of two services. The platform admin chooses in the operations console, under **Integrations → Video consults → Video calls run on**.

| | Built-in | Daily |
|---|---|---|
| Where the call happens | Inside the Shifa app (patient and doctor) | Daily's call page, opened from the app |
| Who carries the sound and picture | The two apps, directly to each other; your relay only when no direct path exists | Daily's servers |
| Cost | Your relay server's bandwidth | Daily's per-minute pricing |
| Made for weak networks | Yes: see below | Daily's own adaptation |
| What you must run | A relay (TURN) server | Nothing; a Daily API key |

A consult stays on the service its call started on, so switching never splits a patient and a doctor across two services. If that service stops being usable (for example the Daily key is removed), the next person to join moves the consult to the service in force.

## What the built-in call does on a weak network

It is a one-to-one call (patient and doctor). Sound always comes first.

- **Sound** is mono speech at about 20 kbps, sends nothing during silence, and repairs lost packets. On the two lowest picture steps it drops to about 12 kbps.
- **Picture** follows the network up and down a ladder, looked at every 2 seconds:

  | Step | Picture | Data for the picture |
  |---|---|---|
  | 4 | 480p, 20 frames a second | 500 kbps |
  | 3 | 360p, 15 | 250 kbps (where every call starts) |
  | 2 | 240p, 10 | 120 kbps |
  | 1 | 180p, 8 | 60 kbps |
  | 0 | none: sound only | 0 |

  It steps **down** after two bad looks in a row (more than 10% loss, a round trip over 0.8 s, or less room than the current step needs), and at once when it is severe. It steps **up** one step after 10 healthy seconds, only when the connection reports room for the next step. If a step up had to be undone, the next one waits twice as long, so a borderline network settles instead of flapping.
- **The person's own choice** (the *Data* button in the call): Automatic, Data saver (never above 120 kbps of picture), or Sound only. The screen says what each uses in 10 minutes, and shows the data the call has used so far.
- **The admin's cap** (*Most data for the picture*, 150 to 1500 kbps, 500 by default): the ladder never goes above it.
- **A dropped path** (Wi-Fi to mobile data, a dead spot) is found again without leaving the call; the screen says "Reconnecting". If the other person's app disappears, the screen says they left, and the call resumes by itself when they return.
- **No camera or microphone** (not allowed, or broken): the person joins with what they have and is told plainly what the other person cannot see or hear.

Roughly, for both directions together: about 80 MB per 10 minutes at the top step, 40 MB at the starting step, 20 MB in Data saver, 3 MB in Sound only.

## Privacy

Sound and picture are encrypted between the two apps (DTLS-SRTP, the WebRTC standard). They do not pass through the Shifa API. The API's consult connection only carries the short set-up messages, only between the two participants of that consult, only while its call is open, and stores none of them. A relay, when used, forwards encrypted packets it cannot read. Calls are not recorded.

## The relay (TURN): needed before real patients use built-in

Two phones can often reach each other directly, but on many mobile networks (and some office Wi-Fi) they cannot. A relay server carries the call then. **Without one, some calls will not connect**; the console says so when you turn built-in on without it.

Run [coturn](https://github.com/coturn/coturn) on a small server with a public IP address, in or near Nigeria (the relay adds its distance to every packet). Budget its bandwidth: a relayed call at the top step is about 1 Mbps through the relay.

`/etc/turnserver.conf`:

```
listening-port=3478
tls-listening-port=5349
fingerprint
use-auth-secret
static-auth-secret=<a long random secret: openssl rand -hex 32>
realm=turn.example.com
cert=/etc/letsencrypt/live/turn.example.com/fullchain.pem
pkey=/etc/letsencrypt/live/turn.example.com/privkey.pem
min-port=49160
max-port=49200
no-multicast-peers
denied-peer-ip=10.0.0.0-10.255.255.255
denied-peer-ip=172.16.0.0-172.31.255.255
denied-peer-ip=192.168.0.0-192.168.255.255
denied-peer-ip=127.0.0.0-127.255.255.255
total-quota=200
```

Open UDP and TCP 3478, TCP 5349, and UDP 49160 to 49200 on its firewall. The `denied-peer-ip` lines stop the relay being used to reach your private network.

Then in the console, **Integrations → Video consults → Change settings**:

- **Video calls run on**: Built-in (in the app)
- **Relay addresses (TURN)**: `turn:turn.example.com:3478, turns:turn.example.com:5349?transport=tcp` (the second gets through networks that block everything but HTTPS-like traffic)
- **Relay shared secret**: the `static-auth-secret` above

On save, the API asks the relay for an allocation with a password made from the secret, exactly as a caller's app would, and gives it straight back. A wrong secret, or a relay that does not answer, is refused and nothing is saved. Each caller is then handed a personal relay password that expires when the consult's call closes; the secret itself never leaves the server and is stored encrypted.

## Limits to know

- One-to-one only. No group calls, screen sharing or recording.
- Several API replicas need the SignalR backplane (`SignalR__RedisConnectionString`), as chat and rider tracking already do, so the set-up messages reach a participant connected to another replica.
- Verified between two real browsers (Chromium) through the running API: `docs/uat/video_call_prep.py` then `docs/uat/video_call_check.mjs`. **Through a real relay:** the same two-browser check with every packet forced through a real coturn (`RELAY_ONLY=1`) passed all 11 steps, and coturn's own log shows each caller's personal short-lived credential carrying about a thousand packets each way; a wrong secret is refused on save. **Not yet verified on physical Android and iOS phones, on real mobile networks, or through a relay on a public server**: do that in the pilot before turning it on for patients.
- The apps ask for camera and microphone permission the first time a call is joined (already declared for Android and iOS).
