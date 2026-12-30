# Changelog

## [1.3.1] - 2026-12-30

### Changed

- Ready for game update 0.4.9. Older game versions need Yesla 1.3.0.
- Needs Chassis 1.16.2 and S1API 3.3.0. Polyfill is no longer needed.
- The mod builds without the author's private workspace: `dotnet build -c Release`, with the game and its mods installed.

### Fixed

- The dealer sells the Yesla again on game update 0.4.9, under its own name.
- Mad Max no longer swings wide in fast bends and into lamp posts.
- The car stops smoothly at red lights, crossings and checkpoints instead of braking hard over the last metre.
- The car lets go of half the brake just before it stands, so a stop no longer ends with a jolt.
- The car knows the pedestrian crossings again on game update 0.4.9 and stops for people on them.
- People who step onto the road are seen earlier at higher speeds.
- A light that turns red right in front of the car no longer makes it brake hard on the line.
- The car watches the traffic lights while it pulls out or goes round something, also when it stands at an angle to the road. Before, a drive that began just before a red light went through it.
- The car starts to brake for a stop early enough to stand before the line, also when it is still speeding up. Chill could end up over it.
- A car that has to stop while it pulls out of a tight spot sets off again instead of standing there for good.
- The car takes another road when a police checkpoint or something else blocks its way, also when that happens during the drive.
- The car no longer gets stuck on ramps and slopes.
- The nose of the car no longer digs into the ground at the end of the north bridge and holds the car there.
- The car no longer waits forever behind a parked car that stands at the end of its way.
- The way into a parking spot takes the cars around the spot into account, also when it is planned from further away.
- The nose of the car stays clear of lamp posts and bollards, in gentle bends as well.
- The headlights no longer blink when the car honks at somebody during a drive.
- The visualisation no longer shows a bridge's deck and pillars as a box across the road.
- In first person you no longer see your own body without a head when you look back.
- Sentry Mode and your own licence plate are still there after you save and load. The game deleted the file they are kept in.
- In co-op, a player who joins while the host is still busy gets the car records after all.

## [1.3.0] - 2026-12-24

### Added

- The Yesla comments on its own driving on the display and rates itself with five stars, in all eight languages.
- Summon arrives with headlights and a honk, and you can hear the empty car coming.
- The body nods when it brakes or speeds up, and unlocking the car flashes its lights.

### Changed

- Assisted Driving and Summon have a new driver: it steers straighter and plans its parking before it arrives.
- When somebody stands in the way, the car honks, waits, then drives around them slowly.
- The driving view is dark, seen from behind, and shows your own car. The panel sits above the hotbar.
- When Assisted Driving cannot start, the phone tells you why.
- Needs Chassis 1.15.3 and S1API 3.2.5.

### Fixed

- Black patches on the bumper and doors of the Yesla are gone.

### Known issues

- Mad Max can scrape a lamp post when it pulls out of a tight spot.
- The car sometimes brakes hard.
- Co-op is not tested with this update.

## [1.2.0] - 2026-12-07

### Changed

- Ready for game update 0.4.8 (also runs on 0.4.7).
- Texts follow the game language: German, French, Spanish, Italian, Portuguese, Japanese and Chinese.
- Needs Chassis 1.15.1.

## [1.1.3] - 2026-11-02

### Changed

- The Yesla phone app has a new icon: a plain Y.
- Decompiling is not permitted, except for the package review by Thunderstore and Nexus Mods. The source is on GitHub.

## [1.1.2] - 2026-10-27

### Fixed
- The Drive tab follows a phone map that another mod has widened, as sharp as the vanilla map, and Assisted Driving drives there.

## [1.1.1] - 2026-10-22

### Changed
- Needs Chassis 1.6.0.

### Fixed
- Heads no longer poke through the roof; everyone in the car leans back a little.
- The body has smooth highlights and clean edges, and the tyres read as rubber instead of bare rims.

## [1.1.0] - 2026-10-21

### Changed
- Needs Chassis 1.4.0: you sit visibly at the wheel, and horn, lock, indicators, lids and wipers come from it. Your
  cars and owners carry over.
- First person is on `V` now (was `C`).
- The key hints show Assisted Driving next to the Chassis keys.

## [1.0.0] - 2026-10-17

### Added
- Jeremy sells the Yesla Model 3 for $60,000: electric hum, 0-50 km/h in 3.4 s, any paint colour, saved with
  the game, every co-op player can own one.
- Assisted Driving: set a destination in the Yesla phone app, press `Y` in the driver seat. Steer, brake or
  press `Y` again to take over.
- The car takes the fastest route around police checkpoints, brakes early for bends, signals, and stops at red
  lights and crossings.
- Autopark at the destination: a free spot or the kerb, backed in or nose in (`ParkDirection`).
- Drive profiles Chill, Standard and Mad Max (`DriveProfile`); Mad Max ignores speed limits and red lights.

### Phone app
- Map with search, your route and Send to car. Go to target sends the empty car there to park.
- Actual Super Summon brings the car to you and follows you while you walk.
- Honk and flash, Lock, Sentry Mode, Frunk and Trunk lids, paint colour and licence plate. Owner only.
- Your car in its own paint, turned the way your camera looks at it.

### In the car
- First-person view on `C`: a detailed cabin, the visualisation on the centre screen.
- Visualisation on `N` (panel, full screen, off): lanes, route, cars, people, buildings, crossings, parking
  spots, traffic lights.
- Storage at the nose and the rear, one inventory. Steering wheel, wipers, bonnet and boot move.
- Automatic headlights at night, on for a minute after a night drive. Tail lamps, turn signals, the reverse
  light lights the ground.
- Recorded horn, lock chirp, and chimes when Assisted Driving takes over and hands back.
