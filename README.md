# Making Life Multiplanetary (MLM)

![Two Starship stacks lifting off from Starbase](images/cover.jpg)

A Starship mod pack for Kitten Space Agency. Launch Starship from a full-scale Starbase, catch both stages with the tower,
deploy Starlink, refuel in orbit and fly the HLS to the Moon and back. Every flight can run on its own autopilot.

> **MLM 1.4 only works with the latest version of the game: Kitten Space Agency 2026.12.16.6121 or newer.** Update the game first.
> If you are still on 6067, use MLM 1.0.2.

## Highlights

- **Both stages come home.** Super Heavy and Starship are caught by the tower arms. A typical catch puts the booster within
  about 0.4 m of the arms' centre and the ship within about 0.8 m.
- **Two real towers at Starbase.** The site is placed at its real location with both launch pads. You can launch from either
  pad, or from both at once and catch two boosters and two ships in the same session.
- **Starbase builds its own rockets.** A working factory makes boosters and ships piece by piece. Transporters take them to the pad, the tower
  arms stack them, and what comes back is lowered, repaired and flown again.
- **Mission control.** Run the flight from a control room at Starbase, with working desks, live cameras and a globe that tracks every vehicle.
- **Radio calls.** With the optional [MLMVoices](https://github.com/LPATAN1/MLM/releases/tag/MLMVoices-1.0.0) mod, you hear the calls of the flight as they happen.
- **GO / NO GO.** Checks before every launch and every catch. Sometimes something is wrong, and you make the call.
- **Your own payloads.** The Starship V3 Cargo carries up to 110 t of whatever you build, through big bay doors, and comes home.
- **Mars (experimental).** Fly there, land on legs, make propellant from air and ice, fly home and be caught by the tower.
- **Big satellites and telescopes (experimental).** Put them in orbit and look at other worlds through them.
- **Nomad rover (experimental).** A pressurised rover you can walk into, for the Moon and Mars.
- **A test site.** Take vehicles to Massey's for cryo tests and static fires, and their engines fail less.
- **Engines that can fail.** Every Raptor has its own number and a small chance of failing. The others make up for it, and you change it by hand.
- **Missions menu.** Put a ready-made build on each pad, choose how many Starlinks it carries (0 to 58) and spawn a full depot in orbit, all without restarting the game.
- **A company to run.** Rockets cost money. Starlinks and contracts pay for them, and anything you catch flies again. Turn it off and everything is free.
- **Ships with a history.** Boosters and ships have names, keep a record of their flights and come home with marks of the re-entry, different on each one.
- **Orbital refuelling.** A ship launched to a depot reaches orbit about 700 to 900 m from it, then approaches, docks and
  transfers propellant on its own.
- **A Moon lander you can walk in.** The HLS has a full interior: crew seats, decks, an airlock, a crew elevator that hangs on
  four cables, and cabin screens for every system.
- **A full Moon mission.** Refuel at a depot, fly to the Moon, land near the south pole, explore with the science kit, lift off
  and brake back into Earth orbit.

## Typical numbers

| | |
|---|---|
| Starlink load | 58 Starlink V3 satellites, about 116 t, delivered to orbit with the ship recovered |
| Tanker delivery | about 110 t of propellant into a depot, keeping its own reserve to come home |
| Depot | holds about 1,800 t of propellant, waits in a 300 km orbit in the plane of the Moon |
| HLS tanks | about 1,570 t of propellant when full |
| HLS Moon trip | about 4 days out; lands within a metre of the chosen site |
| HLS back home | Earth orbit of 250 to 350 km with about 115 t of propellant left |

Numbers are from test flights in the current version and change a little from flight to flight.

## What's included

### KittenJeb
The flight computer and the core of the pack.
- Autopilot for launch, orbit, maneuvers, rendezvous, docking and landing
- Booster boostback, entry and catch; ship deorbit, belly-flop entry, flip and catch
- Hot staging, staggered engine start-up and the full pad sequence (deluge, quick disconnect, hold-down release)
- Starbase with its two towers, launch mounts, flame trenches and pad water
- Missions menu for setting up launches, choosing what the Cargo carries and spawning a full depot
- The factory, the ground crew (transporters, stands, arms as a crane), engine store and engine swaps
- Mission control, the launch and catch polls, the tests at Massey's, and the HLS crew's way from the road to their seats
- Money, contracts and a fleet of named boosters and ships
- Its own flight screen, with a button to go back to the game's
- A tutorial for the first base on the Moon
- Rendezvous launches timed so the climb ends next to the target
- Docking with a GO / NO-GO hold at 100 m, then propellant transfer
- HLS Moon trip, with a GO / NO-GO poll before every major burn
- HLS interior, airlock, crew elevator, solar arrays, life support and the surface science kit
- Time warp that stays safe around burns, landings and catches
- English and Spanish flight computer window
- Colony: base building, Optimus robots, StarAnt movers, mining and surface drills, industry, research, a hydroponic farm, a cold
  store, a robot factory and a robot charging station (**experimental, still in development**)

### KittenJebParts
All the vehicles and ground hardware.
- Starship V3: crew ship, tanker, and Starlink carrier with the PEZ dispenser
- Super Heavy with 33 engines and grid fins
- Starship HLS: landing legs, landing thrusters, crew interior, airlock, elevator, solar arrays and docking port
- Propellant depot
- Cargo ship and cargo crates
- Starship V3 Cargo with its bay doors, the payload lift, rideshare columns and big satellites
- Mars: landing legs, cargo lift, propellant plant, level 2 fuel farm and refuelling robot (**experimental**)
- Nomad pressurised rover (**experimental**)
- Starlink V3 satellites with ion thrusters and deployable panels
- The Starbase factory, its road, transporters and stands, and night lights
- The control room, Massey's test site, the crew access arm and the crew's cars
- Launch towers with catch arms, ship quick disconnect, launch mount and lights
- Optimus robots, StarAnt movers and colony buildings

### KittenCam
Cameras built into the ships (hull, flaps, engine bay), docking cameras on the HLS and the depot, and live camera feeds on the
HLS cabin screens.

### KittenToolCam
Cinematic cameras for videos: stationary, chase, path and random shots, with Doppler sound.

### KittenIce
Frost that forms on the tanks while they hold cryogenic propellant and fades as they empty, re-entry wear on the ships, and near-mirror steel (needs
"Cubemap Reflections" on in the graphics settings).

### KittenPlasma
Re-entry gas around the ships, hot staging, launch pad steam and water, Raptor heat glow and frost, and vapour cones in transonic
flight.

### Ready-made builds
Starship with 0 to 58 Starlink, Starship tanker, Starship HLS, depot launcher, depot, cargo
ship (on its booster or already in space) and the second launch tower. They appear in the Missions menu.

## Controls

The game's own keys still work as usual. These are the ones MLM adds or changes.

### Crew and the HLS
| Key | What it does |
|---|---|
| **Y** | Sit down in the nearest free seat, or stand up from your seat |
| **V** | In a seat: seat view. Walking: first-person view. The mouse looks, **W A S D** walks where you look, **left click** uses what the dot is on, hold **Alt** for the cursor |
| **U** | Lamps of the lunar helmet |
| **B** | Board (the game's key). On the HLS it waits until the airlock hatch is open; press it twice to go straight to a seat |
| **Mouse click** | Press the buttons on the HLS panels: airlock, elevator, lights, cabin screens |

### Missions and time warp
| Key | What it does |
|---|---|
| **M** | Map view |
| **F2** | Hide the game's HUD and the windows of the mods |
| Warp keys | Your warp is kept during automatic phases. Speeding up at the limit hands the warp back to the autopilot |

### Ground crew at Starbase (view from above)
| Key | What it does |
|---|---|
| **W A S D**, **Q / E** | Move and turn the view. Click a transporter to drive it |
| **W S**, **A D**, **Q / E** | While driving: forward and back, turn, sideways |
| **F** | While driving: take or set down a stand |

### Colony (experimental)
| Key | What it does |
|---|---|
| **W A S D** | Move the top-down (RTS) camera |
| **Q / E** | Turn the RTS camera; while placing a building, turn the building |
| **Left click** | Select units, place buildings |
| **Right click** | Send the selected units; cancel placing |
| **R** | StarAnt mover: change its ride height |
| **J** | Join the selected StarAnt movers into one group |
| **G** | Set down the crate a StarAnt is carrying |
| **Backspace** | Remove the last point of a pipe you are drawing |
| **Esc** | Close a panel or menu; stand up from a base computer |

When you drive a StarAnt yourself, it uses the normal flight keys: forward and back, sideways, and turn.

## Requirements

- Kitten Space Agency 2026.12.16.6121 or newer. It does not work on older versions
- StarMap mod loader
- A graphics card with plenty of video memory. Two launches at once with full effects are heavy; close other programs that use
  video memory (video players, browsers) for the best frame rate.

## Installation

1. Download `MLM-1.4.0.zip` from the [Releases](../../releases) page.
2. Extract the zip.
3. Open your game folder: `Documents/My Games/Kitten Space Agency/`.
4. Copy the `mods` and `Vehicles` folders from the zip into it. Merge them with the folders that are already there.
5. Enable these mods in StarMap:
   - KittenJeb
   - KittenJebParts
   - KittenCam
   - KittenIce
   - KittenPlasma
   - KittenToolCam
6. Start the game. The Missions menu opens on its own.

## Your first flight

1. In the Missions menu, choose **Starship HLS** on Pad A and press **Spawn full depot**, then **Set up**.
2. Open the KittenJeb window from the top menu bar, go to the STARSHIP tab and start the launch to the depot.
3. The booster flies back and is caught. The HLS reaches orbit beside the depot and stops 100 m from its port.
4. Answer **GO**: it docks and fills its tanks.
5. On the cabin screens, MISSION page: **Fly to the Moon and land**.

The manual explains every other ship and option.

## Updating

Delete the six mod folders listed above from `Documents/My Games/Kitten Space Agency/mods/`, then install the new version the
same way. Make a copy of your saves first. The colony, the money and the satellites are inside the save; settings go back to default.
With Borea, update the game first and then the whole pack, not one mod at a time.

## Uninstalling

Delete the six mod folders from `Documents/My Games/Kitten Space Agency/mods/`.

## Manual

`MANUAL.md` inside the zip explains every ship, option and key.

## Bug reports

Include your log file: `Documents/My Games/Kitten Space Agency/mods/KittenJeb/logs/KittenJeb.log`.

## License

See [LICENSE](LICENSE).

## Credits

- Launch towers: inspired by F346's F3's GSE. The size of the towers and some of their details come from F346's build. The models in MLM were made from scratch for this mod.
- The Earth map of mission control's globe: NASA Earth Observatory, Blue Marble: Next Generation.
- Starbase site: map data © OpenStreetMap contributors; layout traced from NOAA aerial imagery (public domain).
- Made by @LPATAN2.

## Contributors

- **F346**: https://github.com/F346-KSP

## Source code

The source of the five code mods (KittenJeb with KittenJeb.Core, KittenCam, KittenToolCam, KittenIce, KittenPlasma) is in [`src/`](src).
Build with the .NET 10 SDK against your own copy of the game: `dotnet build src/KittenJeb/KittenJeb.csproj -c Release -p:KsaGameDir="<KSA folder>" -p:InstallMod=false`.
`hotstage.bin` (KittenPlasma), `Parts/Suits` and `Parts/Tycoon` (KittenJeb) are too big for the source folder: take them from the release zip.
The source is published so you can read it; the [MLM License](LICENSE) still applies (no redistribution or modified versions without permission).
