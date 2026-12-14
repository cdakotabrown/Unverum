# Unverum

An updated version of [Unverum Mod Manager](https://github.com/TekkaGB/Unverum) with some new features and bug fixes.

Unverum downloads, installs, updates and manages mods for Unreal Engine 4 anime games, with GameBanana integration (a built-in mod browser, 1-click installs and mod update checks). The name comes from *verum*, Latin for "real".

## What's new in this version

- New **Characters** tab for Guilty Gear -Strive-: see which mod fills each character's color slots and parts, save presets, and browse a GameBanana marketplace of files that fit, with conflicts shown before you download.
- Mod update checks work better with large mod lists. They're split into smaller requests and retried if GameBanana is slow, which should avoid the "504 (Gateway Timeout)" error.
- Mod updates are only checked when you click Update Mods. To check on every launch again, set `"CheckModUpdatesOnLaunch": true` in Config.json while Unverum is closed.
- Mods that were removed from GameBanana are skipped during update checks instead of stopping the whole check.
- Mod updates are extracted to a temporary folder first, so a failed download shouldn't affect the installed mod.
- Downloads retry after interruptions and time out if they stall.
- The Mod Browser loads categories faster and shows clearer error messages.
- Buttons are disabled while Setup, Build or an update check is running, so they can't overlap.
- Settings are saved with a backup copy, and restored from it if Config.json gets damaged.
- Build checks that it's working in the right folders before clearing them.
- UE4SS is updated to v4.0.0, and Blueprint (LogicMods) mods now switch on the UE4SS loader they need.
- Updates to Unverum itself come from this repo's [releases](https://github.com/cdakotabrown/Unverum/releases).
- Faster in general: the mod list refreshes quicker, and Mod Browser images are smaller and cached.
- Runs on .NET 10, with updated libraries.

## Supported Games
- Dragon Ball FighterZ
- Dragon Ball Sparking! ZERO
- My Hero One's Justice 2
- Granblue Fantasy: Versus
- Granblue Fantasy Versus: Rising
- Guilty Gear -Strive-
- Jump Force
- Kingdom Hearts III
- Scarlet Nexus
- Tales of Arise
- Demon Slayer: The Hinokami Chronicles
- THE IDOLM@STER STARLIT SEASON
- Shin Megami Tensei V
- The King of Fighters XV
- DNF Duel

## Download
Grab the latest `Unverum-vX.Y.Z.zip` from the [Releases page](https://github.com/cdakotabrown/Unverum/releases/latest), extract it anywhere, and run `Unverum.exe`. After that, Unverum updates itself.

## Getting Started
### Prerequisites
Install the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64) if you don't already have it. Unverum will tell you if it's missing.

### Building from source
Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), then:
```
git clone https://github.com/cdakotabrown/Unverum.git
cd Unverum
dotnet build Unverum.sln -c Release
```
The app is built to `Unverum/bin/Release/net10.0-windows/Unverum.exe`.

### Development
- **Tests:** `dotnet test` runs everything, including live checks against GameBanana and GitHub. Use `dotnet test -- --filter-not-trait "Category=Live"` to run offline.
- **Adding a game:** add a row to `Unverum/Games.cs` and a matching `GameFilter` value, plus its Setup logic.
- **Releasing:** bump `<FileVersion>` in `Unverum/Unverum.csproj`, then push a matching tag (e.g. `v2.7.1`). GitHub Actions builds, tests and publishes the release, and installed copies offer the update on their next launch.

### Before you start
If your game already has mods installed, move them into Unverum's Mods folder for that game (use the **Open Mods Folder** button), one folder per mod. The mod list is built from those folder names.

> **Warning:** Every time you click **Build**, Unverum empties the game's `~mods` folder. Back up or move anything you have in there before setting up Unverum.

### Setup
Choose your game from the dropdown, click **Setup**, and select the game's exe when asked. Unverum handles the rest and tells you when setup is complete.

### Installing Mods
There are three ways to install mods:
1. The built-in **Mod Browser** tab, which downloads mods from GameBanana
2. **1-click install** buttons on the GameBanana website
3. Downloading mods from other sites (Nexus, VideoGameMods, etc.) and extracting them into your Mods folder

### Managing Mods
Drag rows to set priority (top wins), tick the mods you want, then click **Build**. Once the build finishes, click **Launch**.

### Updating Mods
Mods installed from GameBanana (via the Mod Browser or 1-click install) can be updated in place. Click **Check for Updates** to check every mod for the currently selected game.

