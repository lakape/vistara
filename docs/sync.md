# Sync

How the devices of one user edit the same project over the local network. `core/src/Sync/` is the C# side. This page and the vectors in [`fixtures/invented/sync/`](../fixtures/invented/sync/) are enough to write another one.

The Studio listens and holds the valid state. Every other device connects to it. Numbers in frames are big endian, `|` joins bytes, keys and hashes are written in lower case hexadecimal.

**Transport:** one TCP connection with length-prefixed encrypted frames, because Unity, Android and iOS all have plain sockets, order and repetition come for free, and nothing depends on the TLS library of a platform.

**Cryptography:** only what Apple CryptoKit has too. The C# side takes X25519 and ChaCha20-Poly1305 from BouncyCastle (MIT), because the class library of Unity does not have them everywhere.

## Finding the Studio

- DNS service discovery over multicast (RFC 6762, 6763), service `_vistara._tcp`. iOS browses for it without a special entitlement. The app needs `NSBonjourServices` and `NSLocalNetworkUsageDescription`.
- The instance is called `vistara-` and 16 random hexadecimal digits, new with every start of the Studio. The TXT record is empty.
- The user can type `host` or `host:port` as well. The port is 45832, or a free one if that is taken. IPv4 only.
- Anyone can answer. Only the key of a paired Studio counts, so a device tries what it finds and leaves when the key is unknown.

## Connection

