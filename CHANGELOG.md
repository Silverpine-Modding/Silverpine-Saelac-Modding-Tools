# Changelog

Created by Saelac and ChatGPT.

## 1.15.1

- Fixes reentrant Escape cleanup, blocks unintended turns while typing, and
  restores the Mods tab and input lock after a world picker.
  Inventory search reuses buttons; construction search
  and scrolling reuse sorted results and draw only nearby cards.
- Retains music rules across runtime replacement, retires finished requests,
  and reduces repeated mixer, volume, cue, and settings work.
- Keeps dialogue permissions tied to their own buttons and isolates failing
  dialogue transforms from the original conversation and other providers.
- Prevents stale companion data on reused slots, defers mid-load restores,
  and keeps recovery copies per affected save. Prefab restoration uses the
  source template without a second walk through the loaded world.
- Reduces temporary allocations for racial traits, water edges and batched
  tile refreshes. Shared artwork resolves directly by ID and pack copies
  recheck their source paths before writing.
- Excludes staged examples from builds. Preserves both plugin GUIDs and the
  1.15.0 public API. Adds regression and headless Mono hook checks.

## 1.15.0

- Exposes NPC racial membership by stable ID and effect type, including linked character definitions, mod-owned NPC components and active registered effects.
- Adds optional NPC stat modifiers, speaker and observer descriptions, and registration revision tracking. Existing trait registrations participate automatically.

## 1.14.0

- Adds RacialTraits.Register<T> and ModContext.RegisterRacialTrait<T> for
  selectable custom racial traits in the native custom-player creator.
- Uses stable owner-qualified IDs for selection, saved character definitions,
  previews and new-game application; supports optional custom icons and ordering.
- Hides registered traits from gameplay status icons by default, with an optional
  ShowInStatusDisplay opt-in independent of CLR class names. Creator previews,
  native effect visibility, gameplay callbacks and persistence remain unchanged.
- Adds framed trait persistence alongside unchanged native status-effect data.
  Missing providers and failed custom restores retain inactive recoverable data.
- Includes native load reconciliation, exact-registration cleanup, bounded
  payload validation, a standalone consumer example and regression checks.
- Preserves existing public APIs and plugin GUIDs. Native hooks install as the
  independent character.racial-traits feature; existing consumers need no update.

## 1.13.1

- Adds SharedArtApi.Delete and SharedArtLibrary.Delete, returning deletion
  counts and a recovery directory. Only the selected entry and its unshared
  images are removed; pack copies, source models and unrelated files remain.
- Copies the entry and available views to ArtLibrary/trash before deletion.
  Shared images remain active for other entries; recovery copies are not purged.
- Rejects malformed/unsupported manifests and unsafe paths before removing
  files. Serializes framework publishing, pack copying and deletion in-process.
- Adds an in-memory shared-art revision token so consumers can refresh cached
  entries and thumbnails across mods without continuously scanning the disk.
- Adds isolated shared-art safety/regression checks and consumer guidance.
  Existing public APIs, library schema and both plugin GUIDs are preserved.

## 1.13.0

- Adds framework-owned shared artwork at BepInEx/shared/ArtLibrary, usable by
  any mod without requiring Custom Item Loader. Existing version-1 entries
  remain compatible, including single-view and four-direction art.
- Adds SharedArtApi for listing, publishing, resolving views, and copying art
  into self-contained packs with collision-safe, content-addressed filenames.
- Bundles the framework's Newtonsoft.Json dependency in the build output.
- Adds optional ModToolSession.EscapeHandler for unsaved-change prompts or
  picker/drag cancellation. Normal close and host teardown bypass the handler;
  thrown handler errors fall back to emergency cleanup. Existing consumers
  keep their prior Escape behavior unless they opt in.
- Extends compatibility checks to nested public API types and tests the new
  Escape handling. Existing framework APIs and both plugin GUIDs are preserved.

## 1.12.1

- Fixes tile refresh becoming unavailable after Silverpine destroys the
  framework's initial runtime object during bootstrap. Scene loading and API
  calls now recreate the coroutine host without reinstalling persistent hooks.
- Clears abandoned coroutine handles when a host is destroyed, so subsequent
  refresh requests from any mod can run. Native water-effect ownership survives
  host replacement; consumer APIs and save data are unchanged.
- Adds simulated host-lifecycle and multi-consumer queue regression tests.

## 1.12.0

- Calls the tile-refresh API after native floor construction and deconstruction.
- Refreshes native abyss/wall faces as well as grass and water edges after edits.
- Runs the refresh queue on the persistent framework runtime so plugin-host
  destruction during bootstrap does not stop the service or remove its hooks.
