# Unverum (Updated Fork)

**The most updated, maintained version of Unverum Mod Manager.** This fork of [TekkaGB/Unverum](https://github.com/TekkaGB/Unverum) fixes long-standing crashes and bugs in the original and keeps it running on a supported version of .NET.

Unverum is a mod manager that downloads, installs, updates and manages mods for Unreal Engine 4 anime games, with GameBanana integration (built-in mod browser, 1-click installs and mod update checks). The name comes from *verum*, Latin for "real".

## What's fixed in this fork

- **Update checks no longer crash with "504 (Gateway Timeout)"** when you have a lot of mods. The original asked GameBanana about ~200 mods in one request, which times out. Unverum now checks in small batches, retries when GameBanana is slow or busy, and never crashes the app if a check fails.
- **Deleted mods no longer break update checks.** One mod removed from GameBanana used to make the whole check fail. It is now skipped with a warning.
- **Updates can't land on the wrong mod.** Update results are matched to each mod by its GameBanana ID instead of by position in a list.
- **A failed download or bad archive no longer wipes the mod being updated.** Updates are downloaded and extracted to a temporary folder first, and the old files are only replaced once that succeeds. Error pages are never saved as mod archives.
- **More reliable downloads.** Stalled downloads time out instead of hanging forever, interrupted downloads restart automatically, and size mismatches are detected.
- **Faster Mod Browser startup.** Categories load in parallel instead of 45+ requests one after another.
- **Clearer error messages** ("couldn't connect", "GameBanana's servers are having trouble", "rate limited") instead of raw exceptions.
- **No more double-clicks into broken states.** Setup, Build, Update and game switching can't overlap, and the controls always come back afterwards, even after an error. Launch stays disabled until the game is actually set up.
- **Mod Browser fixes.** Slow responses can no longer overwrite newer results, filters can't get stuck, and the image viewer no longer crashes on mods without images.
- **Safer 1-click installs and dialogs.** Malformed 1-click links are rejected cleanly, progress windows always close, and a second copy of Unverum exits properly instead of lingering in the background.
- **UE4SS 4.0 and working Blueprint mods.** The bundled UE4SS is updated from 3.x to v4.0.0, and builds that include LogicMods now switch on UE4SS's BPModLoaderMod, which the original left off, so Blueprint mods never loaded.
- **Runs on .NET 10** (the original targets .NET 6, which is out of support), with updated dependencies including a SharpCompress version without known vulnerabilities.

- **Self-updates come from this fork.** Unverum checks this repo's [GitHub releases](https://github.com/cdakotabrown/Unverum/releases) on launch, so updating never replaces the fork with the original version.
- **Config.json can't be corrupted by a crash.** Settings are saved atomically with a backup, and an unreadable config is restored from the backup instead of silently resetting your setup and loadouts.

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
