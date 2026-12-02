# SMP Hair Auto

Adds SMP physics (FSMP / hdtSMP64) to every non-SMP hair installed in Skyrim Special Edition, on the user's own PC. It
reads the installed mods (never changes them) and writes one output mod: rigged hair meshes, their SMP XMLs, a
head-and-neck collider, a BodySlide body-collider set and a small ESL plugin that attaches the colliders to the hair. Named NPCs
who wear a converted hair get the physics and colliders too: the converter patches their baked FaceGen files into the output mod,
no Creation Kit needed.

User documentation: [docs/README-user.txt](docs/README-user.txt) (the README shipped with the release).

## Projects

| Folder | What |
|---|---|
| `smp-hair-tool/` | The converter (console): scan, convert, inspect. .NET 10. |
| `gui/` | `SMPHairAuto.exe`, the WPF window that drives the converter. |
| `smp-hair-tool.Tests/` | xUnit tests. The `HairCheckTests` need local fixtures (`test-fixtures/inspect-old`, converted KS meshes that are never committed) and are reported as skipped without them. |
| `BodySlide/` | The body-collider set (slider sets, groups, shape data), derived from KS Hairdos SMP's collision bodies, included with ousnius's permission under its own names. |
| `tools/check-release.ps1` | Fails when a folder, .zip or .7z contains anything that must not be distributed (hair NIFs, fixtures, reports, build output). |

## Build

Requires the .NET 10 SDK on Windows.

```powershell
dotnet test smp-hair-tool.Tests
dotnet publish smp-hair-tool/smp-hair-tool.csproj -c Release -r win-x64 --self-contained true -o "out/SMP Hair Auto"
dotnet publish gui/SMPHairAuto.csproj -c Release -r win-x64 --self-contained true -o "out/SMP Hair Auto"
```

Then copy `docs/README-user.txt` (as `README.txt`), `LICENSE` (as `LICENSE.txt`) and `NOTICE.txt` into the folder, zip it,
and run `tools/check-release.ps1 -Path <zip>`.

## License

GNU General Public License v3 (see [LICENSE](LICENSE)); third-party notices in [NOTICE.txt](NOTICE.txt). Uses
[nifly](https://github.com/ousnius/nifly) (ousnius) and [NiflySharp](https://github.com/SteveTownsend/niflyswig)
(Steve Townsend), both GPL v3. No KS Hairdos hair assets are included, and none may be added to this repository.
