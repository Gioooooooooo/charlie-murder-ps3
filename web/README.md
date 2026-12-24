# Charlie Murder in a web browser

The same C that cil2c makes for the PC and the PS3, compiled to WebAssembly with Emscripten, with WebGL 2 for the
picture and an AudioWorklet for the sound. It plays in Chrome, Edge and Firefox, in two ways:

- **On this PC:** a small server on 127.0.0.1 hands your browser the scripts, the module and the game's files.
- **On a website** such as CellLink's: the site serves five scripts, the *set*, which hold nothing of the game. The module
  and the game's files stay in a folder on the player's PC, which the page reads after the player has picked it, or come from that player's own
  copy on the server. There it can also play online.

**A build is not for hosting.** `charlie.wasm` contains the game's code and the folder `title` its files. Keep the output
outside every repository (`build.py` refuses a folder inside one) and never put it where anybody else can get it. Only what `site.py` writes may
be served to others.

## Build and play

Needed: Python 3.11 or newer, the .NET 9 SDK, Emscripten (tested with 7.0.5; `EMSDK_DIR` names the folder that holds `install/`
and `emscripten_config`), and the inputs of the PC build ([docs/BOOT.md](../docs/BOOT.md)): the carved `game.exe`, the
extracted package and the converted content. `site.py` and the tests also need Node 22 or newer.

```powershell
python web/build.py <game.exe> <build folder>
python web/serve.py <build folder> <extracted package> <converted content>
```

Then open http://127.0.0.1:8362/ in Edge, Chrome or Firefox. The page loads 176 MB before the game starts, and in play what the next area
needs. A player's folder that is dropped on the page plays from there instead.

| Pad | Key | Pad | Key |
| --- | --- | --- | --- |
| Start | Enter | Left stick | WASD |
| Back | Esc, Backspace | Right stick | IJKL |
| A, B, X, Y | Z or Space, X, C, V | D-pad (and left stick) | Arrows |
| LB, RB | Q, E | LT, RT | 1, 3 |

F or a double click is full screen; there Esc leaves it, and Backspace is Back. Gamepads work too. Keys and gamepads all play player 1,
the only one this port has a profile for. Browsers start sound only after a key or a click, so with a gamepad alone the page may ask for one.

Saves are kept by the browser for this address, in its private files. Clearing the site's data deletes them.

`build.py --stage managed,c,wasm` picks stages, `--jobs` the parallel compiles, and `--quick` links in seconds without
the final optimiser, for development.

## For a website

```powershell
python web/site.py <folder for the scripts> <build folder>
```

writes the set `charlie-1`: `start.js`, `loader.js`, `worker.js`, `files.js` and `worklet.js`. They work with everybody's build:
`loader.js` comes out of the build, but the same for each (not with `--quick`). `start.js` begins with what the page has to hand it, what it reports, and
the lists `needs` that a module has to match. The set's number rises when those lists or the shared memory between the scripts and the
module change; players then build again. The scripts need no `eval`, and the network only for a game that lies on a server. The page needs the headers
that `serve.py` sends (shared memory).
A script that can't be loaded is asked for once more after 2 s, because a website that is asked for too much turns some requests away.

The player's folder: `charlie.wasm`, `title/` with the files of `title_files()` in `serve.py`, and `celllink-web.json`: the manifest in `serve.py`.
CellLink's website also wants `protocol` (`CMN3`), `wasm.sha256` and a SHA-256 as the third entry of each file in it (of a file over 64 MB:
the SHA-256 of the joined raw SHA-256 values of its 64 MB pieces). Every effect in `Content/fx` needs its `.glsl` and `.params`; without them
the game plays with wrong colours and says nothing.

Chrome and Edge give a page a handle of that folder, which it can keep for the next visit. Firefox gives only the folder's files, after a choice in its
window or a drop, and for one visit. So `start()` takes either: `source.folder`, or `source.files`, a Map from each file's path below the folder, in
small letters, to its `File`.

Or the folder lies on a server, only for the player whose copy it is and who is signed in: `source.http` is its address there. `worker.js` asks for whole
files, which the server can send compressed, and for parts of the two that are over 32 MB (`Range`), at most six at a time, each with the list's SHA-256 behind its
address (`?v=`). So it can be sent with `Cache-Control: private, max-age=31536000, immutable`, and the browser keeps it for the next visit. When the line breaks, or
the answer is 429 or 5xx, the worker asks again after 0.1, 1, 2, 4, 8 and 15 s, and the player reads about it. If the game can't go on without the file, it ends
after the last of these, and at once at any other 4xx: then the player may not have it. Music that isn't here in time is silent, and the game goes on.

