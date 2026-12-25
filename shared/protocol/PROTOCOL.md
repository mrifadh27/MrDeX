# MrDeX companion protocol, version 1

This is the contract between the MrDeX Android companion app and the MrDeX Windows app. It covers only the
**companion channel** (device status, app list, file access). Screen mirroring, input and audio are carried by
scrcpy over ADB and are not part of this protocol.

Reference implementations: `shared/protocol/gen_vectors.py` (Python, produces the test vectors),
`android/.../protocol/` (Kotlin) and `windows/src/MrDeX.Core/Protocol/` (C#). All three are checked against
`shared/protocol/test-vectors.json` in CI. JSON payloads are described by
`shared/schemas/mrdex-protocol-v1.schema.json`.

## 1. Transport and trust

| Item | Value |
| --- | --- |
| Transport | TCP, default port **47653** (configurable on the phone) |
| Security | TLS 1.2 or 1.3 with **mutual** certificate authentication |
| Certificates | Self-signed ECDSA P-256, one per device. The phone's key lives in the Android Keystore; the PC's key is stored DPAPI-protected for the current Windows user |
| Trust | Certificate **pinning** by SHA-256 of the DER certificate (the *fingerprint*). There is no CA and no host name check |
| Reachability | The phone listens on **loopback only** by default and is reached through `adb forward tcp:<port> tcp:47653` over USB. It listens on the Wi-Fi interface only when the owner turns on "Allow connections over Wi-Fi" |
| Internet | Never required, never used |

TLS 1.2 stays enabled because Windows 10 SChannel does not offer TLS 1.3. Both sides must present a certificate;
a connection without a client certificate is closed. A certificate that is not pinned is accepted by the TLS
layer **only while the owner has pairing open on the phone**, and then it can do nothing except run pairing
(section 5). After the handshake, every other operation requires the peer fingerprint to be in the phone's
trusted-computer list.

## 2. Frames

Everything after the TLS handshake is a sequence of frames. All integers are big-endian.

```
offset size field
0      2    magic    0x4D58 ("MX")
2      1    version  1
3      1    type
4      2    flags    must be 0
6      4    length   payload length, 0 .. 1,048,576
10     8    seq      per-direction sequence number, first frame is 1, each frame is previous + 1
18     n    payload
```

**Validation order is normative.** A receiver checks, in this order, and stops at the first failure:
magic, version, type, flags, length, sequence. Because the length is checked before any payload is read, a hostile
peer can never make the receiver allocate more than 1 MiB.

| Internal check | Meaning |
| --- | --- |
| `bad_magic` | first two bytes are not `4D 58` |
| `bad_version` | version is not 1 |
| `bad_type` | unknown frame type |
| `bad_flags` | flags are not zero |
| `too_large` | length above 1,048,576 |
| `bad_seq` | sequence number is not exactly the expected one (replay, skip or reorder) |
| `truncated` | the stream ended inside a header or payload |

Each direction has its own counter. A frame that repeats or skips a number ends the connection. The sequence
number is not a security boundary on its own (TLS already authenticates and orders the stream); it is a second
layer that makes bugs and splice attacks fail loudly.

### Frame types

| Code | Name | Direction | Payload |
| --- | --- | --- | --- |
| 1 | `HELLO` | PC to phone | JSON `hello` |
| 2 | `HELLO_OK` | phone to PC | JSON `helloOk` |
| 3 | `PAIR` | both | JSON `pair` (section 5) |
| 4 | `REQUEST` | PC to phone | JSON `request` |
| 5 | `RESPONSE` | phone to PC | JSON `response` |
| 6 | `DATA` | both | binary transfer chunk (section 4) |
| 7 | `EVENT` | phone to PC | JSON `event` |
| 8 | `PING` | PC to phone | up to 1,024 opaque bytes |
| 9 | `PONG` | phone to PC | echo of the PING payload |
| 10 | `BYE` | PC to phone | empty |
| 11 | `ERROR` | phone to PC | JSON `errorFrame`; the phone closes the connection right after |

All JSON is UTF-8 and **strict**: unknown fields, wrong types and missing fields are rejected. This matches
`"additionalProperties": false` in the schema.

## 3. Handshake and session

1. The PC opens a TLS connection and sends `HELLO` (`seq` 1): `{"protocol":1,"role":"windows","name":"<computer name>","appVersion":"1.0.0","mode":"session"}`.
   `name` is 1..64 characters without control characters; `appVersion` is semantic-version shaped; `mode` is `session` (default) or `pair`.
2. For `mode: "session"` the phone checks the pinned fingerprint. If the computer is not paired it sends `ERROR` with code `untrusted` and closes.
3. If the owner enabled "Ask me before each connection", the phone waits up to 30 s for the owner to tap Allow; otherwise it sends `ERROR` `permission_denied`.
4. The phone allows at most **2** concurrent sessions (otherwise `rate_limited`).
5. The phone sends `HELLO_OK`: protocol, device name, Android release and SDK, app version, `serverTimeMs`, and `capabilities` (`files`, `apps`, `status`).
6. The PC then sends `REQUEST` frames. Requests on one connection are handled **one at a time, in order**; each gets exactly one `RESPONSE` with the same `id`.
7. The phone closes a connection that is silent for **60 s**. The PC should send `PING` every 15 s.
8. Either side may end the session: the PC with `session.end` or `BYE`; the phone when the owner taps Disconnect, the service is stopped, trust is revoked or the idle timeout is reached. In the first three cases the phone first sends `EVENT` `session.terminated` with a `reason` (`owner_request`, `service_stopped`, `trust_revoked`, `idle_timeout`), then closes.

### Failures before a session

The phone counts handshake, authorization and pairing failures per remote address: **5 failures within 60 s block that address for 60 s**.

## 4. Requests, responses, events

```
REQUEST   {"id": 1, "op": "files.list", "args": {"rootId": "saf-1a2b3c4d", "path": ""}}
RESPONSE  {"id": 1, "ok": true,  "result": {...}}
RESPONSE  {"id": 1, "ok": false, "error": {"code": "not_found", "message": "Not found"}}
```

`id` is a positive integer chosen by the PC. A request the phone cannot parse is answered with `id` 0 and `bad_request`.
A response larger than 1 MiB is replaced by `too_large`; ask for a smaller page.

### Error codes

`bad_request`, `unsupported_op`, `untrusted`, `pairing_closed`, `rate_limited`, `permission_denied`, `not_found`,
`exists`, `io_error`, `no_space`, `hash_mismatch`, `cancelled`, `too_large`, `replay_or_reorder`, `internal`.

Frame-level failures are reported on the wire as: `bad_seq` becomes `replay_or_reorder`; `bad_magic`, `bad_version`,
`bad_type`, `bad_flags` and `truncated` become `bad_request`; `too_large` stays `too_large`.

### Operations

Paths are **relative to a root**, separated by `/`, never absolute. A segment may not be empty, `.` or `..`, may not
contain `\`, control characters (U+0000 to U+001F, U+007F) or bidirectional override characters
(U+202A to U+202E, U+2066 to U+2069), and may not exceed 255 UTF-8 bytes. The empty string is the root itself. The phone
never joins a received path into a filesystem path: it looks up one segment at a time inside a folder the owner chose.

| Op | Args | Result |
| --- | --- | --- |
| `device.status` | none | `battery{percent,charging,plugged,temperatureC?}`, `thermal`, `storage{totalBytes,freeBytes}`, `network{transport}` |
| `apps.list` | none | `apps[{package,label,versionName,versionCode,category,systemApp}]` (launchable apps only) |
| `apps.icon` | `package` | `pngBase64` |
| `files.roots` | none | `roots[{id,label,kind:"saf"\|"media",writable}]` |
| `files.list` | `rootId`, `path?`, `offset?`, `limit?` (1..1000, default 500) | `entries[{name,path?,isDir,size,modifiedMs,mime}]`, `total?`, `hasMore` |
| `files.search` | `rootId`, `path?`, `query` (max 100), `limit?` (1..500) | `entries`, `truncated` |
| `files.thumbnail` | `rootId`, `path`, `sizePx?` (48..512) | `jpegBase64`, `width`, `height` |
| `files.mkdir` | `rootId`, `path` | empty |
| `files.rename` | `rootId`, `path`, `newName` | empty |
| `files.delete` | `rootId`, `path` | empty; only if the owner enabled deleting |
| `files.copy` | `rootId`, `path`, `destRootId`, `destPath` | empty |
| `files.move` | same as copy | empty; only if the owner enabled deleting |
| `files.read` | `rootId`, `path`, `offset?` | `transferId`, `size`, `modifiedMs`; then DATA frames and `transfer.end` |
| `files.write` | `rootId`, `path`, `size`, `policy?` (`fail`, `rename`, `replace`), `resume?` | `transferId`, `offset`, `name` |
| `files.finish` | `transferId`, `sha256` | `name`, `size`, `sha256` |
| `files.abort` | `transferId` | empty |
| `session.info` | none | `sessionId`, `startedMs`, `peerName` |
| `session.end` | none | empty; the connection closes after the reply |

Media roots (`media:images`, `media:video`, `media:audio`) are read-only and flat: an entry's `path` is its MediaStore id.
Changes (`mkdir`, `rename`, `write`, `copy`) are refused with `permission_denied` unless the owner allows them; delete and move
need the separate delete switch. There is no operation that runs a shell command, installs software or reads outside a
shared root.

### Transfers

Transfers use `DATA` frames: `transferId` (u32) | `offset` (u64) | bytes, with up to 262,144 data bytes per frame. At most
4 transfers are active per session.

**Download** (`files.read`): the phone sends the `RESPONSE`, and only after that streams `DATA` frames starting at `offset`,
then `EVENT transfer.end {transferId, sha256}`. The hash covers the **whole file**, even for a resumed download (the phone
re-reads the prefix but does not resend it). If the bytes read differ from the announced size the phone sends `transfer.error`.
The PC verifies the hash before it renames the temporary file to its final name.

**Upload** (`files.write`): the phone writes into `<name>.mrdexpart` next to the destination. With `resume: true` and an
existing partial file it answers with the number of bytes it already has (`offset`) after re-hashing them; if the provider cannot
append it restarts from 0 and says so by returning `offset: 0`. The PC sends `DATA` frames starting at that offset, then
`files.finish` with the SHA-256 of the whole file. Only if the hashes match does the phone rename the partial file to its
final name (deleting the replaced file for `policy: "replace"`); on mismatch it deletes the partial file and returns
`hash_mismatch`. The phone reports a failed upload asynchronously as `EVENT transfer.error`
(`no_space`, `io_error`, `too_large`, `bad_request` for an out-of-order offset).

## 5. Pairing

Pairing is opened by the owner on the phone and lasts **120 s** and **3 attempts**. It binds the two certificates with a
six-digit code that both people compare, in the style of Bluetooth numeric comparison. The computer commits to its random
nonce *before* it learns the phone's, so an attacker who sits in the middle cannot search for certificates that make the two
codes agree.

```
PC                                           Phone
 | TLS (client cert fpPc, server cert fpPh)    |
 | HELLO mode=pair ---------------------------> |
 | <-------------------------------- HELLO_OK   |
 | PAIR {step:"commit", commit: C} ------------> |   C = SHA256("MrDeX-commit-v1" || nPc)
 | <---------- PAIR {step:"nonce", nonce: nPh}   |   nPh: 32 random bytes
 | PAIR {step:"reveal", nonce: nPc} -----------> |   phone checks SHA256("MrDeX-commit-v1" || nPc) == C
 |   both compute SAS = u32be(SHA256("MrDeX-sas-v1" || fpPc || fpPh || nPc || nPh)[0:4]) mod 1,000,000, 6 digits
 |   both screens show the code; each person confirms it matches
 | <------- PAIR {step:"decision", accepted}     |   owner's choice
 | PAIR {step:"decision", accepted} -----------> |
 | <------------------ PAIR {step:"done"}        |   phone stores fpPc and the computer name
```

`fpPc`, `fpPh`, `nPc` and `nPh` are the raw 32-byte values in the hash input; on the wire they are 64 lowercase hex characters.
If any step is out of order, the commitment does not match, either person declines, or a timeout passes, the attempt fails and
nothing is stored. Test vectors for the commitment, SAS and hash functions are in `test-vectors.json`.

## 6. Versioning

The protocol version is the single integer in `HELLO` and in every frame header. A receiver that sees another version stops
with `bad_version`. A future incompatible change increments it; additive changes (new operations) are announced in
`capabilities` and unknown operations are answered with `unsupported_op`.
