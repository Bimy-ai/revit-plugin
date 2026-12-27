# BIMy for Revit

[![build](https://github.com/Bimy-ai/revit-plugin/actions/workflows/build.yml/badge.svg)](https://github.com/Bimy-ai/revit-plugin/actions/workflows/build.yml)
[![latest release](https://img.shields.io/github/v/release/Bimy-ai/revit-plugin?label=download&sort=semver)](https://github.com/Bimy-ai/revit-plugin/releases/latest)
[![license](https://img.shields.io/github/license/Bimy-ai/revit-plugin)](LICENSE)
[![Revit 2022–2030](https://img.shields.io/badge/Revit-2022%E2%80%932030-005f9e)](#requirements)

A Revit 2022–2030 add-in that pulls a building you designed in [BIMy](https://bimy.app) into Revit as a **native, editable Revit model** — built with the real Revit API: `Wall.Create` on the line you drew (location line included), hosted door and window family instances, floor and ceiling sketches, footprint roofs with their pitch, rooms, grids, layered compound types and materials. Projects that were *imported* into BIMy as IFC load the same way, from the same button: the add-in pulls the model as IFC and converts it with Revit's own importer — walls, hosted doors and windows, columns, beams, rooms and levels as real Revit elements, GlobalIds and property sets kept — then checks the result against the file, element by element.

It adds a **BIMy** panel to the **Add-Ins** ribbon tab:

```
┌──────────────┬───────────────────┐
│              │  Set API token…   │
│  Load from   │  Disconnect       │
│    BIMy      │  Status & log     │
└──────────────┴───────────────────┘
```

> **Public beta.** The add-in works end to end and is in daily use, but the
> installer is not yet code-signed and the API surface it depends on may still
> move. Please [open an issue](https://github.com/Bimy-ai/revit-plugin/issues)
> for anything that surprises you.

---

## Download

**[⬇ Download BIMy-for-Revit-Setup.exe](https://github.com/Bimy-ai/revit-plugin/releases/latest/download/BIMy-for-Revit-Setup.exe)** — always the latest release.

Run it and click through; it takes a few seconds. There is no admin prompt: the
installer writes per-user by default and deploys into **every** Revit year it
finds on the machine at once. Then restart Revit and look for **BIMy** on the
**Add-Ins** tab. Every published version, with release notes, is on the
[releases page](https://github.com/Bimy-ai/revit-plugin/releases).

Two things to expect on a first install, both explained under
[Troubleshooting](#troubleshooting): Windows SmartScreen warns about the
unsigned Setup.exe, and Revit asks once whether to load an unsigned add-in.

To uninstall: **Start → BIMy for Revit → Uninstall**, or Add/Remove Programs.

### Requirements

| | |
| --- | --- |
| Revit | 2022 – 2030, 64-bit (the installer detects which years you have) |
| Windows | 10 or 11, x64 or ARM64 |
| .NET | None to install — Revit 2025+ already hosts the .NET 8 desktop runtime |
| Account | A [BIMy](https://bimy.app) account and an API token (**Settings → API tokens**) |

---

## Table of contents

- [Download](#download)
- [How it works](#how-it-works)
- [The round trip](#the-round-trip)
- [Commands](#commands)
- [Pulling a model](#pulling-a-model)
- [Imported IFC models](#imported-ifc-models)
- [Project layout](#project-layout)
- [API contract](#api-contract)
- [Building and installing](#building-and-installing)
- [Releasing](#releasing)
- [State and persistence](#state-and-persistence)
- [Troubleshooting](#troubleshooting)
- [Extending](#extending)
- [Contributing](#contributing)
- [License](#license)

---

## How it works

**The app decides what the building is; the plug-in decides how it arrives.**

For a building **drawn in BIMy**, the API serves a parametric payload
(`bimy-revit-model/1`) written by the same generator that powers the app's IFC
export — the one authority on what the building is. The add-in maps it ~1:1
onto Revit API calls: walls on their drawn reference lines (arcs included),
doors and windows as family instances **hosted in** their wall — placed on its
location curve and then checked, because a door Revit merely put *next to* a
wall cuts nothing and needs "Pick New Host" by hand — one Revit type per
distinct opening size (a door's width and height *are* its type), floors and
ceilings as sketch loops with the app's offsets, roofs as footprint roofs with
`DefinesSlope` on exactly the eaves the app computed, rooms placed inside their
derived boundaries (each level's room computation height is lifted inside its
walls first: they start a slab above the level, and at Revit's default of 0 mm
no room would close), grids, layered compound types copied from Revit's own
**Generic** type (a wall drawn at another thickness than its type adds up to
gets a copy of the type at its own thickness, the core taking up the
difference), and materials under Revit template names. The plan is
**centred on the project origin** on the way in, so a building the app places
40 m from zero still opens in front of you. Revit itself does the joining, hosting, cutting and flooding —
which is precisely what makes the result feel authored rather than imported.

An earlier native importer died of **drift**: it re-derived geometry from raw
`userObjects` in C#, a second authority that fell behind the app (deleted in
`6bed0aa`; the IFC pipeline replaced it). This one cannot drift the same way:
the payload is emitted by the app's own element enumeration, parity tests on
both repos pin payload-vs-IFC element counts, and anything the serializer does
not recognise lands in an `unhandled` list the tests refuse — and the summary
reports. See [docs/native-import-plan.md](docs/native-import-plan.md) for the
full design.

### Models imported into BIMy as IFC

A model that was **imported** into BIMy has no parametric description to build
from — BIMy holds it as the IFC it arrived as — so the payload route answers
`409 revit_native_unavailable` for it. The add-in treats that as a route, not
an error: it pulls the project's IFC (`GET /api/export/ifc-building/:id`, the
same download the web app offers) and converts it with **Revit's own IFC
importer, parametric intent**. Nobody has to download a file and open it by
hand. See [Imported IFC models](#imported-ifc-models) for what arrives as what.

The same route catches an older API deployment without the payload route, and
a native build that failed — so no project that opens in BIMy is refused here
because of how its model came to be.

What this add-in owns besides the build is everything *around* a pull, which is
where pulls actually go wrong in practice:

- finding the right project without making you copy a 24-character id,
- not re-downloading and re-building a model nobody republished,
- never silently overwriting a `.rvt` you have since edited in Revit,
- putting the result somewhere you can find it again,
- and saying plainly what came across.

---

## The round trip

```
   BIMy web app                    BIMy API                        Revit
 ┌──────────────┐          ┌─────────────────────────┐      ┌───────────────────────┐
 │ draw / scan /│   save   │ /api/export/            │ JSON │ Load from BIMy        │
 │ import the   ├─────────►│   revit-model/:project ─┼─────►│  ├ Wall.Create, doors,│
 │ building     │          │   (drawn → parametric   │      │  │ floors, roofs,     │
 │              │          │    payload; imported →  │      │  │ rooms, types, mats │
 │              │          │    409, "pull the IFC") │      │  ├ SaveAs .rvt        │
 │              │          │ /api/export/            │ IFC  │  └ open or link       │
 └──────────────┘          │   ifc-building/:project ┼─────►│ (imported models:     │
                           │   the imported model    │      │  Revit's IFC importer │
                           └─────────────────────────┘      │  + element audit)     │
                                                            └───────────────────────┘
```

1. In BIMy: just design the building. Nothing needs to be published first.
2. In Revit: **Load from BIMy**, pick the project. The add-in `GET`s the
   parametric payload and **builds the model with the Revit API** — or, for a
   project whose model is an imported IFC, pulls that IFC and converts it with
   Revit's IFC importer. Either way the result is saved as a native `.rvt`.

Any project is pullable by its id and a token — no export step, no ceremony.
Editing in BIMy and re-pulling in Revit is the update path. The pull is
conditional (`If-None-Match`), so pulling a project that hasn't changed costs
one round trip and offers you the copy you already have.

---

## Commands

### Load from BIMy

Disabled until a session has been verified. Opens the **project picker**:

- your workspace's projects, by name and emoji, newest first — every one of
  them loadable, with no export step in the web app first;
- when each was last edited, and when this machine last pulled it;
- a search box, and **Open in BIMy ↗** for the selected project;
- a paste field for a project id or any BIMy URL, for projects the list can't
  cover;
- a choice of **Open as a new Revit project** or **Link into the open project**
  (the latter enabled only when a document is open).

### Set API token…

Environment dropdown + token field. Verifies against `GET {env}/api/auth` with
`Authorization: Bearer <token>`; on success the token is stored DPAPI-encrypted
for the current Windows account only. The environment is locked while a session
exists — disconnect to change it.

| Environment | Base URL |
| --- | --- |
| Production *(default)* | `https://bimy.app` |
| Sandbox | `https://sandbox.bimy.dev` |
| Staging | `https://staging.bimy.dev` |
| Demo | `https://demo.bimy.app` |

Generate tokens in BIMy under **Settings → API tokens**.

### Disconnect

Confirms, deletes the saved session, clears in-memory state. Load greys out.

### Status & log

Who is connected, to which environment, the add-in version, the Revit version,
and the log path — plus buttons to open the log file or the data folder. This is
the first thing to ask for when a user reports a problem.

---

## Pulling a model

1. **Add-Ins → BIMy → Set API token…** (once).
2. **Add-Ins → BIMy → Load from BIMy**, pick the project, click **Load**.

What happens then:

| Situation | What the add-in does |
| --- | --- |
| Model changed since your last pull | Downloads it (with a progress window), converts with each step shown, asks where to save if a file is already there. |
| Nothing has changed since your last pull | Offers to open the copy you already have, or re-import from scratch. |
| The project's model is an imported IFC | Pulls the IFC, converts it with Revit's importer, and reports element by element what arrived (see [Imported IFC models](#imported-ifc-models)). |
| Project has nothing to load (nothing drawn or imported yet) | Explains that, with a link that opens the project in BIMy. |
| You already have a `.rvt` for this project | Asks: replace it, save alongside it as `Name (2).rvt`, or choose a location. |
| That `.rvt` is open in Revit right now | Doesn't try to replace it — saves alongside and says so. |
| You chose **Link** | Links the converted `.rvt` into the open document in one transaction. |

Models are saved to `Documents\BIMy Models\` by default, and re-pulls reuse
whatever location you picked last for that project.

---

## Imported IFC models

A project whose model was **imported into BIMy as an IFC file** loads from the
same button as one drawn there. Nothing to download, nothing to open by hand.

BIMy holds such a model as the IFC it arrived as, so the add-in pulls that file
and converts it with Revit's own IFC importer (parametric intent), then checks
the finished model against the file.

**What arrives as what** (measured on IFC2x3, IFC4 and IFC4.3 files in Revit 2027):

| In the IFC | In Revit |
| --- | --- |
| Walls | `Wall` elements. A wall whose body is a free-form solid arrives as a family in the Walls category. |
| Doors, windows | Family instances **hosted by their wall**, which is cut for them. |
| Columns | Family instances in Columns / Structural Columns. |
| Beams, members | Family instances in Structural Framing. |
| Slabs | Real `Floor` elements, with a type of the slab's thickness and material, when the slab is a flat plate — the add-in rebuilds those from the family Revit's importer makes. Sloped or stepped slabs stay **as families**; foundation slabs arrive in Structural Foundations. |
| Roofs | Roofs, **as families**. |
| Stairs, lifts (assemblies of parts) | One element each, holding all its parts — a stair's flights and landing, a lift's car, doors and rails. |
| Spaces | `Room` elements, with their names, numbers, limits, GlobalIds and property-set values; a space the file gives no boundaries is outlined with room-separation lines. In a model with domes or vaults given as faces, added once the rest is in (see **Rooms** below). |
| Storeys | Levels, at their elevations. |
| Proxies, IFC4.3 infrastructure elements | Generic Models. |
| GlobalId | The element's `IfcGUID` parameter. |
| Property sets, quantities, predefined type | Instance parameters (`Pset_WallCommon.IsExternal`, …). |
| Materials | Revit materials with the file's colours, on every element — including the ones that arrive as families (see below). |
| Units, georeferencing | Converted by Revit; the survey point follows the file's map conversion. |

"As families" means the element is in the right category, schedules, tags and
keeps its properties, and is edited in the family editor rather than by its
sketch — Revit's importer does this for shapes it cannot express as a system
floor or roof (flat slabs are the exception: the add-in rebuilds them as real
floors and keeps the family only if the rebuilt floor is not the same body). The summary says how many elements arrived each way; it never
calls them all "native".

**Colours.** Revit's importer paints geometry only by the styles on its
shapes, not by the element's material — so anything it builds as a family (a
dome, a stair, a ceiling, a sloped slab) used to come out in its category's
default: a white marble dome in Revit's dark-green "Default Roof". Before Revit
reads the file, the add-in gives every unstyled shape the style the file
already declares for that element's material, in a copy it opens instead; the
original is untouched. A shape that has its own style (a window's glass) keeps
it. Where the importer then makes two materials of one ("White render" for the
wall layers, "White render 6987" for the styled shapes), they are merged back
into one — only when both are the import's own and look the same; a clash with
a template material of the same name (Revit's "Concrete, Cast-in-Place gray")
is left as Revit named it.

**Rooms.** Revit's importer makes a room of every space as it reads the file,
and recomputes the rooms as walls, roofs and vaults land around them. Under
faceted shapes — a dome or vault given as faces — a room's *volume* never
finishes: St Peter's Basilica (84 spaces under its domes) was still converting
after 30 minutes. So a file with faceted shapes is opened from a copy without
its spaces, and Revit's importer reads the spaces on their own from a second
copy, where nothing bounds them and they take seconds. The add-in then switches
volumes off ("Areas only", and the summary says so; areas are computed as
usual) and copies the rooms into the finished model one by one, setting back
what a copy changes: its GlobalId, and its number where another room already
had it. They are the importer's own rooms, with their names, numbers, limits
and property sets — on Hagia Sophia the same 56 rooms with the same extents as
an ordinary import — and a space the file gives no boundaries brings its
outline as room-separation lines. A file without faceted shapes is opened as it
is, and its rooms are Revit's import exactly.

**The import summary.** Every IFC pull ends with a reckoning of the file
against the model, matched element by element on GlobalId:

```
82 of 82 IFC elements are in the Revit model — 79 native, 3 as families.

Source file: IFC4, metres, 2 storeys, georeferenced.

By IFC type (in Revit / in the file):
  IfcWall                        34 / 34     native
  IfcDoor                        16 / 16     native
  IfcColumn                      15 / 15     native
  IfcWindow                      13 / 13     native
  IfcRoof                         3 / 3      as families
  IfcSlab                         1 / 1      native

Spaces: 13 / 13 arrived as rooms or spaces.
Storeys: 2 in the file, 2 level(s) in Revit.
```

It separates the four reasons an element can be missing from that match, because
they are not the same news:

- **Not converted** — the geometry is in the file and Revit could not build it.
  Named individually. This is the only real loss.
- **Without their GlobalId** — Revit builds a shape that is placed many times
  (a window type, a railway sleeper) as copies of the first, and a copy does not
  keep the GlobalId it stands for. The element is in the model; it just cannot
  be matched to the file by id.
- **No geometry in the file** — the IFC declares the element and gives it no
  shape. Nothing any importer could show.
- **Arrived as their parts** — an assembly (a roof made of slabs, a stair of
  flights) whose parts are counted on their own lines. Not counted again among
  the elements that should arrive.
- **Inside their assembly** — Revit builds a stair or a lift as one element,
  which keeps one member's GlobalId (or a fresh one). The other parts are in
  that element; one unidentified element accounts for a whole assembly.

The full version — every type, every element — is written next to the download
as `%LOCALAPPDATA%\BIMy\models\<projectId>\import-report.txt`, and to the log.

**Before Revit is asked.** The file is read first: something that is not an IFC
(an error page, an archive), a header with no model, or a file that names no
schema is refused with that reason instead of a Revit error. A file that is cut
off, or in a schema this add-in doesn't know, is imported with a warning.

**When it fails**, the message says which step failed — download, read,
convert or save — because each has a different remedy.

**Limits worth knowing:**

- The IFC BIMy serves for an imported model is the editor's own export of it
  while that is current, and otherwise **the file as it was uploaded** — edits
  made to the model in BIMy's editor since then are not in it. The summary
  says which one you got.
- IFC4 and IFC4.3 are converted by Revit's importer, which Autodesk describes
  as partial for those schemas. Building elements come across; IFC4.3
  alignment and positioning entities do not become Revit elements.
- A re-pull converts the file again whenever its bytes changed; an unchanged
  file offers the copy you already have.

## Project layout

```
revit-plugin/
├── BimyRevit.csproj             # net8.0-windows, x64, references the Revit API
├── BimyRevit.sln
├── dev-reinstall.ps1            # build → reinstall → relaunch Revit (see below)
├── build-installer.ps1          # build → package Setup.exe → upload to GCS
├── installer/
│   ├── BIMy.iss                 # Inno Setup script (multi-year deployment)
│   └── BIMy.addin.template      # shipped manifest (bundled BIMy\ layout)
├── .github/workflows/
│   ├── build.yml                # CI: build + package on every push and PR
│   └── release.yml              # v* tag → Setup.exe attached to a release
│
├── Commands/
│   ├── BimyApplication.cs       # IExternalApplication: ribbon + session warm-up
│   ├── LoadFromBimyCommand.cs   # list projects → picker → importer
│   ├── LoadFromBimyAvailability.cs
│   ├── SetApiTokenCommand.cs    # dialog → BimyApi.VerifyAsync → SessionStore
│   ├── DisconnectCommand.cs
│   ├── DisconnectAvailability.cs
│   └── BimyStatusCommand.cs     # connection / version / log diagnostics
│
├── Models/
│   ├── BimyEnvironment.cs       # environments + every URL the add-in calls
│   ├── RevitModelDtos.cs        # the bimy-revit-model/1 payload contract
│   ├── AuthDtos.cs              # BimyUser
│   └── ProjectDtos.cs           # BimyProject
│
├── Services/
│   ├── RevitNativeImporter.cs   # THE pull: payload → native build → open/link
│   ├── RevitIfcImporter.cs      # the IFC pull: imported models (and old APIs)
│   ├── Ifc/
│   │   ├── IfcInspector.cs          # reads an IFC before Revit does (Revit-free)
│   │   ├── IfcImportReport.cs       # file vs. Revit, element by element (Revit-free)
│   │   ├── IfcImportAudit.cs        # which GlobalIds arrived, and as what
│   │   ├── IfcStyler.cs             # unstyled shapes get their material's colour (Revit-free)
│   │   ├── SpaceSplitter.cs         # the model without its spaces, the spaces alone (Revit-free)
│   │   ├── FloorNativizer.cs        # imported slab families → real Revit floors
│   │   ├── RoomTransfer.cs          # the importer's rooms, added to the finished model
│   │   └── MaterialTidy.cs          # one material per IFC material
│   ├── PullStage.cs             # download / read / convert / save failures
│   ├── PullUx.cs                # dialogs + open/link delivery both paths share
│   ├── PullRouting.cs           # native / IFC / nothing-to-load decisions
│   ├── PullSummary.cs           # declared-vs-built, and what was lost
│   ├── Import/
│   │   ├── NativeModelBuilder.cs    # new doc from the user's template; phases
│   │   ├── BuildContext.cs          # levels/materials/types/walls registries
│   │   ├── LevelFactory.cs          # levels + plans, template-ghost cleanup
│   │   ├── GridFactory.cs           # named grid axes
│   │   ├── MaterialFactory.cs       # template-name reuse, colour, solid fills
│   │   ├── TypeFactory.cs           # compound structures; door/window symbols
│   │   ├── WallFactory.cs           # Wall.Create, location line, constraints
│   │   ├── OpeningFactory.cs        # hosted doors/windows; wall openings
│   │   ├── SlabFactory.cs           # Floor.Create / Ceiling.Create (+ slope)
│   │   ├── RoofFactory.cs           # FootPrintRoof + exact-mesh fallback
│   │   ├── SolidFactory.cs          # stairs/ramps/foundations… as DirectShapes
│   │   ├── FurnitureFactory.cs      # catalog objects: shared DirectShapeTypes
│   │   ├── RoomFactory.cs           # rooms at the app's interior points
│   │   ├── RoomComputationHeight.cs # where Revit looks for a room's walls
│   │   ├── ImportGeometry.cs        # mm→ft, rings→CurveLoops, arcs
│   │   ├── PlanGeometry.cs          # the same arithmetic, Revit-free + tested
│   │   ├── PlanCentering.cs         # put the building on Revit's origin
│   │   ├── OpeningSize.cs           # a door's real size → its Revit type
│   │   ├── WallDefaults.cs          # copy Generic, material "Default Wall"
│   │   ├── WallLayers.cs            # a type's layers at the wall's drawn thickness
│   │   ├── ParamSet.cs              # guarded parameter writes
│   │   ├── FailurePolicy.cs         # attempt/escalation rules, Revit-free
│   │   ├── UnattendedFailureHandler.cs
│   │   └── SuppressWarningsPreprocessor.cs
│   ├── TargetPath.cs            # where the .rvt lands, without clobbering work
│   ├── PullCache.cs             # per-project ETag + local .rvt + last-pulled
│   ├── BimyApi.cs               # auth verify, project list
│   ├── JsonFetcher.cs           # HTTP: JSON fetch + conditional file download
│   ├── BimyFetchException.cs    # non-2xx with the server's own message
│   ├── BimyPaths.cs             # %LOCALAPPDATA%\BIMy — everything we write
│   ├── BimyId.cs                # project id out of whatever was pasted
│   ├── HexColor.cs              # the payload's colours → bytes
│   ├── Session.cs               # SessionStore (DPAPI-encrypted)
│   ├── SessionState.cs          # in-process session + RefreshAsync()
│   └── Log.cs                   # thread-safe append-only file logger
│
├── UI/
│   ├── BimyRibbon.cs            # panel: large Load button + stacked session items
│   ├── ProjectPickerDialog.cs   # the project list, search, mode
│   ├── ProjectRows.cs           # what each picker row says (Revit-free)
│   ├── RelativeTime.cs          # "3 min ago" / "yesterday"
│   ├── ProgressWindow.cs        # modal progress for the network phase
│   ├── BuildStatus.cs           # progress on its own thread while Revit's builds
│   └── SetApiTokenDialog.cs     # environment + token
│
└── tests/BimyRevit.Tests/       # xUnit; see Tests below
```

---

## API contract

Everything the add-in calls, all with `Authorization: Bearer <token>`:

| Call | Purpose | Required? |
| --- | --- | --- |
| `GET /api/auth` | Verify the token, identify the account. | Yes |
| `GET /api/data?model=Project&sort=-_id&limit=200` | Fill the project picker. | No — falls back to the paste field |
| `GET /api/export/revit-model/:projectId` | The parametric `bimy-revit-model/1` JSON for native creation. Answers `409 revit_native_unavailable` for a project whose model is an imported IFC (older deployments: `{"fallback":"revit-ifc"}`). | No — a 409, or a 404 from an older API, continues at the IFC call |
| `GET /api/export/ifc-building/:projectId` | The project's model as IFC (STEP bytes) — BIMy's general IFC download. For an imported model: the editor's own export of it while that is current (`x-ifc-source: published`), else the file as uploaded (`stored`). | Yes |

The pull's response headers:

| Header | Use |
| --- | --- |
| `ETag` | Stored per project; replayed as `If-None-Match` so an unchanged model answers `304`. |
| `x-ifc-name` | Suggested file name — becomes the `.rvt` name when the picker didn't supply one. |
| `x-ifc-updated` | When the model was published. |
| `x-ifc-source` | On the IFC call: which artifact answered (`stored`, `published`, `generated`). Shown in the import summary, because the two imported-model artifacts are not the same building once it has been edited in BIMy. |

The IFC call sends no `ETag`, so "has it changed?" is answered from the bytes:
the add-in fingerprints the download (SHA-256) and offers the copy you already
have when it matches the last pull.

A `404` on the pull means the project has nothing to load yet (nothing drawn or
imported), or the id doesn't resolve for this token — a normal state, not an
error. The add-in says so and offers to open the project in BIMy.

Both ends of this contract — the export route and the client-side IFC
generator that feeds it — live in the BIMy web app, which is a separate,
closed-source repository. This add-in only consumes the four calls above, so
nothing here needs that source to build or run.

---

## Building and installing

*If you only want to use the add-in, take the
[installer](#download) — none of this is needed.*

Prerequisites:

| | |
| --- | --- |
| [.NET SDK 8.x](https://dotnet.microsoft.com/download/dotnet/8.0) | Required. |
| A Revit install, 2022–2030 | Optional. Used for `RevitAPI.dll` when present; otherwise the build falls back to the [published reference assemblies on NuGet](https://www.nuget.org/packages/Revit_All_Main_Versions_API_x64), so the project compiles on a machine with no Revit at all — which is how CI builds it. |
| [Inno Setup 6](https://jrsoftware.org/isdl.php) | Only for building a `Setup.exe`. `winget install JRSoftware.InnoSetup`. |
| PowerShell 7+ | Only for `build-installer.ps1`, which signs the GCS upload JWT with `RSA.ImportFromPem` (.NET 5+, absent from Windows PowerShell 5.1). The script relaunches itself under `pwsh` if you start it from 5.1. |

The whole build is one command:

```powershell
git clone https://github.com/Bimy-ai/revit-plugin.git
cd revit-plugin
dotnet build -c Release                      # against the newest Revit you have
dotnet build -c Release -p:RevitVersion=2026 # or pin the API year
dotnet build -c Release -p:UseLocalRevitApi=false   # force the NuGet fallback
```

The output is a single `bin\Release\BimyRevit.dll`. Which API year you compile
against only decides the surface the compiler checks — the resulting add-in
loads in every Revit 2022–2030.

### Development loop

```powershell
# Build and copy straight into the Addins folder, then relaunch Revit. Seconds.
pwsh -File dev-reinstall.ps1 -Fast

# Build, compile Setup.exe, install it silently, relaunch Revit.
pwsh -File dev-reinstall.ps1

# Same, bumping AppVersion in installer\BIMy.iss first.
pwsh -File dev-reinstall.ps1 -Bump
```

`dev-reinstall.ps1` closes Revit first (it locks the DLL — this is the failure
that silently leaves you testing the previous build), asks before doing so
unless `-Force`, verifies what actually landed on disk, and relaunches Revit if
it was running. It never uploads anything.

Other flags: `-RevitVersion 2025`, `-AllUsers`, `-NoRestart`,
`-Configuration Debug` (with `-Fast`).

### Tests

```powershell
dotnet test                                   # the whole solution
dotnet test tests\BimyRevit.Tests             # just the tests
dotnet test tests\BimyRevit.Tests --filter FullyQualifiedName~PullRouting
```

They run in under a second, need no Revit, and run in CI on every push — a
failing test stops the run before an installer is packaged.

A Revit add-in can't be tested end to end outside Revit: `RevitAPI.dll` is a
reference assembly over a host process, so anything that constructs a `Wall` or
touches a `Document` only works inside Revit (that is what
[the self-test below](#testing-the-ifc-import-unattended) is for). What *can*
be tested is everything that decides what happens — and that is where the bugs
have actually been:

| Covered | Why it earns a test |
| --- | --- |
| `PullRouting` | Which pull a project gets. A 404 means "nothing drawn yet" **or** "this API predates the native route"; a 409 `revit_native_unavailable` means "imported IFC — pull it as IFC", pinned against the server's verbatim body so that message is never shown to a user again. |
| `IfcInspector` | What is read from an IFC before Revit sees it: IFC2x3 / IFC4 / IFC4.3 schemas, metric and imperial units, storeys, the elements and their GlobalIds, files that are cut off, half nonsense, empty, or not IFC at all, and a 60 000-element model in one pass. |
| `IfcImportReport` | The reckoning after an IFC pull: native / family / fixed geometry per IFC type, and the difference between "the file has nothing to show" and "Revit could not build it". |
| `PullFailure` | That a failed pull says which step failed — download, read, convert or save — because each has a different remedy. |
| `RevitModel` (payload) | The client half of the `bimy-revit-model/1` contract with the app: field names, units, and an absent or `null` section meaning "none" rather than a lost build phase. |
| `JsonFetcher` | Real sockets against a local server: conditional `If-None-Match` pulls, a bodiless 304, the server's own error message, and a transfer that dies halfway through without leaving a truncated model behind. |
| `PullCache` | Per-environment ETags and `.rvt` paths — the record that makes a re-pull one round trip, and whose loss makes the next pull write `Tower (2).rvt` beside the file you were editing. |
| `SessionStore` | The token is never on disk in the clear, nothing unreadable throws, and a pre-1.1 session still migrates and decrypts. |
| `TargetPath` | The no-clobber rules: the folder a re-pull reuses, the free name beside an existing file, and whether a file open in Revit can be replaced at all. |
| `PlanGeometry` | Ring clean-up, winding and arc sweeps: a reversed hole or an arc bulging the long way round is invisible in plan and wrong in 3D. |
| `FailurePolicy` | The escalation that keeps an unattended IFC import from hanging on Revit's error dialog — and from looping for ever on a fix that doesn't stick. |
| `BimyPaths`, `BimyId`, `HexColor`, `PullSummary`, `ProjectRows`, `RelativeTime`, `BimyEnvironments` | Input the add-in doesn't control: pasted URLs, project names Windows refuses as file names, colours in three spellings, and what the summary admits it lost. |

Two conventions keep this working:

- **Revit-free logic belongs in a Revit-free file.** `ImportGeometry` converts
  and constructs; `PlanGeometry` does the arithmetic. `UnattendedFailureHandler`
  talks to `FailuresAccessor`; `FailurePolicy` holds the rules. New logic that
  can be written without a `Document` should be, so it can be tested.
- **The tests never touch your own state.** `BIMY_DATA_DIR` relocates
  everything the add-in writes (see [State and persistence](#state-and-persistence));
  the suite points it at a temp folder before any add-in code runs.

### Running a pull inside Revit, unattended

The questions that matter most about a pull can only be answered by a finished
Revit model: *is that door actually hosted in its wall? does it carry the
opening's own size? where did the building land?* The unit tests cannot see any
of that, and reaching it by hand costs a sign-in, the picker and a save prompt.

Build with `-p:SelfTest=true` (compiled out of every normal build), copy the
DLL into the Addins folder, and start Revit with the payload to build:

```powershell
dotnet build -c Release -p:SelfTest=true
$env:BIMY_SELFTEST_MODEL = 'C:\path\payload.json'   # the API's own response
$env:BIMY_SELFTEST_RVT   = 'C:\path\out.rvt'
& 'C:\Program Files\Autodesk\Revit 2026\Revit.exe'
```

Revit starts, builds the payload natively, saves the `.rvt`, writes
`out.rvt.selftest.txt` and exits. The report's first line is `PASS` or `FAIL`,
followed by what `Services/NativeChecks` asked of the finished model: every
door and window hosted by a wall *and* cutting it (no wall solid across the
opening's centre), every room placed, enclosed and within 10% of its payload
area, one Revit type per distinct payload size with each instance carrying the
size of the opening it stands in, every wall as thick as drawn, the plan
centred on the origin, placeholder wall materials replaced by "Default Wall",
and floors and ceilings still carrying their layers. The warnings the build
deletes so no dialog interrupts it are written to the log by kind.
Every one of those checks is there because it once shipped
broken.

Save a payload to feed it with:

```powershell
$t = '<api token>'
Invoke-RestMethod -Uri "https://bimy.app/api/export/revit-model/$projectId" `
  -Headers @{ Authorization = "Bearer $t" } -OutFile payload.json
```

### Testing the IFC import unattended

The IFC import never waits on Revit's "errors must be addressed" dialog:
`Services/Import/UnattendedFailureHandler` dismisses warnings, applies Revit's
own fix to each error (unjoin before delete), and rolls back at once if an error
has no way out, after which the import is retried without wall auto-join.

Same harness, pointed at an IFC instead:

```powershell
$env:BIMY_SELFTEST_IFC = 'C:\path\model.ifc'
$env:BIMY_SELFTEST_RVT = 'C:\path\out.rvt'
& 'C:\Program Files\Autodesk\Revit 2026\Revit.exe'
```

Revit converts the file, writes `out.rvt.selftest.txt` (first line `PASS` or
`FAIL`, then counts, the element-by-element import report, every failure it
handled, and what Revit made by category and API class) and exits.

### Packaging a Setup.exe locally

```powershell
pwsh -File build-installer.ps1 -SkipUpload   # build + package
pwsh -File build-installer.ps1               # ...and upload to GCS
```

The result lands in `installer\Output\`. The upload step pushes the same
Setup.exe to BIMy's `bimy-common-assets` bucket and needs a service-account key
(`$GCP_KEY_FILE`, or `~\bimy\infra\gcp.json`); without one it says so and skips,
so contributors outside BIMy can still build and package.

### What the installer does

Deploys the bundled layout Autodesk recommends, into **every** detected Revit
year at once:

```
%AppData%\Autodesk\Revit\Addins\<year>\BIMy.addin        <- manifest
%AppData%\Autodesk\Revit\Addins\<year>\BIMy\*.dll        <- payload
```

Per-user by default (no admin, no UAC); run it elevated and it also writes the
machine-wide `%ProgramData%` copy. Uninstall from Start → BIMy for Revit, or
Add/Remove Programs.

---

## Releasing

Two GitHub Actions workflows, both on `windows-latest`, both building the exact
same way you would locally.

### `build.yml` — every push and pull request

Builds Release and compiles the installer, then attaches the `Setup.exe` to the
run as an artifact. Nothing is published; this is proof the tree still packages,
and it gives a reviewer a build of the PR they can actually install. The runner
has no Revit, so it passes `-p:UseLocalRevitApi=false` to make the NuGet
reference-assembly path explicit rather than incidental.

### `release.yml` — on a `v*` tag

```powershell
git tag v1.3.0
git push origin v1.3.0
```

That is the entire release process. The tag is the single source of truth for
the version: it is passed to Inno Setup as `/DAppVersion`, so the Setup.exe, its
Add/Remove Programs entry and the GitHub release name cannot drift apart. (The
literal `AppVersion` in `installer\BIMy.iss` is only a fallback for local
builds, wrapped in `#ifndef`.) The workflow rejects a tag that isn't a numeric
dotted version *before* building, because `VersionInfoVersion` would otherwise
fail at the very end of the compile.

Each release gets two copies of the same binary:

| Asset | Why |
| --- | --- |
| `BIMy-for-Revit-Setup-1.3.0.exe` | Archival — one per version, permanently addressable. |
| `BIMy-for-Revit-Setup.exe` | Stable name, so `/releases/latest/download/BIMy-for-Revit-Setup.exe` always resolves and the README download link never needs editing. |

Release notes are generated from the commits since the previous tag, so a
readable commit log is the release changelog. `workflow_dispatch` can also be
used to re-cut a version by hand from the Actions tab.

---

## State and persistence

Everything the add-in writes lives in **`%LOCALAPPDATA%\BIMy\`** — *not* next to
the DLL, because a machine-wide install puts the DLL somewhere the user cannot
write, and because a plug-in update replaces that folder (which used to sign
people out).

| Path | Purpose |
| --- | --- |
| `session.json` | Environment + DPAPI-encrypted API token (current Windows user only). Migrated automatically from the old next-to-the-DLL location. |
| `pulls.json` | Per environment + project: last ETag (or, for an IFC pull, the fingerprint of the file), publish time, the `.rvt` path, and when it was pulled. |
| `models\<projectId>\model.json` | The downloaded native payload. Scratch — safe to delete. |
| `models\<projectId>\model.ifc` | The downloaded IFC (imported models). Scratch — safe to delete. |
| `models\<projectId>\import-report.txt` | The last IFC pull's full report: every IFC type, every element that did not arrive, every failure Revit raised. |
| `bimy.log` | Append-only run log. Never auto-truncated. |

Set **`BIMY_DATA_DIR`** to put all of that somewhere else — a machine whose
`%LOCALAPPDATA%` is redirected somewhere unusable, or a test run that must not
touch your real session (which is how the [tests](#tests) use it). The add-in
reads it once, at start-up.

Pulled Revit files go to `Documents\BIMy Models\` unless you choose otherwise.

Tail the log:

```powershell
Get-Content "$env:LOCALAPPDATA\BIMy\bimy.log" -Wait -Tail 50
```

---

## Troubleshooting

The **Status & log** button answers most of these — it shows who is connected,
to which environment, the add-in and Revit versions, and opens the log. That log
is the first thing to attach to a bug report.

**Windows SmartScreen says "Windows protected your PC" when I run Setup.exe.**
Expected: the installer isn't code-signed yet, and SmartScreen distrusts any
executable it hasn't seen often. **More info → Run anyway**. Code signing is on
the list for the 1.x release.

**No BIMy panel after installing.**
Restart Revit — the ribbon is built at startup, so an already-running Revit
won't pick up a fresh install. If it's still missing, confirm the manifest
landed: `%AppData%\Autodesk\Revit\Addins\<year>\BIMy.addin` should exist next to
a `BIMy\` folder. If the year folder isn't there at all, the installer didn't
detect that Revit — it probes for `C:\Program Files\Autodesk\Revit <year>\Revit.exe`,
so a non-default install location is the usual cause.

**"Load from BIMy" is greyed out.**
No session is saved on this machine, or BIMy rejected the saved one.
**Set API token…**, then check **Status & log**; both work from Revit's start
page. If BIMy can't be reached when Revit starts, the button stays available
and checks the session again when you press it.

**"This project has nothing to load yet".**
The project has no drawn or imported building for the API to serve. The dialog
offers a link straight to it in BIMy.

**"Your BIMy session was rejected".**
The token is wrong, revoked, or belongs to a different environment. Generate a
fresh one in **Settings → API tokens** and re-connect, matching the environment
to the host you use in the browser.

**The project list is empty.**
The token's workspace has no projects, or `/api/data` refused it. Paste the
project id instead — the pull itself doesn't depend on the list.

**Revit asks about unsigned add-ins on first load.**
Expected until the installer is code-signed. Click **Always Load**.

**Two BIMy panels on the ribbon.**
More than one `.addin` manifest in the same year folder points at a BIMy
assembly — typically a hand-copied one left over from an older build sitting
beside the installer's `BIMy.addin`. Delete the extra manifest from
`%AppData%\Autodesk\Revit\Addins\<year>\`, or uninstall and reinstall.

**MSBuild warning MSB3277 about version conflicts.**
Expected and benign — Revit's DLL graph drags in multi-version references.

**The installer says no Revit was detected, but Revit is installed.**
It looks for `Revit.exe` under `C:\Program Files\Autodesk\Revit <year>\` for
years 2022–2030. A Revit installed elsewhere, or a year outside that range, is
invisible to it. Open an issue with your install path.

---

## Extending

| Need | Where |
| --- | --- |
| A new element kind in Revit | Upstream first: the app's serializer (`frontend lib/ifc/revitModel.js`) must emit it — its parity tests force that. Then a factory in `Services/Import/` maps it to the Revit API (and until one exists, it is counted in the summary, never silently dropped). |
| Better Revit material names | Upstream — the canonical → Revit template name map (`materialBridge.js`) feeds both the payload and the IFC. |
| How a payload element becomes a Revit element | `Services/Import/*Factory.cs` — one factory per concern (walls, openings, slabs, roofs, solids, objects, rooms). |
| IFC import options (intent, auto-join) | `Services/RevitIfcImporter.ConvertToRevit`. |
| Different save behaviour | `Services/TargetPath`. |
| More columns / filters in the picker | `UI/ProjectPickerDialog` + `Models/ProjectDtos`. |
| A new endpoint | `Models/BimyEnvironment` (URL) + `Services/BimyApi` (call). |

The rule that keeps this honest: **the app decides what a building is; the
plug-in decides how it arrives.** All geometry *resolution* stays upstream —
this side maps resolved numbers onto Revit API calls and nothing more.

---

## Contributing

Issues and pull requests are welcome — bug reports especially, since the
add-in's failure modes are mostly environmental (a Revit year we didn't
anticipate, an install path we don't probe, a model that trips the IFC
importer). A good report includes the Revit year, the add-in version and the
tail of `%LOCALAPPDATA%\BIMy\bimy.log`, all of which **Status & log** hands you.

A few conventions worth knowing before you send a patch:

- **Nothing geometric belongs in this repo.** See [Extending](#extending) — if
  the fix is "Revit should also receive X", the change is upstream in BIMy's
  IFC generator, and this add-in gets it for free.
- **CI must stay Revit-free.** Anything that only compiles against a real
  `RevitAPI.dll` on disk breaks the build for every contributor without Revit.
  Check with `dotnet build -c Release -p:UseLocalRevitApi=false`.
- **New decisions come with a test.** Routing, parsing, naming, caching and
  arithmetic can all be written without a `Document` — see [Tests](#tests) —
  and `dotnet test` has to stay green for CI to package anything.
- **Don't touch the DPAPI entropy string or the legacy session file name** in
  `Services/Session.cs`. They are on-disk format, not identifiers; changing
  either silently signs every existing user out.
- The `.gitattributes` pins CRLF for `.ps1`/`.iss`/`.cmd` — these are launched
  by double-click as often as from a shell.

---

## License

[MIT](LICENSE). © 2026 BIMy.ai

"Revit" and "Autodesk" are trademarks of Autodesk, Inc. This add-in is not
affiliated with or endorsed by Autodesk.
