# T1 Demo Studio

T1 Demo Studio is a local browser tool for Starsiege: Tribes client recordings. A recording's format is the netcode version the server reported: Format 1.0 from servers before 1.40 (such as 1.11), Format 1.1 from 1.40/1.41 servers, and Format 1.2 from servers running the [Tribes XT](https://github.com/AltimorTASDK/TribesXT) plugin (including a listen server hosted with XT loaded). Use it to watch demos in an interactive 3D WebGL viewer with camera switching (1st person, 3rd person, free cam, overview, and 2D route) and spatialized Tribes audio, find events across recordings, and export MP4 or MKV video clips directly from the studio or from a native Tribes capture.

## Requirements

- Install the .NET 8 SDK or a compatible newer SDK.
- Use Edge or Chrome.
- For MP4/MKV clip export and capture preparation, use FFmpeg with H.264 and AAC encoding support. Put FFmpeg on the search path or supply `--ffmpeg`. On Windows, the studio automatically detects FFmpeg and FFprobe in the standard Shotcut installation folder.
- Optional: for original-engine playback, supply a Windows Tribes installation folder that supports `+exec` and `playDemo`.

## Start the studio

1. Open a terminal in the project folder.
2. Run:

```powershell
dotnet run --project T1DemoStudio.csproj
```

Optional flags:
- `--tribes "C:\Games\Tribes"` to enable **Play in Tribes**
- `--ffmpeg "C:\Tools\ffmpeg.exe"` to select a specific FFmpeg binary
- `--no-browser` to print the local address without opening a browser window

To build a standalone Windows executable, run `dotnet build -c Release`. Drop `.rec` files directly onto `bin\Release\net8.0\T1DemoStudio.exe`.

## 3D Viewer & Camera Switching

