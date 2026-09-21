# fivem-house-cleaning

High-performance, automated stream cleaner and collision auditor daemon for FiveM servers written in modern C# (.NET Standard 2.0 / C# 12).

## What it does

1. **Zero-Configuration Daemon**: Runs automatically in a background worker task (`Task.Run`) when the server starts and hooks into `onResourceStart` when resources restart. **Zero main thread hitches (0.00 ms game tick impact)**.
2. **Auto-Quarantine Stream Junk**: Safely moves unwanted non-streaming files out of any resource's `stream/` directory into a local `_quarantine/` folder without deleting them permanently:
   - 3D modeling & editor files (`.cwproj`, `.blend`, `.fbx`, `.obj`, `.max`, etc.)
   - Source archives & raw images (`.zip`, `.rar`, `.png`, `.jpg`, `.dds`, etc.)
   - Documentation & loose text (`.txt`, `.md`, `.pdf`, `.xml`, etc.)
   - OS junk (`.DS_Store`, `Thumbs.db`, `.gitkeep`)
   - Empty/corrupt YMAP files (such as 712-byte 0-entity CodeWalker templates)
   - Generic redundant `_manifest.ymf` files in resources that lack custom `.ytyp` definitions
3. **Quarantine Audit Trail**: Writes a JSON audit log (`_quarantine/manifest.json`) in each cleaned resource detailing what was moved, when, and why.
4. **Collision & Conflict Detection**: Scans the unified FiveM streaming namespace across all resources:
   - Detects **Cross-Resource Collisions** (different resources streaming files with the same name).
   - Detects **Internal Collisions** (duplicate assets nested within subdirectories of the same resource).
   - Detects **Duplicate Resources** (warns when two resources share multiple identical streaming files).

## Installation

### Pre-built (Releases)
1. Download `house_cleaning.zip` from the [Latest Release](https://github.com/VIRUXE/fivem-house-cleaning/releases).
2. Extract into your server's `resources/` folder as `resources/house_cleaning`.
3. Add `ensure house_cleaning` near the top of your `server.cfg` / `resources.cfg` (before your maps and vehicle packs).

### Building from Source
Requirements: [.NET SDK 8.0+](https://dotnet.microsoft.com/download)

```bash
cd resources/house_cleaning
dotnet build -c Release
```

The output assembly `HouseCleaning.net.dll` will be built directly into the resource folder.

## License

MIT
