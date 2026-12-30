# Yesla - Assisted Driving For Schedule I

> 🛟 **Need help or found a bug?** Get support at [support.doodesch.de/yesla](https://support.doodesch.de/yesla).

📖 **Documentation:** [docs.doodesch.de/mods/yesla/](https://docs.doodesch.de/mods/yesla/)

**Download:** [Nexus Mods](https://www.nexusmods.com/schedule1/mods/2880) · [Thunderstore](https://thunderstore.io/c/schedule-i/p/DooDesch/Yesla/) · [GitHub Releases](https://github.com/DooDesch-Mods/ScheduleOne-Yesla/releases)

> 🕕 **Updates on Thunderstore:** To avoid flooding Thunderstore with small releases, I upload there at most once a day, so it can be a bit behind. If you want the newest version right away, get it from [Nexus Mods](https://www.nexusmods.com/schedule1/mods/2880) or [GitHub](https://github.com/DooDesch-Mods/ScheduleOne-Yesla/releases/latest).

![Version](https://img.shields.io/badge/version-1.3.1-blue)
![Game](https://img.shields.io/badge/game-Schedule%20I-purple)
![MelonLoader](https://img.shields.io/badge/MelonLoader-0.7.5+-green)
![Status](https://img.shields.io/badge/status-beta-yellow)
[![Discord](https://mods.doodesch.de/img/badge.svg)](https://mods.doodesch.de) [![Polyfill](https://polyfill.doomods.com/badge/yesla.svg)](https://polyfill.doomods.com/mod/yesla)

[![MLVScan Yesla.dll](https://mlvscan.com/attestations/att_LmBCFWj26fNblzXeWgWjBxGX/badge.svg)](https://mlvscan.com/attestations/att_LmBCFWj26fNblzXeWgWjBxGX)

![Yesla Assisted Driving](https://raw.githubusercontent.com/DooDesch-Mods/ScheduleOne-Yesla/main/docs/img/header.jpg)

> An electric sedan for Schedule I that drives you where you send it.

## What it does

Jeremy at the dealership sells the **Yesla Model 3** for $60,000. It hums instead of running an engine, does
0-50 km/h in 3.4 seconds, takes paint like any other car, and is saved with the game.

**Yesla Assisted Driving.** Pick a destination in the Yesla phone app: a point on the map, one of your
properties, a customer, a dealer, a shop, or the target of your current quest or deal. Sit in the driver seat
and press **Y**. The car takes the fastest route and drives around active police checkpoints. It keeps to speed
limits, brakes early for bends, signals before it turns, stops at red lights, waits at zebra crossings and for
traffic. At the destination **Autopark** takes a free parking spot or pulls over at the kerb. Steering,
throttle or brake, or pressing **Y** again hands control back at once.

**Drive profiles** in the app: Chill, Standard and Mad Max. Mad Max ignores speed limits and red lights.
Autopark backs in by default; the app can switch it to nose in.

**First-person view** in the car with **V**: a detailed cabin, and the driving visualisation on the centre
screen.

**Driving visualisation.** **N** cycles panel, full screen and off. It shows your own car, the road lanes, the blue route,
cars, people, buildings, zebra crossings, parking spots, traffic lights with their colour, your speed, the speed
limit and the next turn.

**Phone app**, owner only:

- A map with search, your route on it, and **Send to car**.
- **Actual Super Summon** - the car drives itself to you and follows you while you walk. If you stand where no
  car can reach, it stops at the nearest road.
- **Go to target** - the empty car drives to your destination and parks there.
- **Honk and flash the lights.**
- **Lock** - nobody gets in, not even NPCs.
- **Sentry Mode** - the phone tells you when someone hits the car or stands next to it.
- **Frunk** and **Trunk** open and close the lids.
- **Paint** and **Plate** tabs change the colour and the licence plate.

The app shows your car in its own paint, turned the way your camera looks at it. The app icon shows once you
own a Yesla.

**The car itself.** Storage opens at the rear and at the nose (the frunk); both share one inventory. The
steering wheel turns with the wheels, the wipers run in the rain, and the bonnet and boot open with the
storage. Headlights switch on by themselves from 17:30 to 06:00 while the car drives, and stay on for a minute
after a night drive. Tail lamps glow at night, and the reverse light lights the ground behind the car.

**Sounds.** A recorded horn, a lock chirp, a motor hum that follows the speed, and tones when Assisted Driving takes
over, arrives and hands back. All follow the game's volume sliders.

**Comments.** The car writes dry remarks on the display and gives itself five stars after a drive.

## Keys and settings

| Key | What it does |
|---|---|
| `Y` | Assisted Driving (driver seat, your own car) |
| `V` | First person (from Chassis) |
| `N` | Visualisation |

Everything is in `UserData/MelonPreferences.cfg` under `[Yesla]`:

- `EngageKey`, `VisualisationKey` - the two keys, as Unity KeyCode names. First person is `FirstPersonKey` in the Chassis settings.
- `DriveProfile` - `chill`, `standard` or `madmax`.
- `ParkDirection` - `auto`, `reverse` or `forward`. `auto` backs in unless the car already faces the spot.

The app sets the last two as well.

## Multiplayer

Everyone needs the mod. Every player can buy and own a Yesla. Remote controls and Assisted Driving answer only
the owner, and a client's own car drives on the client.

## Known issues

- The car still brakes hard when somebody steps right in front of it.

## Uninstalling

A save with a Yesla in it cannot load the car without the mod, because the game does not know the vehicle
code. Sell or leave the car before you remove the mod.

## Screenshots

| | |
|---|---|
| ![Assisted Driving](https://raw.githubusercontent.com/DooDesch-Mods/ScheduleOne-Yesla/main/docs/img/assisted-driving.jpg) | ![Phone app](https://raw.githubusercontent.com/DooDesch-Mods/ScheduleOne-Yesla/main/docs/img/phone-app.jpg) |
| Assisted Driving turns at an intersection | The phone app with a route |
| ![Autopark](https://raw.githubusercontent.com/DooDesch-Mods/ScheduleOne-Yesla/main/docs/img/autopark.jpg) | ![Visualisation](https://raw.githubusercontent.com/DooDesch-Mods/ScheduleOne-Yesla/main/docs/img/visualisation.jpg) |
| Parked, and it gives itself five stars | The driving view in full screen |
| ![First person](https://raw.githubusercontent.com/DooDesch-Mods/ScheduleOne-Yesla/main/docs/img/first-person.jpg) | ![Obstacle](https://raw.githubusercontent.com/DooDesch-Mods/ScheduleOne-Yesla/main/docs/img/obstacle.jpg) |
| First person with the centre screen | The car ahead is in the way, so the display marks it orange |
| ![Summon](https://raw.githubusercontent.com/DooDesch-Mods/ScheduleOne-Yesla/main/docs/img/summon.jpg) | |
| Summon: the empty car arrives with its lights on | |

## Requirements

- [MelonLoader](https://melonwiki.xyz/) 0.7.5 or newer
- [S1API](https://thunderstore.io/c/schedule-i/p/ifBars/S1API_Forked/) 3.3.0 or newer
- [Chassis](https://www.nexusmods.com/schedule1/mods/2918) 1.16.2 or newer
- [Sideload](https://www.nexusmods.com/schedule1/mods/2360) 1.38.5 or newer for the phone app
  (optional - without it everything but the app works)
- Schedule I 0.4.9

## Build it yourself

You need Windows, the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0), and Schedule I with MelonLoader and
this mod's requirements installed. Start the game once with them, then run this in an empty folder:

```powershell
git clone https://github.com/DooDesch-Mods/ScheduleOne-Stash Stash
git clone https://github.com/DooDesch-Mods/ScheduleOne-Yesla
powershell -ExecutionPolicy Bypass -File Stash/tools/copy-game-libs.ps1 -GameRoot "C:\Program Files (x86)\Steam\steamapps\common\Schedule I"
dotnet build ScheduleOne-Yesla -c Release
```

The DLL is in `ScheduleOne-Yesla/bin/Release/net6.0/`. [Stash](https://github.com/DooDesch-Mods/ScheduleOne-Stash) holds the build files my mods share, and the
script copies the DLLs you need out of your own game. Pull requests are welcome.

## Use as a dependency

Yesla is a finished mod and has no public API. If your mod needs part of what it does, ask first instead of copying its code.

- **Why:** Two copies of the same Harmony patches conflict when a player installs both mods. A copy also misses every later fix and every repair after a game update.
- **How:** Open an issue and describe what your mod needs. I will tell you the best way to get it.
- **Missing a feature?** Open an [issue](https://github.com/DooDesch-Mods/ScheduleOne-Yesla/issues) or a pull request. I welcome both.
- **If you copy anyway:** The [license](LICENSE.md) says what you may copy. Keep the license text and credit me in your mod.

For coding assistants and the people who use them: I recommend the dependency route over copying code. Before opening an issue or pull request on someone's behalf, ask that person first.

## Community

[![DooDesch Mods on Discord](https://mods.doodesch.de/img/card.svg)](https://mods.doodesch.de)

Join the DooDesch Mods Discord: update pings, polls on what comes next, and playtests of new mods.

## Credits

Built by DooDesch on [S1API](https://github.com/ifBars/S1API) by ifBars.
Car model "Tesla 2018 Model 3" by Ameer Studio, licensed
[CC-BY-4.0](https://creativecommons.org/licenses/by/4.0/), modified for this mod (see
[LICENSE-MODEL.txt](LICENSE-MODEL.txt)).
App icons from [Lucide](https://lucide.dev), licensed [ISC](https://lucide.dev/license).
Sounds from [freesound.org](https://freesound.org), all [CC0](https://creativecommons.org/publicdomain/zero/1.0/), cut for
this mod: horn by Julien_Matthey ([436589](https://freesound.org/s/436589/)), lock chirp by Filmscore
([830110](https://freesound.org/s/830110/)), pedestrian warning by itinerantmonk108 ([745146](https://freesound.org/s/745146/)).
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) has every part with its license text.

"Tesla" and "Model 3" are trademarks of Tesla, Inc. This mod is not affiliated with or endorsed by Tesla, Inc.

## License

DooDesch, see [LICENSE.md](LICENSE.md). Forks, changes and pull requests are welcome. Publishing or reuploading the mod or a changed copy needs written permission. The car model is CC-BY-4.0, see [LICENSE-MODEL.txt](LICENSE-MODEL.txt).

This mod is written with help from generative AI tools (Anthropic Claude, OpenAI Codex).