## How it works

| File | Part |
| --- | --- |
| `start.js` | the page's side: saves, sound, keys and gamepads, starting and ending |
| `worker.js` | runs the game in a worker that owns the canvas, one call a display frame |
| `files.js` | the title folder as a read-only file system over the player's folder (or HTTP); and, in a worker of its own, the saves |
| `cmgfx_web.c` | the `cmgfx` graphics interface on WebGL 2. Draws go into a list; a frame's vertices are uploaded once. DXT textures go to the GPU as they are, so the browser must have S3TC |
| `cmaudio_web.c`, `worklet.js` | mixes with the shared `cmaudio.c` into a ring in shared memory; plays the ring |
| `net_web.c` | network play: packets and texts go through a block of shared memory to the website's own worker, which talks to its server and relay |
| `charlie_web.c` | the frame call, statistics and the pad |
| `index.html`, `page.js`, `page.css`, `serve.py` | the page and the server for this PC |

- **The game's loop belongs to the browser.** `Game.Run` returns after starting up (`xna_host_loop`), and
  `Game.HostFrame` runs one turn of the loop. A display within 1 % of 60 or 120 Hz gets one update for every picture or every
  second one; on any other the clock decides, so that the game is never too fast. In a hidden tab the browser asks for no pictures,
  so the worker goes by the clock and draws nothing: the others in an online game notice nothing.
- **No long frames in play.** What the game would read, compile or collect in a fight happens earlier: every file up to 3 MB is
  read while the logos play (from a server, the files of the areas that a map leads to, while it is played), the long functions are called once before the start, because a browser compiles them at their first call
  (`cil2c --warm-up`), each shader draws a dot when it is loaded, and garbage is collected in the frame that has just loaded a level.
- **Garbage is collected between frames.** WebAssembly hides local variables from the program, so the stack cannot be
  scanned. `cil_gc_collect` only makes a note, and `cil_gc_safepoint` collects when no managed code is running.
- **The sound comes 100 ms after it was mixed.** The game mixes once a picture, 60 ms ahead, and a picture that takes longer would be a hole in the sound. So
  `worklet.js` keeps 40 ms more in the ring. When that gets low it asks for more, up to 200 ms, and while all is well it goes back slowly.
- **One thread.** The sound streams that have a thread of their own elsewhere are read by `cma_stream_poll`. When a level loads in
  an online game, the game waits for the others inside one frame, for up to 20 s: sound goes on, the picture stands still.
- **Exceptions** are setjmp/longjmp, on WebAssembly's own exception handling.
- **Saves** live in memory while the game runs. As soon as the game has closed one, all of them are stored: as one file in the browser's private file
  system, `/save/<account>/cm/a` or `b` in turn, read back after writing. So the last good copy stays until there is a better one. What the
  browser refuses, because the disk is full, is tried again after 5 s, with the next save and at the end, and the player reads about it as long as it is so.
  `files.js` has the format; a website can read the files, and writes them with `files.js` while no game runs.
- **Why not in the browser's database (IndexedDB):** of a write that a full disk refuses, Chromium leaves half a record at the end of the log that all databases
  of a website share, and writes on behind it; at the next opening it takes that for damage and deletes them all (measured with 158, repaired in 161). So the
  database is only read: for saves from before, and for what the player has done since then with the scripts from before. Firefox has no private files in a private
  window, so there the saves still go to the database.
- **An account gets 16 MB of saves:** the module comes from the player's folder, and must not be able to fill the space that all accounts share.

## Testing

```powershell
node web/tests/test_start.js
node web/tests/test_files.js
node web/tests/test_saves.js
node web/tests/test_sound.js
node web/tests/test_set.js <build folder> <extracted package> <converted content>
node web/tests/test_online.js <build folder> <extracted package> <converted content> <CellLink's server folder>
```

