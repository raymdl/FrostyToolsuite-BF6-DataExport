# Battlefield 6 data export with this branch

This branch is HarGabt's `battlefield6` branch (commit `78f6f1f`, 30 August 2026) plus a
few changes for reading and exporting Battlefield 6 data. It is used for datamining
(reading game values), not for making mods. Nothing here touches the running game.

## What works and what does not

| Area | State |
|---|---|
| Loading BF6 and building the cache | Works with the stock `BF6SDK.dll` from the branch. |
| EBX to XML export (editor plugin and `FrostyCmd`) | Works for every type whose layout still matches the stock SDK. |
| Types changed by a later game update | Not readable. The export writes `<!-- Object could not be loaded (unknown type) -->` for each such object. |
| Regenerating the SDK | **Not possible.** Frosty generates the SDK by reading the memory of the running game, and EA anticheat blocks that. Do not try it against a live game. |
| The SDK generator change in this branch | **Never run**, for the reason above. It compiles; its output is untested. |

The practical consequence: after each game update, more objects fall outside the stock
SDK. `SharedTypeDescriptors.ebx`, which the game ships and Frosty writes into its runtime
folder when the cache rebuilds, holds the real layout of every type. Reading raw EBX
against that file is the reliable route; this branch only gets the raw files and the
still-readable XML out.

Two scripts in the [BF6 Weapon Analyzer](https://github.com/raymdl/BF6-Weapon-Analyzer)
repository cover that route:

- [`scripts/frosty-collect-raw.ps1`](https://github.com/raymdl/BF6-Weapon-Analyzer/blob/main/scripts/frosty-collect-raw.ps1)
  writes the raw EBX files for a list of asset routes, using this build's runtime folder.
- [`scripts/frosty-ebx-decode.py`](https://github.com/raymdl/BF6-Weapon-Analyzer/blob/main/scripts/frosty-ebx-decode.py)
  decodes a raw RIFF EBX file to JSON using only `SharedTypeDescriptors.ebx`, so it does
  not depend on the SDK. Field and class names in its output are hashes, as in the XML.

## Build

1. Install Visual Studio 2022 with .NET desktop development.
2. Open `FrostyEditor\FrostyEditor.sln`. Select `Release - Final` and `x64`. Close the
   retarget window if it appears.
3. Build projects one at a time, never the whole solution. Order: `FrostySdk`,
   `FrostyCore`, `FrostyEditor`, then the plugins you need (`EbxToXmlPlugin`), then
   `FrostyCmd`.
4. If a plugin build fails with `xcopy` exit code 4, the output folder is missing. Create
   `FrostyEditor\bin\Release\Final\Plugins`, build `FrostyEditor`, then build the plugin
   again.

The runtime folder is `FrostyEditor\bin\Release\Final`. It holds `FrostyEditor.exe`,
`FrostyCmd.exe`, `Caches\`, `Profiles\BF6SDK.dll` and `SharedTypeDescriptors.ebx`.

To rebuild only `FrostyCmd` without rebuilding the libraries it references:

```powershell
& "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe" `
  "<toolsuite>\FrostyCmd\FrostyCmd.csproj" /p:Configuration="Release - Final" /p:Platform=x64 `
  /p:BuildProjectReferences=false /p:SolutionDir="<toolsuite>\FrostyEditor\\" /t:Build
```

## First run and game updates

- The first load builds the cache (`Caches\bf6.cache`, about 880 MB). It takes a while.
- After a game update, rename the old cache (for example `bf6-1.4.2.5.cache`) before the
  first run, so Frosty builds a new one. Frosty's in-place cache patching is untested for
  BF6.
- Copy `SharedTypeDescriptors.ebx` out of the runtime folder for every game build you
  care about. The old one cannot be recovered after the game updates.

## FrostyCmd commands

Run from the runtime folder. `<profile>` is `bf6`; `<game>` is the install folder (for
example `C:\Program Files\EA Games\Battlefield 6`). Running `FrostyCmd.exe` with no
arguments prints the usage lines.

| Command | Result |
|---|---|
| `export-ebx <profile> <game> <asset> <output.xml>` | One asset as XML. About 14 s, mostly cache load. |
| `export-ebx-list <profile> <game> <list file> <output folder>` | One XML per line of the list, plus `export-status.tsv`. Loads the cache once. |
| `export-strings <profile> <game> <language asset> <output.tsv>` | Localized strings as `id<TAB>text`. English is `Common/Localization/Languages/fs_us_loc`. |
| `scan-string-usage <profile> <game> <ids file> <output.tsv> [path prefix ...]` | Assets that use the given string ids. Always give path prefixes. |
| `export-textures <profile> <game> <list file> <output folder>` | Texture chunk data (`.bin`) and header fields (`.json`). |
| `export-res <profile> <game> <name-substrings file> <output folder>` | Experimental. Raw dump of resources whose name contains a substring. |
| `list-bundles <profile> <game> <name-substrings file> <output.tsv>` | Bundle membership of matching EBX assets. |
| `export-meshes <profile> <game> <list file> <output folder>` | Experimental. Dumps MeshSet resources and chunks; the OBJ step fails for BF6. |

## Editor additions

- **EBX to XML export:** nested folder selection, exclusion rules by full path or folder
  name (defaults: `_Textures`, `Art`, `Skins`), a 30-second timeout per asset, and output
  written to a temporary file that is renamed only when complete.
- **Tools > Export EBX Manifest:** a list of every EBX asset path. It reads metadata only,
  so it is fast and safe.

## Safety

- **Never export a level `materialgrid_win32` asset to XML.** It used about 50 GB of
  memory and crashed the machine. A timed-out export keeps reading in the background.
- **Run one `FrostyCmd` at a time.** After a failed or slow export, check for a leftover
  process (`Get-Process FrostyCmd`) and stop it before starting another.
- **Check each export for unreadable objects.** Count the
  `Object could not be loaded (unknown type)` comments before trusting a file or a diff.
- **XML numbers follow the Windows region setting.** The XML writer formats `float` and
  `double` values with the system number format, so a system that uses decimal commas
  writes `3,951485`. Export on a system set to a decimal point (for example English
  (United States)) until this is fixed. It applies to the editor plugin and to FrostyCmd.
- **Do not make the reader fall back to the type name for unknown types.** With changed
  layouts the stale SDK offsets give plausible wrong values and no error.

## Changes in this branch

| Commit subject | Files |
|---|---|
| BF6: generate SDK types from the live type descriptors (untested, see above) | `FrostyPlugin/Sdk/ClassesSdkCreator.cs`, `FrostyPlugin/Windows/SdkUpdateWindow.xaml.cs` |
| BF6: read RIFF EBX arrays through the array table and fail closed | `FrostySdk/IO/EbxReaderRiff.cs` |
| EbxToXml: folder selection, exclusion rules, export timeout, EBX manifest | `Plugins/EbxToXmlPlugin/` |
| FrostyCmd: headless export commands | `FrostyCmd/` |
| Add OfflineSdkRepair tool (one-off, kept for reference) | `Tools/OfflineSdkRepair/` |
