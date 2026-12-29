# v4 Hook: fixed row frames, provider sections, host-global activity indicator

Status: **v4 Hook + native tests compile and pass in the VM guest** (MSVC
BuildTools, latest v4 sources synced only); real Control Center/XAML regression
(P5) is still pending. No runtime visual verification has been claimed yet.

Scope (v4 Hook only; no Hub/protocol/catalog wire change, no legacy v2 files, no
App C# files, no commit/push, no external information written, About untouched):

- `src/renderer-v2/Hook/deck_v4_model.h/.cpp` (pure contract helpers only)
- `src/renderer-v2/Hook/deck_v4_wait.h`
- `src/renderer-v2/Hook/deck_primitives_v4.h/.cpp`
- `src/renderer-v2/Hook/deck_v4_renderer.cpp`
- `tests/native/v4_model_tests.cpp`
- `tests/native/v4_primitives_tests.cpp`
- this review note

## P2 — fixed template frame heights + vertical centering

Template heights are a pure, WinRT-free contract in `deck_v4_model.h`
(`TemplateFrameV4`, `TemplateFrameForV4`, `kTemplate*HeightV4`). They match the
App read-only preview constants in `ControlPreviewModel.cs` and never travel in
v4 snapshot/blueprint/props.

| template | fixed root height (DIP) |
| --- | ---: |
| `v4.slider_row` | 42 |
| `v4.slider_with_state` | 42 |
| `v4.info_row` | 60 |
| `v4.action_tile` | 48 |
| `v4.split_tile` | 48 |

Renderer changes in `BuildGroupUi`:

- Unknown template ids are rejected with `unknown_template` before any row is
  built (never treated as a row; no Canvas template implementation in this
  round).
- Each template root Grid now uses `row.Height(frame.height)` instead of
  `MinHeight(36)` / `MinHeight(48)`. Content can no longer grow a row.
- Every child placed in the row is `VerticalAlignment=Center`, including the
  optional spacer (previously stretched). Horizontal Auto/Star columns, grow
  spacer behavior, title ellipsis (`MakeTitleBlock`), on/offline opacity and
  event wiring are unchanged.
- Intrinsic child heights are kept (`slider` MinHeight 32, state/button 36,
  info action 36, tile action 48, trailing 32) and cannot affect row height.
- `v4.info_row` keeps its existing `maxLines` 1..3 handling in the text
  primitive; it is centered within the fixed 60 DIP frame and existing
  trimming/ellipsis behavior is unchanged.

`TestTemplateFrameContract` locks all five values, constants and unknown-id
behavior.

## P3 — one top-level section per non-empty provider, plugin divider between sections

Pure grouping helper in `deck_v4_model.h/.cpp`:
`PlanProviderSectionsV4(providers)` returns one entry per provider with at least
one group (provider order preserved, group indices are deployment order, empty
providers skipped, offline providers kept). `ProviderSectionHasDividerBeforeV4`
is true only for sections after the first, so a single provider never gets a
divider or an empty section.

Constants: inner group gap `4 DIP`; divider thickness `1 DIP`; divider gap
`8 DIP` above/below (StackPanel spacing accounts for the lower 4 DIP so the
visual gap is 8 DIP on both sides).

Renderer changes:

- `V4SectionUi` owns a vertical `StackPanel` root per provider section. All
  groups of the provider are appended inside it (4 DIP spacing, no divider).
- Sections after the first prepend a plugin-owned `Border`
  (`WinControlBar_V4Divider_<n>`, 1 DIP high, hit-test invisible) with the
  theme palette border color (`ThemePaletteV4::border_normal`, Light/Dark), with
  a neutral fallback color if brush creation fails. The palette is derived from
  the same `current_theme` used for primitives.
- Flat `groups` is retained for state/events/updates; `sections` holds the
  mount model. Section roots own the measured native inner-column width/left
  margin; group roots stretch inside the section.
- `RowsAttached`, SlidersGroup row expectation, `inserted_defs` count and
  L1Grid native row shift/rollback now count **sections**, not groups.
  Unmount removes section roots, restores native rows/spans/definitions with
  the existing conflict/taint logic, then disposes groups.
- Section visibility is synchronized after visual updates: a section (and its
  divider) is visible while any group in it is visible; offline sections keep
  their dimmed rows and visible divider.
- `v4_rows_mounted` now logs `sections=<n> groups=<n> items=...` (adds
  `sections=` while keeping `groups=` compatible).

`TestProviderSectionPlan` locks provider order, group order, empty-provider
omission, offline section retention and divider boundaries.

## P4 — remove per-control waiting marks; one host global activity badge

Primitives (`deck_primitives_v4.cpp/.h`):

- Removed `MakeWaitMark()`, all per-control `m_ring` / `m_mainRing` /
  `m_moreRing` TextBlocks, the slider trailing ring column (`ringCol`) and all
  control-level `set_wait_phase` overrides. Base `PrimitiveVisual::set_wait_phase`
  remains a documented no-op for source compatibility; the renderer no longer
  calls it.
- `v4.button`, `v4.state_button`, `v4.split_state_button` (main + more),
  `v4.slider_trailing_button`, `v4.slider` keep glyph/label/content visibility,
  centering and layout columns unchanged while pending or busy. Disabled /
  opacity / pending re-entry guards are preserved (main/more remain independent,
  slider pending commit still pins preview and blocks new gestures, ack/reject/
  timeout behavior unchanged).
- Slider layout has only slider + value columns; no hidden ring column.

Host renderer (`deck_v4_renderer.cpp`):

- One fixed 24x24 DIP badge (`WinControlBar_V4GlobalActivity`, rounded Border +
  centered TextBlock) is created by the renderer. It is mounted in a transparent
  overlay Grid (`WinControlBar_V4ActivityOverlay`) appended to the native parent
  Grid sharing L1Grid's cell, aligned top-right (Margin top 8, right 10), or as
  a fixed FooterGrid slot if no ancestor Grid is available. It is never inside
  L1Grid rows or any template. `IsHitTestVisible(false)`; Visibility stays
  Visible and only its own `Opacity`/`Text` change, so showing/hiding cannot reflow
  templates or native rows.
- Badge colors use Light/Dark `ThemePaletteV4` (`accent` foreground, palette
  border, opaque effective background over the card backdrop), with a neutral
  fallback on brush failure.
- Phase text cycles `• / •• / •••` every 300 ms using
  `WaitPhaseForTickV4` / `WaitMarkTextForPhaseV4`; no Storyboard, no
  ProgressRing.
- Aggregate helper in `deck_v4_wait.h`: an item contributes when it is online,
  visible, enabled and (`busy` or `PendingForDisplay()`). Multiple pending items
  still show one badge; clearing one item does not hide it while another
  remains; it hides when the last contribution clears. This is display-only and
  never blocks other controls from accepting input.
- Lifecycle: mount after a successful row transaction; unmount/clear on
  `ClearUi`, legacy priority, link loss, no groups, and renderer shutdown. If
  the indicator detaches or injection fails, the renderer hides/removes its own
  node, logs `v4_activity_mount_failed`, and leaves L1 row transaction and
  rollback untouched (no fallback to per-control animation). Transition logs:
  `v4_activity_mount mode=overlay|footer_slot`, `v4_activity_show active=<n>`,
  `v4_activity_hide`.

Tests:

- `v4_model_tests.cpp` adds `TestGlobalActivityAggregation`: aggregation inputs,
  hidden/disabled/offline exclusion, two concurrent pending model items where
  one ack keeps the indicator visible and the second hides it. Existing
  concurrent per-item state tests remain.
- `v4_primitives_tests.cpp` keeps the 300 ms phase/text helper assertions (now
  documented as host-badge helpers) and adds source-level assertions that no
  `MakeWaitMark`, `m_ring`/`m_mainRing`/`m_moreRing`, `ringCol`,
  `set_wait_phase` or `waiting ?` glyph-hiding logic remains in the primitives,
  and that renderer no longer calls `set_wait_phase` and contains the section/
  activity/template markers.

## Verification status

- Host: no MSVC / C++ compiler; static review only.
- VM (`C:\WCB\wcb`, MSVC BuildTools, 2026-12-29): synced **only** the 8 v4 files
  above via vmtools (`deck_v4_model.h/.cpp`, `deck_v4_wait.h`,
  `deck_primitives_v4.h/.cpp`, `deck_v4_renderer.cpp`,
  `tests/native/v4_model_tests.cpp`, `v4_primitives_tests.cpp`) and verified
  guest SHA-256 == host SHA-256.
  - Native tests: `v4_model_tests` PASS (437 checks), `v4_control_tests` PASS
    (512 checks), `v4_snapshot_tests` PASS (314 checks),
    `v4_primitives_tests` PASS (544 checks, 0 failures) — log
    `artifacts/build/v4-hook-next-native-tests.log`.
  - Hook build: `src/renderer-v2/Hook/build_hook.bat x64` exit 0; output
    `WinControlBar.Hook.dll` (1,276,416 bytes, SHA-256
    `73469D826907B46986494E8CB9A1D879481087E694F9AEA8A879F5B2E319DEDB`)
    copied as candidate `artifacts/build/WinControlBar.Hook-v5-next-test.dll`;
    build log `artifacts/build/v4-hook-next-build.log`. Only WinRT SDK header
    warning C4002 (`GetCurrentTime` macro) appeared; no v4 compile errors.
  - **Legacy sync caveat**: guest `hook_tap.cpp`, `deck_catalog_v2.cpp`,
    `deck_layout_v2.cpp` were intentionally not overwritten (guest versions
    differ from the current host legacy-agent edits). This candidate is
    therefore latest-v4 + guest-old-legacy and must not be treated as the final
    merged DLL; lead should rebuild with the final legacy files.
- Real XAML/Control Center regression (P5): **not yet done** — indicator overlay
  attach point and parent-Grid visual tree, divider appearance, section spacing
  and L1 rollback with multiple providers still need VM/real-host evidence.

## Risks / open items for VM + P5

1. **Indicator host discovery**: preferred overlay relies on L1Grid's visual
   parent being a Grid. If the real tree differs, the FooterGrid slot is used.
   Both paths need real Control Center screenshots/interaction checks; the
   overlay must not overlap native title/command hit areas (`IsHitTestVisible`
   is false) and must restore cleanly when legacy v2 takes priority.
2. **Divider color visibility**: uses `border_normal` light/dark tokens; check
   contrast on real Mica/card backdrops and confirm `StackPanel.Spacing` does
   not add spacing for Collapsed groups in the installed WinUI version.
3. **L1 transaction count**: inserted rows/row shifts and `RowsAttached` now use
   section count. Existing single-provider behavior should remain equivalent
   (one section = one row); multi-provider/offline and 0-group-provider cases
   need VM E2E and rollback conflict injection.
4. **Fixed heights vs. fonts/DPI**: 42/60/48 DIP + `MaxLines` 1..3 need visual
   check at 100%/150% DPI and both themes; text scaling >100% may clip inside
   fixed frames (by design, row height must not be content-driven).
5. **Legacy coexistence**: another agent may have concurrent changes in
   `hook_tap.cpp`, legacy v2 files and App C#; any VM build that includes their
   unfinished edits must be treated as a mixed candidate and rebuilt cleanly by
   the lead.
