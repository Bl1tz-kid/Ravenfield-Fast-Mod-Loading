**If you're unsure how to install Fast Mod Loading, send these two links to an AI assistant and ask for step-by-step help with Ravenfield on Windows.**

BepInEx — <https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.6>  
Fast Mod Loading — <https://github.com/Bl1tz-kid/Ravenfield-Fast-Mod-Loading>

# Fast Mod Loading

**Ravenfield LZ4 Cache 1.0.0** · Windows x64 · Ravenfield EA41 · BepInEx 5

[Download FastModLoading-1.0.0.zip](https://github.com/Bl1tz-kid/Ravenfield-Fast-Mod-Loading/releases/download/v1.0.0/FastModLoading-1.0.0.zip) · [BepInEx 5.4.23.6 for Windows x64](https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.6/BepInEx_win_x64_5.4.23.6.zip)

**264 mod files, half the wait: 109 seconds down to 54 in our test.**

In four Ravenfield EA41 runs with the same 264 RFC files and four loading threads, mod content averaged 108.6 seconds with caching off and 54.0 seconds with a ready cache (off, on, on, off). Both cache-enabled runs hit 261 of the 264 files. That saved about 55 seconds per repeat load on this setup. The timer covers mod content only, not the entire startup.

Spend less time unpacking the same mods on repeat launches. At the main menu, the plugin makes local LZ4 copies of eligible UnityFS .rfc bundles. On later launches it checks the source and cache file metadata and the Unity version before using a copy. Missing or changed entries load from the original and can be rebuilt. The plugin leaves your Workshop files and game assemblies intact.

**The first launch still loads the originals.** Building the cache uses extra storage, CPU time and disk bandwidth. Results depend on your drive, mods and their compression. This targets startup loading only. It does not speed up Steam downloads or increase in-game FPS.

## Installation

1. Close Ravenfield. In Steam, right-click **Ravenfield → Manage → Browse local files**. Find the folder containing ravenfield.exe.
2. If BepInEx 5 x64 is already working, skip this step. Otherwise extract **BepInEx_win_x64_5.4.23.6.zip** into that folder. Check that winhttp.dll and doorstop_config.ini sit beside ravenfield.exe. Avoid overwriting another loader. Start the game once, reach the menu and quit.
3. Download **FastModLoading-1.0.0.zip** from the link above. GitHub's source archives contain code only. Extract the plugin ZIP and merge its BepInEx folder into the game folder. Keep just one copy of the DLL.
4. Check your cache drive below before launching. The Workshop listing is a guide only. There is no Mutators switch or hotkey.

```text
Ravenfield/
  ravenfield.exe
  BepInEx/
    core/
    plugins/
      RavenfieldLz4Cache/
        RavenfieldLz4Cache.dll
```

## Choose a cache drive

The default is **D:\RavenfieldCache**. Use a dedicated, writable local folder on a fast drive outside Steam, Workshop and game mod folders. Avoid symlinks and junctions. Allow space for the cached library plus temporary copies of the largest mod. LZ4 copies can be larger than the originals. There is no automatic size limit.

**No D drive or low on space?** With the game closed, create or edit **BepInEx/config/local.codex.ravenfield.lz4cache.cfg** as plain text. Make sure the filename ends in .cfg, not .txt. Use the following example with a writable path on your PC. Edit the existing section if it already exists.

```ini
[Cache]
Directory = C:\Games\RavenfieldCache
RefreshInMenu = true
Enabled = true
```

If the default works, the plugin generates its own config. Set **RefreshInMenu = false** to reuse valid copies without building new ones. Set **Enabled = false** to use the original loader. Restart after changes.

## First run and verification

1. Launch normally with your mods enabled. Stay at the main menu. After about six seconds the plugin starts processing missing or changed bundles. It waits for the menu between jobs, so entering a match can delay completion.
2. Open **BepInEx/LogOutput.log**. Look for **Cache enabled for RFC startup loads** and check the path. For a full first build, wait for **Cache build complete**. Large collections can take a while. Progress is logged every 25 successful builds.
3. Quit and relaunch with the same mods. Find **Cache results** in the new log. **hits** counts cached loads, **originals** counts original loads and **fallbacks** counts retries after a cache problem. The **lookup** time measures file selection only.

One local run recorded **253 hits, 1 original and 0 fallbacks**. This confirms cache use. To measure the benefit on your PC, compare time to the main menu with the same mods and a completed cache, toggling Enabled between restarts.

## Troubleshooting and removal

- **No log or plugin line** — Check BepInEx 5 x64 and the folder layout. Watch for a nested BepInEx/BepInEx folder.
- **No hits on a repeat launch** — Check the configured drive, free space, write access, RefreshInMenu and the build summary. Updated mods and unsupported bundles can use originals. No build summary is expected when nothing needs rebuilding.
- **Loader warning or crashes** — Disable the plugin and retry. Game updates or other plugins patching the same loading methods can cause conflicts. If the plugin reports that the native loader will be used, check version compatibility.
- **Clear or move the cache** — Close Ravenfield first. Remove only the generated contents of your dedicated cache folder. Old entries can remain after unsubscribing. Changing Directory does not move existing files. Leave original mods intact.
- **Uninstall** — Close the game and move RavenfieldLz4Cache.dll outside BepInEx/plugins. Optionally remove its config and dedicated cache. Keep BepInEx if other plugins need it. Unsubscribing from the guide does not remove the DLL.

## Package contents

The plugin ZIP contains the DLL and this guide. BepInEx, game files, mods and cached data are excluded. The repository includes the plugin source in RavenfieldLz4Cache.cs and CacheStore.cs. SHA256SUMS.txt on the release page verifies the ZIP.
