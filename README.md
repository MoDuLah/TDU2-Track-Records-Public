# TDU2 Track Records Public

A Windows companion for Test Drive Unlimited 2. Log laps and event results, browse
tracks and dealerships, see your best times in Power Laps, and sync garage mileage
and objective progress from your game save. The public edition omits Drag Stats,
Drag Attempts, Brake Attempts, and the Vehicle Management editor.

## Run the Windows release

Extract the complete Windows ZIP to a writable folder and run
`TDU2 Track Records Public.exe`. Keep the DLLs, the `Decoder` folder, and
`database.seed.db` with the executable. The app needs .NET Framework 4.8.
The bundled decoder reads TDU2 saves without modifying them.

The included catalogue starts with no lap records and zero mileage on all 208 cars.
On first launch the app copies the seed to
`%LocalAppData%\MoDuLah\TDU2 Track Records\database.db`. Subsequent releases leave
that database in place. If you already logged laps in public v2.4.0, back up its
`database.db` from beside the old executable. Before your first 2.5 launch, copy that
file to the new location if there is no database there. Keep both copies if you
already have a database at the new location.

Dealership cards show the main exterior colour from the bundled TDUWorld
catalogue. Hover over a swatch for the game’s finish name and extra cost.
Stripes, sideblades, metallic, pearl, and texture effects can look different in
game. A question mark indicates that the main body colour could not be resolved.

## Live event recording

With Track Records open, start TDU2 and use **Live game** on the Events tab
to see recorder activity and review recent results. On supported game builds,
Track Records can capture checkpoints live and match them to the saved finish,
including runs that did not set a new best. Click a Power Laps row to compare
captured checkpoints or review saved speed-camera readings.

The recorder detects road surface automatically. It records Mixed when it can
estimate dry and wet portions across the run. A finish-only reading is shown
separately. Power Laps displays gearbox and driver-aid badges when these settings
are known. Use **Saved results** to add them to earlier runs. Vehicle Record PB
includes captured results for the selected car's VIN.

## Updates and database maintenance

Settings has an on-demand check for GitHub releases, verified update downloads,
and SQLite integrity, backup and optimisation tools. Update downloads are staged
in a separate folder beside the active database. For releases that include
individual update assets, Track Records downloads only files whose SHA-256 hashes
differ from the installed files. The Windows ZIP is the fallback. A schema
comparison suggests a data migration when a release expects a different schema.

## House photos and map details

The optional local house media pack adds the three real-estate photos, area badges,
furniture counts and a road map with each property marked. Generate it from your
installed game using Python with Pillow (`python -m pip install Pillow`):

```powershell
python tools/export_house_media.py "C:\path\to\Test Drive Unlimited 2" "C:\path\to\Track Records\HouseMedia"
```

Place `HouseMedia` beside the executable. The bundled exterior photos are used
when the local pack is unavailable.

## Build from source

Install Visual Studio with the **.NET desktop development** workload and the
**.NET Framework 4.8 targeting pack**, plus Python with PyInstaller
(`python -m pip install pyinstaller`). From PowerShell, run
`./build_public_release.ps1` to build the decoder and the application and create the
portable ZIP in `artifacts`. See [third-party notices](THIRD_PARTY_NOTICES.md) for
the decoder licence.

To enable individual update downloads, attach the files inside the generated
`*-update-assets` folder to the same GitHub release as the Windows ZIP.