Every device has one X25519 key pair for good, created on the first start. The iPhone keeps it in the keychain. Its part made with Unity is the same device and [borrows the key](architecture.md#decisions) while it is open.

1. The device sends 9 bytes: `vistara`, the version `2`, then `p` to pair or `s` for a session. These 9 bytes are also the prologue of the handshake.
2. From here on everything is a frame: 2 bytes of length, then the content.
3. `Noise_XX_25519_ChaChaPoly_SHA256` (noiseprotocol.org) with empty payloads:

| | Sender | Pattern | Bytes |
| --- | --- | --- | --- |
| 1 | device | `e` | 32 |
| 2 | Studio | `e, ee, s, es` | 96 |
| 3 | device | `s, se` | 64 |

- In place of message 2, the Studio can refuse with a single byte: 1 other version, 2 pairing is closed, 3 busy with another pairing. This byte is not protected and only helps the user.
- After message 2 of a session the device checks the key of the Studio and leaves if it is not paired, before it has said who it is.
- After message 3 the Studio checks the key of the device. An unknown one gets the message `Unpaired` and the connection ends.
- Afterwards each content is ChaCha20-Poly1305 with the key of its direction, no additional data, and the nonce `00000000 | counter` with the counter as 8 bytes little endian from 0. A frame that is changed, repeated, missing or out of order does not decrypt, and that ends the connection.

## Pairing

The VR app that the Studio starts on the same computer is paired without this: both keys lie in the folder of the same user.

The user opens it in the Studio for 2 minutes, for one device. `h` is the handshake hash, `Ns` and `Nd` are 32 random bytes of the Studio and the device. Each line is one encrypted frame.

1. Studio: `SHA-256("vistara pairing commitment" | h | Ns)`
2. Device: `Nd`
3. Studio: `Ns`. The device checks it against 1 and leaves if it differs.
4. Both show `SHA-256("vistara pairing code" | h | Nd | Ns)`: the first 8 bytes as a number, modulo 1,000,000, with 6 digits.
5. The user compares, and says yes on both. Each side then sends `01 | kind`, or `00` for no. Kinds: 0 Studio, 1 headset, 2 phone.

A side stores the key of the other one when it has said yes and received a yes. Then the connection ends and the device starts a session. If the last frame gets lost, only one side has stored the key: the other one refuses and the user pairs again.

Someone in the middle has 2 handshakes with 2 hashes, and must commit to a number on each side before seeing the one that decides the code. That leaves one guess with a chance of 1 in 1,000,000 per attempt of the user.

Removing a device deletes its key and ends its connection. Names are never exchanged: a list of devices shows kind and day.

## Messages

The content of a frame is `00 | bytes`, or `01 | bytes` if the message goes on in the next frame. A message is 1 byte with its kind, then JSON as in `project.json`, except for `Data`. A device sends at most 4 MiB per message, the Studio 64 MiB. Unknown kinds, unknown fields and broken JSON end the connection. `messages.json` has an example of each.

| | Message | From | Content |
| --- | --- | --- | --- |
| 1 | `Open` | Studio | first message. `project`: id of the project. `log`: new with every start of the Studio |
| 2 | `Join` | device | `log`, `seq`: what it has. `seq` -1 asks for everything |
| 3 | `Welcome` | Studio | `you`: number of the device, the Studio is 0. `seq`, `saved`, `last`: id of the last edit of this device in the log. `project`: the state at `seq`, left out if the device can catch up |
| 4 | `Edit` | device | `id`, `changes` |
| 5 | `Edited` | Studio | `seq`, `by`, `over`, `edit` |
| 6 | `Refused` | Studio | `id` of the edit, `reason`: `held` or `invalid` |
| 7 | `Saved` | Studio | everything up to `seq` is on its disk |
| 8, 9 | `Hold`, `Release` | device | `part` |
| 10 | `Held` | Studio | `parts`: all held parts and the number of who holds them |
| 11 | `Drag` | both | `part`, `by`, `position`, `rotation`, `size` |
| 12 | `Ping` | both | after 3 s without another message. 10 s of silence end the connection |
| 13 | `ScanOffer` | device | `id`, `files` with `name`, `size`, `hash` (SHA-256) |
| 14 | `ScanResult` | Studio | `id`, `ok`, `reason` if not: `unfit` (too large, or files that do not belong to a scan), `taken`, `damaged`, `newer` |
| 15 | `Get` | both | `scan` or none for an asset, `name`, `from`, `count` up to 61440 |
| 16 | `Data` | both | binary: `from` (8 bytes), size of the whole file (8 bytes), content |
| 17 | `Missing` | both | there is no such file |
| 18 | `Unpaired` | Studio | this device is not paired any more |
| 19 | `ScanWaits` | Studio | `id`: its disk cannot be written, and it goes on by itself later |

A device that only sends scans leaves out `Join` and everything from 4 to 11.

## Editing together

**Order.** The Studio applies edits in the order they arrive, numbers them with `seq` and sends each as `Edited` to every joined device, also to the one that made it. The last change to a part wins. A replaced part keeps its place in its list, a new one goes to the end, so all devices have the same file.

**Device.** It keeps the state of the Studio and, on top, its own edits that are not in the log yet. What the user sees is both together. It sends one edit at a time and the next one after `Edited` or `Refused`. An `Edited` that does not follow on `seq` or does not fit ends the connection, and the next `Join` asks for everything.

**Coming back.** After `Open`, the device sends `Join`. The Studio answers with `Welcome`, the `Edited` it missed, `Held`, and the current `Drag` of each moving piece. Only after `Held` does the device send its own edits, because one of them may have been taken just before the connection broke: it is then among the `Edited`, or the pending ones up to `last` are done.

**Nothing gets lost.** A device keeps its edits in `sync.json` until `Saved` covers them. If `log` has changed, the Studio has started again, and the device sends every edit again that was not saved.

**Overwritten versions.** The Studio replaces `before` in each edit with what was really there. If that is not what the maker had seen, `over` is true, and every app gets a notice with both versions. Undo on the device that made the edit brings the overwritten version back.

**Refused edits.** `invalid` means the edit breaks a rule by now, for example because a material was deleted. The device takes it back and the app gets a notice with the edit.

**Locks.** `Hold` locks a part for the others. They cannot edit it, and their edits from before wait until it is free. The Studio frees it on `Release`, when the connection ends, or after 10 s without `Hold` or `Drag`. A device can hold a piece at once and stops when `Held` says that someone else was first. `Release` follows the last edit of the piece.

**Dragging.** `Drag` shows where a held piece is and never changes the project. Only the newest one per piece waits to be sent. The final place is an ordinary edit, so the whole movement is one step for undo.

**Another project.** A device keeps one folder per project id. If the Studio opens another project, the device changes to that folder, and edits of the first one wait for it.

## Files

- Whoever needs a file asks for it piece by piece with `Get`, and each `Get` is answered in order by `Data` or `Missing`. Up to 16 can be open. A device asks for fewer when answers take longer than 50 ms, so edits do not wait behind files on a slow network. Pieces are only sent when no other message waits.
- **Assets:** each side looks for assets its project names and its folder lacks. After `Missing` it asks again a second later.
- **Scans:** the device offers a scan with all its files, and the Studio asks for what it lacks, `scan.json` last. A device offers it again after each connection until `ScanResult`.
- **Photos of rooms** are a scan as well. Its `scan.json` lists them in `loose`, because nobody knows yet where they were taken. They keep what the camera wrote into them. The Studio makes the scan `<id>-rooms` from them.
- A file is `<name>.part` until its hash is right. A scan is in `scans/<id>.part/` until all of it is there and `scan.json` is valid. What is already there is not sent again. A scan with the id of another one, whose `scan.json` has a different hash, is `taken` and stays on the device.
- Names must pass `Rules.IsAsset`, `IsId` and `IsScanFile`. Limits: 256 MiB per asset, 4 GiB per file of a scan, 16 GiB and 10,000 files per scan.
- If the disk cannot be written, the transfer stops, the app gets a notice, the device gets `ScanWaits`, and it goes on 10 s later.

## Against misuse

- Before a connection has proved its key, it can only send frames of at most 64 KiB, for 10 s. There are at most 32 of them and 8 per address. The oldest makes room.
- Each connection has its own threads. A device that sends too much is slowed down (1000 messages or 200 edits per second), one that does not read is disconnected.
- An edit that would make the project larger than 32 MiB is refused. A device holds at most 256 parts.
- An error in a message ends that connection and nothing else.
- The library writes no log.

## Vectors

`pairing.json` and `session.json` have fixed keys, the handshake messages with their hash, and the first frames, each as `plain` before encryption and `frame` as it is sent. `VISTARA_WRITE_FIXTURES=1 dotnet test core/test` writes them again. A change of the protocol raises the version.