- Adds ModTileVisuals for refreshing grass overgrowth and water-edge shading
  at one turf, a deduplicated batch, or a rectangle. Includes all eight
  neighboring cells by default so borders and diagonal water corners update.
- Adds coalesced deferred requests that wait two frames after the last edit
  for native tile registration, Start, and deferred destruction to finish.
  Pending work is canceled on save load, world unload, and active-scene change.
- Tracks native water-edge instances and replaces only those owned effects
  when refreshing, preventing duplicate shading without deleting other children.
- Adds bounded-batch and game-API checks, standalone integration examples,
  and the independent visuals.tiles feature status. No continuous world scan,
  terrain mutation, save-format change, or consumer migration is required.

## 1.11.0

- Adds offline ModInventory.Capture() for loaded plugin identities and installed
  patcher assembly versions, with partial-inventory warnings and metadata-only
  reading that never loads patcher code.
- Framework Status now includes patcher assemblies.
- Documents the separate, optional Mod Update Checker addon. The framework
  contains no update requests and does not bundle or require that addon.
- Retains both plugin GUIDs and all existing public APIs.

## 1.10.4

- Applies opaque dark backgrounds to Framework Status and Audio Settings.
- Restores the main-menu launcher and inventory Mods page's original colors.
  Keeps the background scroll lock from 1.10.3 and all existing audio controls.

## 1.10.3

- Freezes the inventory Mods list's mouse-wheel scrolling, dragging, and
  inertia while a mod GUI owns a session. Restores its previous enabled state
  on close, including failed opens and emergency Escape, without disabling
  consumer GUI scroll views or changing existing registration APIs.
- Gives the main-menu launcher and inventory Mods page an opaque dark
  background. Keeps native tabs, borders, and consumer GUI styling unchanged.

## 1.10.2

- Removes construction-search blanket focus resets introduced with the B
  shortcut. Only releases the search field's keyboard focus on an outside
  click, before drawing buttons, without consuming clicks or resetting mouse
  capture. The B toggle and emergency Escape behavior remain available.

## 1.10.1

- Adds an optional, configurable construction-menu toggle shortcut, default B.
  Uses the existing Construct ability, including base-game and mod entries.
- Guards the shortcut during conversations, other tool sessions, text input,
  turn processing, interacting status effects, and exclusive pause menus.
  Construction search accepts the bound key as text; Escape still closes it.

## 1.10.0

- Preserves all 1.9.3 public/protected APIs and both framework plugin identities.
- Handles emergency Escape during world input, isolates session close failures,
  and automatically closes attached framework windows and overlay roots.
- Makes music cue handles refer to exact registrations; adds cancellable,
  shared audio loading without changing the original overload.
- Adds inventory mod search, optional owner grouping, and layout recalculation
  after screen/canvas changes while retaining three columns and scrolling.
- Adds optional ModContext ownership and exact registration cleanup across
  menus, dialogue, construction, audio, and save extensions.
- Adds same-owner prefab aliases and versioned per-save text payloads in atomic
  companion files. Preserves missing-owner/failed-migration data and backs up
  existing saves before overwriting after missing-content warnings.
- Initializes features independently and adds Framework Status to both menus
  with availability, plugin/menu listings, session/music state, and recent errors.
- Adds automated compatibility and failure-path checks; native UI/audio behavior
  still requires validation in Silverpine.

## 1.9.3

- Adds the `DialoguePromptTransforms` registry for conditional, non-mutating
  dialogue-history, world-lore, and environment prompt transformations.
- Contains transform activation and callback failures so consumer prompt
  customization cannot break Silverpine's native prompt pipeline.

## 1.9.2

- Adds an in-assembly compatibility plugin for the legacy
  `renegadex.silverpine.moddingtools` BepInEx GUID. Consumer plugins built with
  that hard dependency now load through `Saelac.Silverpine.ModdingTools`
  without requiring a separate redirect DLL.

## 1.9.1

- Provides shared main-menu and in-game menu registration, guarded GUI
  sessions, player-input locks, world-input suppression, and an emergency
  Escape close path.
- Provides scaled IMGUI helpers and reusable native-style UI behavior.
- Adds serialized-prefab registration, injectable construction categories,
  construction previews, native placement support, and free-build support.
- Adds custom audio loading and ownership, priority music, map-area and
  dialogue hooks, wildcard matching, late mixer binding, independent mixer
  bypass, and expandable per-mod volume controls.
- Adds a scrollable conversation-action menu with a pinned, native-sized Leave
  button and isolated scroll-wheel input.
- Adds the `DialogueInputActors` registry for dialogue-aware input decisions.
- Documents a standalone AI/developer integration contract and the Silverpine
  plugin-lifetime rules required by consumer mods.

Public Release builds are optimized and do not contain debug symbols.
