# AirronExile

A Windows single-file Path of Exile 2 Mod/Addon Manager, Live-Economy High-Value Loot Filter Generator, Non-Activating Price-Check Overlay, and Exalted-Making Toolkit.

## GGG Terms of Service Safety

AirronExile is built to stay strictly within Grinding Gear Games' rules:
- No memory reading
- No DLL injection or client patching
- No multi-action macros or automation
- Uses standard GGG `.filter` files in `%USERPROFILE%\Documents\My Games\Path of Exile 2\`
- Uses passive clipboard watching (`Ctrl+C`) or a single `Ctrl+C` clipboard read on hotkey press (`Ctrl+D` / `F2` / `Alt+D`), rendered in a Win32 `WS_EX_NOACTIVATE` overlay that never steals focus from Path of Exile 2.

## Quick Start (v1.1.0)

1. Download `AirronExile.exe` from the [Latest Release](https://github.com/airronkennedy/airron-poe2/releases/latest).
2. Run `AirronExile.exe` and click **1-Click Setup (Sync Prices + Install Filter + Start Overlay)** at the top.
3. In Path of Exile 2:
   - Open **Options -> Graphics** and set Display Mode to **Windowed Fullscreen**.
   - Open **Options -> Game -> Item Filter**, pick `AirronExile_HighValue`, and click **Reload**.
4. Hover any item in-game and press **`Ctrl+C`** (recommended, zero key conflict) or **`Ctrl+D`** to view its live price, click **Copy ~b/o ...** for fast selling, or open Trade2 search.

## What's New in v1.4.1

- **All Waystones Marked:** Every Waystone is now shown on all four strictness levels. T15+ stays Cyan, T11-14 stays Purple and now also gets a Purple beam. T6-10 Waystones get a blue label, blue border, Blue Square minimap icon, Blue beam, and a soft sound. T1-5 Waystones get a white label, white border, White Square minimap icon, White beam, and a soft sound. Unique Waystones below T15 are always shown with unique styling, even on Uber Strict.

## What's New in v1.4.0

- **Background Price Auto-Refresh:** AirronExile refreshes live PoE2 prices in the background on a timer (30m, 1h, 2h default, 3h, or 6h). If the price sites are down or rate limited, it keeps your current prices and tries again next interval.
- **Automatic Loot Filter Rebuild:** When auto-rebuild is on and AirronExile_HighValue.filter is already installed, the filter is rebuilt with the new prices. It is only rewritten when the rules actually changed (the generated timestamp line is ignored), and it is written safely through a temp file.
- **Quiet Reload Nudge:** When the filter rules changed, a small non-activating notice appears in the bottom-right corner above the taskbar: "Filter updated - Press Reload in PoE2 (Options > Game > Item Filter)". It never takes focus from PoE2 and closes on its own after about 7 seconds, or when you click it. AirronExile never presses Reload for you.
- **Price Spike Alerts:** The notice lists the top movers when an item worth tracking moves by at least 25% and at least 10 Exalted, or the Divine to Exalted rate moves by at least 15%. Nothing pops up when nothing meaningful changed.
- **New controls** on the High-Value Loot Filter tab: "Auto-refresh prices in background", the interval dropdown, "Auto-rebuild filter & nudge to reload", "Show price spike alerts", and a "Last refresh / Next refresh" status line.

## What's New in v1.1.0

- **Fixed PoE2 Focus / Minimize Issue:** Overlay now uses `ShowActivated="False"`, `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST`, `ShowWindow(SW_SHOWNOACTIVATE)`, and `WM_MOUSEACTIVATE -> MA_NOACTIVATE` so it never steals focus or minimizes PoE2.
- **Auto-Clipboard Mode (`Ctrl+C`):** Passively listens to clipboard updates via `AddClipboardFormatListener` so pressing PoE2's built-in `Ctrl+C` immediately pops up the price card beside your cursor.
- **1-Click Setup + Visual Filter Color Key:** Sync prices, install the loot filter, and start the overlay in one click, with an in-app color key showing every drop tier.
- **Fast Sell `~b/o` Copy + Rare Sell Advisor + Make Exalted Tab:** Instant ~92% fast-sell stash notes, Rare item sell advice (`PRICE CHECK ON TRADE2`, `LIST IN DUMP TAB`, `LIKELY VENDOR`), Live High-Value Drop Watchlist with 7d trends, Instant Currency Converter, and Session Loot & Sell Log.

## Automatic Updates (v1.2.2)

Starting with v1.2.2, AirronExile updates itself. On startup it checks GitHub Releases, downloads the new AirronExile.exe to your Temp folder, checks it downloaded cleanly, replaces the running AirronExile.exe in place, and relaunches the new version. You do not need to download it by hand again.

You can turn this off with the "Auto-Update App on Startup" checkbox in the Mods & Addons tab. When it is off, the update banner shows an "Update Now" button that runs the same in-place update.

Versions before v1.2.2 do not have the self-updater, so you need to download AirronExile.exe one last time to get v1.2.2.

## Update Loop Fix (v1.3.1)

v1.3.0 was built with its AssemblyVersion and FileVersion left at 1.2.2.0. The app read that number, so v1.3.0 thought it was still v1.2.2, saw v1.3.0 on GitHub, updated itself to v1.3.0, and did the same thing again on every restart.

- The app now reads its version from the informational version, which follows the release version, and all version fields are bumped together. The release workflow fails if the built AirronExile.exe is stamped with a different version than the release.
- Version checks strip a leading "v" and treat 1.3, 1.3.0, and 1.3.1.0 correctly.
- A saved attempt log (%LOCALAPPDATA%\AirronExile\update-state.json) allows at most 2 automatic update attempts for the same release within 24 hours. The updater also relaunches with "--updated-to <tag>", so if the app comes back still older than that tag, automatic updating pauses and the banner shows a download link instead of restarting again.
- The update helper waits for AirronExile to exit and for the exe to unlock, keeps the old exe as a backup until the new one is in place and hash-checked, relaunches at most once, logs to %TEMP%\AirronExile-update.log, and always deletes itself.

If you are stuck in the v1.3.0 loop: end every AirronExile.exe in Task Manager, then replace your AirronExile.exe with the v1.3.1 download from the Releases page.

## In-Game Trade2 Check (v1.3.0)

The price overlay can now check live Trade2 listings in the background, without opening a browser tab and without taking focus away from Path of Exile 2.

- Click "Check Trade2" in the overlay to load the LIVE TRADE2 LISTINGS panel: how many are listed, the lowest price, the median price, and the top live listings with how long ago each was posted.
- If the item had no quick price, the copy button fills in a "~b/o" fast-sell price based on the live median.
- Rares and other items without an exact poe.ninja or poe2scout price are checked automatically after Ctrl+C. Turn this off with "Auto-check live Trade2 listings" in the Price-Check Overlay tab.
- The small "Web" button is only there for when you want to open the same search in your browser.
- Results are cached for 60 seconds per item, and GGG rate limits are respected. If Trade2 rate-limits or blocks the request, the panel says so instead of failing.
- Searches use the "Instant Buyout and In Person" status, because the plain "online" status only returns in-person trades and misses instant buyouts.
