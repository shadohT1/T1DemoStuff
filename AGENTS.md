# T1 Demo Studio repository guidance

A viewer, indexer and clip exporter for Starsiege: Tribes client recordings
(`.rec`). It runs as a local desktop server and as a static site on GitHub
Pages. This repository is public.

## Project facts

- Toolchain: .NET 8 (`T1DemoStudio.csproj`), .NET 9 with the `wasm-tools`
  workload (`Wasm/`), plain JavaScript in `wwwroot/` (no bundler), Python 3 and
  Node for tests.
- Build: `dotnet build -c Release`. Stop a running studio first; it locks the
  output. The desktop server serves the copy of `wwwroot/` made by the build.
- Web build: `dotnet publish Wasm/T1DemoStudio.Wasm.csproj -c Release -o <dir>`,
  then serve `wwwroot/` with `<dir>/wwwroot/_framework` beside it.
- Focused test: `python -m unittest tests.test_index.IndexTest.test_kill_prints`
- All unit tests: `python -m unittest tests.test_index tests.test_audio tests.test_renderer`
  (seconds; they run the Release build, so build first).
- Browser test: `tests/smoke.py` (needs Playwright and FFmpeg).
- CI: none runs the tests. `pages.yml` only deploys, on every push to `main`,
  so a merge to `main` publishes the live site.

## Pipeline

`Wire/TribesRecording` → `Wire/TribesClientStream` (packets) → `DemoIndex`
(scene JSON) → `wwwroot/renderer3d.js`, `audio.js`, `studio.js`. `backend.js`
sends the same call to the desktop server (`Program.cs`) or to
`wasm-worker.js` (`Wasm/Program.cs`). `Wire/TribesRecordingCut` writes `.rec`
files.

## Project rules

- A feature on the page works in both builds: add the server route and the
  worker operation together.
- After changing a file in `wwwroot/`, raise its `?v=` where it is loaded
  (`index.html`; `backend.js` for the worker), or visitors keep the old copy.
- What the game does comes from the engine or from recorded packets, not from
  how it looks in the viewer. Say so in a comment where the rule is not obvious.
- A decoder change must hold for formats 1.0, 1.1 and 1.2 and for mods. Compare
  real recordings from each, not only the synthetic ones in the tests.
- Seeking goes backward too: state the renderer or audio keeps between frames
  must survive a jump to an earlier time.
- Never commit recordings, game files, asset packs, player lists, local paths
  or private plans.
- Record the source and licence of third-party code in `THIRD-PARTY.md`.

## Context routing

- Read `Docs/HANDOFF.md` for the current state, and `Docs/REMAINING.md` only
  when selecting or closing an open item. `README.md` describes the features.
- Preserve unrelated tracked and untracked files.
- `scripts/` holds the kept tools; look there before writing a new one.

## Working with the user

- End with a short report: what is ready, what was fixed, what is open, next.
- For a bug fix, first show that the check fails on the old version.
- For visual work, show before and after from the same camera and time. Only the
  user can accept how something looks, sounds or plays in Tribes.

## Validation

- Documentation: check links and paths, and `git diff --check`.
- Code: the smallest focused test, then one build once the change is settled.
- Viewer: open an affected recording on a real page and read the console.
- Cut or decoder: compare the result with the original recording at the same
  moments. Decoding cleanly here does not prove that Tribes plays it.

## Documentation and checkpoints

- `Docs/HANDOFF.md` is the single place to resume from. Replace superseded text;
  keep it under 200 lines. `Docs/REMAINING.md` has open items only.
- Commit a validated piece of work, one cause per commit. Stage exact paths,
  never `git add .`, `git add -A` or `git commit -am`, and read the cached diff.
- Push the working branch. Never push to `main`, force push, merge or release
  without the user's approval.
