# T1 Demo Studio handoff

Updated: 2026-12-16. Under 200 lines.

## Current state

- Branch: `claude/playback-sounds-rec-cut`, from `main` at `eb66198`. Not
  merged, so the live site still has the old behavior.

## Latest change

- Player models no longer stretch across the map after seeking back over a
  respawn or the match start.
- Player movement follows the server's positions smoothly instead of freezing
  and jumping.
- Looping sounds: weapon ready (disc launcher hum, mortar), pack, projectile
  flight, vehicle engine and idle. Exports have them too.
- **REC** export: one clip or a cut list as `.rec` files, also `--clip`. The map
  cut no longer loses datablocks when a connection dropped 64 or more events.

Checks:

- `tests.test_renderer` and the two motion tests fail on the old code and pass
  now. `tests.test_index` passes.
- Local web build, free cam at 294.4 s after playing past the match start: the
  old renderer shows the stretched models, the new one does not. The loops play
  and the console is clean.
- `.rec` clips: 53 clips from the mod folders decode. On the compared clips the
  players, scores, health and ammo match the original from one second in; in the
  first second a player can be a few meters off. REC export of one clip (web)
  and of a cut list (desktop) was run on the page.
- A clip holds only what the server had sent by its end: base objects the
  recorder had not come near yet are missing, and so is the name of a player who
  left before it starts.

Not checked:

- A cut `.rec` played in Tribes itself.
- How the new loops sound to a listener, and their levels against the game.

## Open problems

See `REMAINING.md`.

## Waiting on the user

- Look at and listen to a match in the new build; play a cut `.rec` in Tribes.
- Approve the merge to `main`, which publishes the site.

## Next step

Act on the user's findings from those two checks, then merge.