The first four need no game: they check what the website relies on in `start.js`, what `files.js` does when a server's line breaks, how it keeps the saves on a disk that
is full, or whose files are damaged or held by another tab, and what `worklet.js` plays when the game is late. The others run the real game in Node, without picture and sound: one from a player's folder or a server to a level, its saves, stopping, a script that is turned away,
damaged files, a lack of memory, a hidden tab and displays of 60, 65 and 120 Hz; the other two copies that find each other and play together, through CellLink's own scripts and relay, which are not in this
repository.

With `serve.py` running, `tests/test_browser.js <output folder> [<player's folder>]` checks a level with its sound, the saves, a save that the
browser refuses, stopping, a hidden tab, a second tab, a lost graphics card and scripts that are turned away in a headless Edge, and `tests/play.js`
plays: it presses keys or a made-up gamepad's buttons, and writes pictures, the log and every frame's times. Both leave pictures of the game in the
output folder: keep it out of repositories.

```powershell
node web/tests/play.js <output folder> --from 1200 --seconds 40 --shots 2,10,30 --keys "0.5:Enter;4:KeyZ;7:KeyZ;10:KeyZ;13:KeyZ"
```

The settings of [`xna_native.h`](../xna/native/xna_native.h) work in the address (`?CM_INPUT=...`) and with `--env`, on this PC only
(but not `CM_SHOTS`, whose place `--shots` takes, `CM_VRAM_LIMIT`, `CM_AUDIO_DEVICE` and `CM_AUDIO_DUMP`).
`CM_NOVSYNC=1` with `CM_LOCKSTEP=1` runs as fast as it can.

## Results

2026-12-23, a scripted fight at 1280x720 and 60 Hz in headless browsers: Chromium on a Linux laptop (Ryzen 7 PRO 6850U, Radeon 680M) and
Edge on a Windows PC (i5-1235U, Intel graphics). The time from one picture to the next, in ms, over 30 s each:

| | Average fps | p50 | p95 | p99 | Longest |
| --- | --- | --- | --- | --- | --- |
| Laptop, hell level | 60.0 | 16.66 | 16.71 | 16.74 | 27.4 |
| Laptop, street level | 60.0 | 16.66 | 16.71 | 16.75 | 16.8 |
| PC, hell level | 60.0 | 16.66 | 16.88 | 17.05 | 18.2 |
| PC, street level | 60.0 | 16.66 | 16.86 | 17.02 | 18.1 |
| PC, hell level, Firefox 162 | 60.0 | 16.66 | 17.14 | 19.58 | 25.7 |

- The game's own work in a picture: 0.9 ms on the laptop (p99 1.4 ms) and 1.0 ms on the PC (p99 2.0 ms). A level loads in one black
  picture of 0.2 s and 0.4 s.
- The 27 ms came after one frame with 14 ms of work. In Node such frames come once or twice in 150 s of play, and never with
  `--no-wasm-deopt`: V8 throws away its optimized code of a function, here a very long one, when an indirect call in it goes to a new
  target. A page can't switch that off.
- Firefox's row is with a real window, from the player's folder; the game's own work took 1.4 ms (p99 3.2 ms), and the sound had 0 underruns.
  A whole visit on a private copy of CellLink's website, twice, on a PC that also did other work: title, menus and the first fight at 59.5 and 59.8
  pictures a second over 60 s, with one long picture (135 and 263 ms) while the level loaded, sound without a pause, saves kept. All buttons and
  the left stick of a (made-up) controller arrive there too.
- Sound: 147 s of that play mixed with 0 underruns. In a tab that was hidden for 100 s the game kept 60.00 updates a second. So did a host that was
  hidden for 76 s (two copies in Node), and the other player stayed in the game.
- Chromium 158 on Linux leaves one more file open in its graphics process for each picture of a WebGPU canvas, and the picture freezes at 16,384 of
  them, after about 5 minutes. This game's WebGL 2 canvas doesn't do that: 56 open files at the start, 52 after 7,445 pictures.
- Checked by pictures: title, main menu, character select, hell level, street level. Keys and a made-up gamepad both
  play. Saves were there again after a restart of the browser.
- The PC build with the shared changes plays the same input; the 38 cil2c tests and the 133 network tests pass; the shared C files compile for
  the PS3 (not linked or run there).

## Not there

- Network play on this PC's own page: Xbox LIVE Match fails there with the game's own message, because it goes through a website's connection.
- Other copies in the same house are found through the website too, not by a search in the local network.
- Safari has not been tried.