### Characters tab (Guilty Gear -Strive-)
- **Slots:** one card per color slot and part (body, head, hat, weapon, fx, voice, bgm), showing which mod fills it. This comes from reading the paks, not from mod names. Save combinations as presets.
- **Marketplace:** GameBanana files that fit each character, from a catalogue of what each file really replaces. Tick files to plan a loadout, see conflicts before downloading, then download only those files.
- **Update catalog** fetches the latest catalogue. The catalogue is built by the scripts in `tools/gbcache`.

## Game Specific Functionalities
### Dragon Ball FighterZ
Included in the Unverum download is Lean's materials that some DBFZ mods utilize. It would be best to keep that as the highest priority as enabled. Note that the Costume Patcher mod is integrated with Unverum. On setup, the exe is patched and the placeholder costume files are always placed as the lowest priority on build.

### My Hero One's Justice 2
Only implemented with My Hero One's Justice 2 is the option to undo the setup by clicking the Setup button again.  This will rename the pak and sig files so that mods can no longer be used.

### Shin Megami Tensei V
Shin Megami Tensei V is the only UE4 game on Switch supported on Unverum so far. To accommodate, the setup requires more steps than just selecting the exe of the game.  If setting up for emulator, it'll prompt you to select the exe for the emulator, Yuzu or Ryujinx. Then it'll ask you the path for the dumped game itself.  

For both Hardware and emulator setups it will ask you to provide the output folder. You can easily find this on emulator by right clicking the game and selecting "Open Mods Directory" for Ryujinx or "Open Mod Data Location" for Yuzu.

For hardware, you'll have to set up a folder called `atmosphere\contents\[title id]` on your SD card and select that as the output.

The title ids for the game are as follows:
- `010063B012DC6000` USA 
- `0100B870126CE000` Europe 
- `01006BD0095F4000` Japan 
- `010038D0133C2000` Asia (HK/TW) 
- `0100FB70133C0000` Korea

Note that mods will go under a subfolder called Unverum Mods so that any other mods aren't interfered with when the build process resets the directory.

.pak files will automatically be put in the correct directory under romfs and .pchtxt and .ips files will automatically be put in the correct directory under exefs. Any Sound folder found in a mod folder will be copied and pasted as is over `.../Unverum Mods/romfs/Project/Content/Sound`

## Costume Patching for ArcSys Games
Unverum automatically installs DeathChaos's costume patches for Dragon Ball FighterZ, Guilty Gear -Strive-, and DNF Duel. For more information check out these pages:
- https://gamebanana.com/mods/435009
- https://gamebanana.com/mods/436925

## UE4SS
Unverum is also capable of installing UE4SS mods. Anything in a LogicMods folder will go in the proper LogicMods folder location and anything in a `ue4ss` folder will go in the proper ../Binaries/Win64/Mods folder. The mods.txt file in the mods folder will also be automatically edited to enable all of the added mods.

## Text Patching
As of v1.2.0, Unverum now supports modularly patching specific parts of REDAsset.uexp/uasset which contains all the text for Dragon Ball FighterZ, Guilty Gear -STRIVE-, Granblue Fantasy: Versus, Granblue Fantasy Versus: Rising, and DNF Duel.  Unverum looks for a text.json in each mod folder. 

An example of how it's setup would be:
```
{
  "Entries": [
    {
      "header": "CHARA_NAME_L_HTN",
      "text": "Pepsiman"
    },
    {
      "header": "CHARA_NAME_S_HTN",
      "text": "Pepsiman"
    },
    {
      "header": "CHARA_NAME_DEMO_HTN",
      "text": "Pepsiman"
    }
  ]
}
```
This example replaces each instance of Hit with Pepsiman in the game DBFZ.

You can put as many entries as you want.  The headers can be found in the hex of REDAsset.uexp which are followed by the text that goes with it.  You would want to put the header of the part you would want to replace.  The text property is what you would want to replace the text that goes with the header specified.

Note that for each game update, Unverum would have to update the base files used to match the current version of the game.  If you're tech savvy enough, you can manually replace the files found under the Resources folder if I take too long.

## FAQ
### Are music/splash/movie mods supported?
Yes. It'll look for .awb, .mp4, .bmp, .uasset, and .usm files to replace within the Content folder.  The files will be replaced only if they have the exact same name.

### Is this safe? My antivirus is getting set off.
Yes this application is safe. Antivirus tends to trigger false alarms, especially due to it needing to be connected to the internet in order to be compatible with 1-click installations. You can check out the source code for yourself if you're suspicious of anything.

### Why won't Unverum open?
I made it so only one instance is running at a time so if it's already running, the app won't open. Check to see if you can end the process in task manager or even restart your pc if you don't know how to do that. 

### Why doesn't Unverum have permissions to copy over files?
Try running as administrator or checking to see if any antivirus is preventing the application from operating on files.

### Why aren't my mods showing up after checking them?
Please make sure you pressed build after selecting your loadout and before launching the game.
