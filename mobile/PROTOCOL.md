# nextwin phone backup protocol, version 1

The PC (nextwin) listens; the phone connects over the local network. Nothing goes through the internet.
The phone never deletes or changes anything in its gallery.

## Pairing (QR text)

    nextwin://pair?v=1&h=192.168.1.20,10.0.0.3&p=47653&k=<key>&f=<fingerprint>&n=<pc name>

- `h`: 1 to 3 IPv4 addresses to try in order; `p`: TCP port
- `k`: base64url (no padding) of 16 random bytes; new for every session, dies with it
- `f`: base64url (no padding) of SHA-256 over the DER of the server certificate
- `n`: PC name, URL-encoded (UTF-8)

## Transport

TLS 1.2 or 1.3. The certificate is self-signed and new for every session: the phone accepts exactly the certificate whose
SHA-256 equals `f` (no CA check, no host name check) and nothing else.

A message is a frame: 4-byte big-endian length (max 4 MiB) + that many bytes of UTF-8 JSON, an object with a string `t`.
File contents are raw bytes, not frames. Unknown JSON fields are ignored.

## Connections

One `main` connection for the whole session and 1 to 4 `worker` connections for files. Every connection starts with:

    > {"t":"hello","v":1,"key":"<k>","device":"<random uuid kept by the app>","name":"My phone","role":"main"|"worker"}
    < {"t":"welcome","pc":"DESKTOP","target":"D:\\Photos","free":123456}
    < {"t":"error","code":"version"|"key"|"device"|"full"}        then the server closes

The first device that says hello with the right key owns the session; another one gets `device`. The same device may
reconnect (both roles) with the same key as long as the session is open on the PC. A new main replaces the old one.

## Main connection

    > {"t":"list","items":[{"id":"123","path":"DCIM/Camera/IMG_1.jpg","size":1234,"time":1765000000000,"taken":1765000000000}]}
      ... any number of list messages, at most 500 items each ...
    > {"t":"listEnd"}
    < {"t":"plan","need":["123"],"needBytes":1234,"have":10,"free":123456}

- `path`: folder + display name with `/`; `time`: last modified, `taken`: date taken (both Unix ms; taken 0 = unknown)
- `need`: ids the PC wants; `have`: how many of the listed files are already backed up
- The phone shows the plan; when the user agrees:

      > {"t":"start"}
      < {"t":"ok"}

- While workers send files the phone sends `{"t":"ping"}` about every 10 s; the server answers `{"t":"pong"}`.
- At the end: `> {"t":"finish","sent":5,"failed":0,"cancelled":false}`, `< {"t":"bye"}`.
- The server may send `{"t":"stop"}` at any time (stopped on the PC), then closes everything.

## Worker connection

After `start` was answered, any number of times:

    > {"t":"file","id":"123","path":"DCIM/Camera/IMG_1.jpg","size":1234,"time":...,"taken":...}
    < {"t":"go","offset":0}          offset > 0: the PC kept that many bytes from an interrupted try
    > raw bytes from offset to size
    > {"t":"done","sha256":"<lower-case hex over the WHOLE file, skipped part included>"}
    < {"t":"saved"}                  the file is complete on the disk (photos are named by date, videos keep their name)
    < {"t":"bad"}                    hash mismatch; the PC threw its copy away; try again (at most once more)

Instead of `go`: `{"t":"skip"}` (already there) or `{"t":"error","code":"space"|"io"|"state"|"path"}`.
`space` ends the backup (disk full); `io` fails only this file. If the phone cannot read a file to the end it closes that
worker connection (the byte count can no longer be kept) and opens a new one; the PC keeps the partial file.