Drop one or more `.rec` files onto the page. When a local Tribes installation is detected (via `--tribes`, `TRIBES_HOME`, common Windows install folders, or the **Tribes assets** button in the top bar), the studio loads the original terrain (`.ted`), building interiors (`.dis`), player/weapon/structure models (`.dts`), and textures directly from your local Tribes `base\` archives into the browser WebGL viewer.

- **Recorded (`1`)** — follows the original recorded 1st-person player or observer camera.
- **3rd Person (`2`)** — chase camera behind the focused player. Drag to orbit around the player; scroll to zoom (`3 m`–`60 m`).
- **1st Person (`3`)** — eye-level POV of any player chosen in the **Focus** dropdown.
- **Free Cam (`4`)** — fly freely through the match: `WASD` (or arrows) to move, `Space`/`E` up, `Q`/`C` down, `Shift` fast, `Alt` slow, drag to look, scroll to dolly.
- **Overview (`5`)** — tactical 3D orbit camera centered on the action. Drag to orbit, scroll to zoom.
- **2D Heatmap / Route (`6`)** — top-down match heatmap and player routes with **By Team**, **By Player**, and **Density** color modes, team/player filtering, map structures, flag markers, and live playhead positions.
- Press `C` to cycle camera modes, `Space` to play/pause, `M` to mute/unmute, `[` / `]` to set clip in/out, and `Left`/`Right` to jump ±5 seconds.
- Press `B` (or **◀ Panel**) to collapse the side panel; the choice is remembered. Press `F` (or **Fullscreen**) for fullscreen playback with an auto-hiding transport bar; `Esc` or `F` exits.
- Players play their stock DTS sequences from the recorded state (run, side, back, jet, fall, crouch, death, piloting), weapons play activation/spin/fire/reload, and jetting armors show their stock `lflame`/`mflame`/`hflame` with exhaust smoke. The first-person weapon is mounted at the armor's hand node relative to its eye, as the game does.
- The HUD is the stock layout drawn from your installation's own `hudtrans`, `HH_`/`HJ_`, `I_*`, `ammoSh`, `Compass`, `ping` and flag bitmaps and its PFT fonts (`fonts.vol` page bitmaps on 1.11, `.pft.000.png` pages on 1.40).
- **IFF** markers and **Names** are each **In game**, **Always**, or **Off**. In game follows Tribes: first person only, a marker for each player the recorder's team has on its sensors with nothing in the way, and the name and health of the one under the crosshair, or of a station, sensor or turret of the recorder's own team. Always puts them over every player in any view, for movies and overviews.
- Turrets open, turn to their target, recoil as they fire and close again, as the recording has them. While the recorder steers one, the recorded view is the turret's.
- Doors and elevators move, and force fields fade, as the recording has them.
- Rain and snow fall as in the game, and are gone deep inside buildings.
- Toggle **Trails** and **Projectiles**, adjust **FOV**, or control **Volume / Mute** for spatialized 3D Tribes sound effects and voice packs (loaded directly from your local `sound.vol`/`sound.zip` and `voices\` archives).

## Find a moment & build a cut list

1. Select an event type or enter search text across all open recordings.
2. Select a result to jump there with automatic `-5 s` / `+3 s` clip limits.
3. Refine with **Set in** / **Set out** and click **Keep clip** to add to the cut list (overlapping ranges merge automatically).
4. Use **Save cut list** / **Open cut list** to persist cut lists as JSON.
5. **Export chat (.txt)** downloads the open recording's team and global chat, one line per message with its time. Sound tags (`~wyes`) stay in the text; the side panel shows them in blue.

Event notes: **Midair**, **Kill**, and **Capture** events come from server reports (mod-dependent). **Death** uses server reports or player ghost state changes. **Trigger** marks local fire-button presses. **Midair mention** matches "midair" / "mid-air" in game text. If an unsupported packet stops world decoding, the studio reports the stop time and continues recovering later messages and input records.

## Export MP4 / MKV clips

### Direct 3D studio export (no capture required)
1. Pick any camera mode (including **3rd Person** or **Free Cam**), focus player, resolution (`480p` / `720p` / `1080p`), and frame rate (`30 fps` / `60 fps`).
2. Leave **Export source** on **3D View**, choose **MP4** or **MKV**, and click **Export**. When local Tribes sound archives are available and audio is unmuted, spatialized Tribes sound effects and voice packs are automatically mixed as stereo AAC audio into the exported clip.
3. To stitch every range in the cut list into a single highlight reel, click **Export cut list**.

### A shorter .rec
Choose **REC (Tribes demo)** as the format and click **Export**: the range between **in** and **out** becomes a recording of its own that this studio and Tribes open. **Export cut list** downloads one `.rec` per clip. From a terminal:

```powershell
dotnet run --project T1DemoStudio.csproj -- --clip "C:\Demos\match.rec" 294.5 360 "C:\Demos\clip.rec"
```

### Original-engine capture & export (with original game graphics and sound)
1. Click **Play in Tribes** to launch the recording in `Tribes.exe` (fast-forwards to the selected timeline position and cleans up temporary files when the game exits).
2. Click **Record window** to capture via the browser, or record in OBS and click **Open capture**.
3. Align **Video time at demo zero (s)** if the video and demo start at different times, select **Attached Video** as the export source, choose **MP4** or **MKV**, and click **Export**.
4. Use **Show 3D view / Show video capture** to switch between the 3D replay and the attached video at any time.

## Read the index from a terminal

```powershell
dotnet run --project T1DemoStudio.csproj -- --index "C:\Demos\match.rec"
```

Writes JSON containing metadata, events, route points, and the decoded 3D scene (`Players`, `Statics`, `Actors`, `Controls`, `Bounds`) to standard output. Browser upload limit is 128 MiB per recording.

## Online deployment (GitHub Pages)

T1 Demo Studio can also run purely in the browser as a static site (via `.NET 9` WebAssembly in `Wasm/T1DemoStudio.Wasm.csproj`), supporting Format 1.0, 1.1, and 1.2 `.rec` files with zero server backend.

1. In GitHub repository settings, open **Settings -> Pages** and set **Source** to **GitHub Actions**.
2. Push to `main` (or run the **Deploy T1 Demo Studio to GitHub Pages** workflow). The workflow builds `Wasm/T1DemoStudio.Wasm.csproj`, combines `_framework/` with `wwwroot/`, and deploys to GitHub Pages.
3. Optional — bundle a stock Tribes 1 asset pack so visitors get 3D terrain, buildings, models, HUD, and sound automatically on demand (only one format — `.zip` or `.vol`, plus `.ted` — is needed for every recording format):

```powershell
python scripts/pack_stock_assets.py --tribes "C:\realstocktribe" --out stock-t1-base.zip
gh release create stock-t1-base stock-t1-base.zip --title "Stock Tribes 1 Assets" --notes "Stock base pack for GitHub Pages"
```

Re-run the Pages workflow after uploading the release. Visitors can also load or drag-and-drop local mod/custom map `.vol`/`.zip`/`.ted` files directly in the browser without uploading anything.

## License

See [LICENSE](LICENSE) for the GNU General Public License version 3. See [THIRD-PARTY.md](THIRD-PARTY.md) for the decoder notice. Supply your own game installation and recordings.
