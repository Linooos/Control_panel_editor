# v4 Hook next build/test report (2026-12-29, VM guest `C:\WCB\wcb`)

Scope synced to guest (only these 8 files; guest SHA-256 verified equal to host):

- `deck_v4_model.h` `CF440CC27FAB341E...` (15101 B)
- `deck_v4_model.cpp` `EC180398CDFDE75B...` (39315 B)
- `deck_v4_wait.h` `CEAF5148E1014A90...` (2186 B)
- `deck_primitives_v4.h` `67D129049DB0D973...` (10977 B)
- `deck_primitives_v4.cpp` `6D66FB8F39B59692...` (96982 B)
- `deck_v4_renderer.cpp` `CC519300861CC4AE...` (87812 B)
- `tests/native/v4_model_tests.cpp` `FA63283E3A7EA21C...` (52744 B)
- `tests/native/v4_primitives_tests.cpp` `0E737E8DBC4262AC...` (35565 B)

Native tests (MSVC BuildTools, C++20, `out\v4-hook-next-native-tests.log`, host log
`artifacts/build/v4-hook-next-native-tests.log`):

- `v4_model_tests`: PASS (437 checks)
- `v4_control_tests`: PASS (512 checks)
- `v4_snapshot_tests`: PASS (314 checks)
- `v4_primitives_tests`: PASS (544 checks, 0 failures)
- `ALL_NATIVE_TESTS_OK`

Hook build (`src\renderer-v2\Hook\build_hook.bat x64`, exit 0, host log
`artifacts/build/v4-hook-next-build.log`):

- Built `C:\WCB\wcb\dist\wincontrolbar-hook-v2\WinControlBar.Hook.dll`
- Candidate copied to `artifacts/build/WinControlBar.Hook-v5-next-test.dll`
  (1,276,416 bytes; SHA-256 `73469D826907B46986494E8CB9A1D879481087E694F9AEA8A879F5B2E319DEDB`)
- Only warning: WinRT SDK header C4002 (`GetCurrentTime` macro), unrelated to v4.
- No v4 compile errors.

Legacy caveat:

- Guest `hook_tap.cpp` (`38231767DAD5149C...`, 252409 B),
  `deck_catalog_v2.cpp` (`7D5432A4B8E16153...`, 52353 B) and
  `deck_layout_v2.cpp` (`591FB309AD3253BD...`, 22832 B) differ from current host
  legacy-agent versions and were **not** overwritten.
- This candidate is latest-v4 + guest-old-legacy; lead must rebuild with final
  legacy files before publishing.
- Not tested: real XAML/Control Center visual layout, overlay attach point,
  multi-provider E2E, rollback fault injection, GUI/desktop/restart (not used).
