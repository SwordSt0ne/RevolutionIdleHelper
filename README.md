# Revolution Idle Helper

A MelonLoader mod for Revolution Idle (Steam) that adds an in-game panel of helper buttons.

![Panel preview](docs/panel-preview.png)

*Mockup built with the panel's exact colours and layout. The in-game font may differ slightly.*

| Button | What it does |
|---|---|
| Add 500M Souls | Adds to your souls (`InventoryData.soul`). The amount is set by `SoulsAmount`. Souls are a 32-bit number in this game, so they cap at about 2.1 billion. The release build has no debug souls function, so the mod changes the value directly |
| Reach Infinity | Calls the game's `InfinityController.ResetInfinity()` |
| Reach Eternity | Calls the game's `EternityController.ResetEternity()` |
| Reach Unity | Calls the game's `UnityController.Unite(zodiac)`. If the zodiac-choice window is open, it uses the zodiac you selected there. Otherwise it picks the rarest zodiac the game is offering |
| Unlock All Achievements | Calls the game's `GameData.UnlockAchievement(id)` for every ID in `Const.ACH_RANGES`. Before unlocking anything, it checks that the total matches `ACH_COUNT`. Rewards and Steam achievements trigger as normal, and Steam achievements can't be locked again |
| Buy All Animals | Open **Eternity > Animals** first. The mod selects each animal and presses the game's own Buy button, repeating until nothing else can be bought. AP cost, unlock order and the owned-animal limit all apply |
| x1,000 Score | Multiplies your current Score by 1,000 |
| x10 Stardust | Multiplies your current Stardust by 10 |
| x10 IP | Multiplies your current Infinity Points by 10 |
| x10 EP | Multiplies your current Eternity Points by 10 |
| Multiplier box | Type any factor, such as `1e6` or `250`, and the four buttons above use it instead. Their labels update to match. Leave it blank to use the defaults |
| Undo | Puts back the last value the mod changed (from Add Souls, the multiply buttons, or the value editor) |
| Auto Infinity / Eternity / Unity | Toggles. Every `AutoPrestigeInterval` seconds (default 5, real time), each one triggers that reset if the game says it is available. If the mod can't find the game's "can I reset?" check, it resets on the timer and says so in the console. It checks the highest layer first and does one reset per tick |
| Value editor | Type `TypeName.MemberName` from the dump file (for example `PlayerData.souls`). Press **Read** to see its value, or type a value and press **Set**. It accepts `1e300`, `1,000,000`, `true` and so on. Big-number types use the game's own parser, so values above 1e308 work if the game supports them |
| Speed x10 | Multiplies the game's time scale by 10. It multiplies whatever the game already sets, so it stacks with Time Flux (up to 600x) |
| Dump game members | Writes `UserData/RevolutionIdleHelper_dump.txt`, which lists the game's methods and fields for configuring overrides |

Press **F8** or the **×** button to hide the panel. When it's hidden, a small **RI Helper** button stays in the top-left corner. Drag the title bar to move the panel; its position is remembered. The **–** button collapses it to just the title bar. The panel scales with your screen height automatically, or you can set `UiScale` yourself (1 = 1080p size).

## Install (prebuilt)

Download the DLL from the [`downloads`](downloads/) folder and copy it into the game's `Mods` folder. The game is an IL2CPP build, and that's what this DLL is built for.

## Build it yourself

1. Install [MelonLoader](https://github.com/LavaGang/MelonLoader) (0.6 or newer) into Revolution Idle and start the game once. This generates the `MelonLoader` folders.
2. Build the mod. This needs the .NET 8 SDK:
   ```bash
   dotnet build -c Release -p:GamePath="C:\Program Files (x86)\Steam\steamapps\common\Revolution Idle"
   ```
   The build detects whether the game is IL2CPP or Mono and copies `RevolutionIdleHelper.dll` into the game's `Mods` folder.
3. Start the game.

## How it finds game code

For Revolution Idle v1.098, the mod uses the exact locations from a member dump:
- Score: `GameData.score`
- Stardust: `InfinityData.stardust`
- IP: `InfinityData.IP`
- EP: `EternityData.EP`
- Souls: `InventoryData.soul`

If a game update moves one of these, the mod falls back to searching by name. The rules below describe that search.

Safety rules:
- The mod never touches shop, purchase or Steam code.
- It never changes values whose names look like IDs or constants.
- It never calls a game function with empty arguments for things it can't supply, such as a zodiac or a list of IDs.

The game has its own anti-cheat class with `PreventSpeedHack`, `ObscuredCheatingDetected` and `BanPlayer` methods. The mod doesn't touch it. Changing values or the game speed may still be noticed, for example on leaderboards.

The mod uses reflection, so it does not depend on exact class names. For each button it searches `Assembly-CSharp` for a likely method, such as `DebugAddSouls` or `DoInfinity`. It then finds a live object to call it on: a static `Instance` singleton, a scene object, or a static reference. The method it picked appears in the MelonLoader console the first time you press each button. The Score, Stardust, IP and EP buttons find the field or property that holds the value (`score`, `stardust`, `infinityPoints`, `eternityPoints`, and similar names) and multiply it. They work with plain numbers and with big-number or anti-cheat wrapper types. The console shows the old and new values.

If a button reports that nothing was found, or the wrong method is called:

1. Click **Dump game members** and open `UserData/RevolutionIdleHelper_dump.txt`.
2. Find the correct method or field.
3. Set it in `UserData/MelonPreferences.cfg` under `[RevolutionIdleHelper]`, for example:
   ```toml
   Override_AddSouls = "DebugManager.AddSouls"
   Override_SoulsFlag = "DebugManager.soulsAdded"
   Override_Infinity = "PrestigeManager.DoInfinity"
   Override_SoulsValue = "PlayerData.souls"
   Override_Score = "PlayerData.score"
   Override_IP = "PlayerData.infinityPoints"
   Override_EP = "PlayerData.eternityPoints"
   ```

Other settings: `UiScale`, `ToggleKey`, `SoulsAmount`, `SpeedMultiplier`, `AutoPrestigeInterval` and `CustomMultiplier`. If auto-prestige picks the wrong check, use `Override_CanInfinity`, `Override_CanEternity` or `Override_CanUnity`.

Some IL2CPP builds strip Unity's text boxes. If that happens, the multiplier box and the value editor show their values from `CustomMultiplier`, `EditorMember` and `EditorValue` in `MelonPreferences.cfg` instead. Edit them there; the mod re-reads the file when you press Read or Set.

Back up your save before using the reset or unlock buttons.
