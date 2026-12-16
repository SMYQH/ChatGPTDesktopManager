# Theme and manager performance

## Scope

These local synthetic measurements cannot establish the latency of a signed-in ChatGPT or Codex session. See the [palette comparisons](#palette-and-tint-measurements-on-2026-12-16) for the latest results. The initial tests on 2026-12-14 used Windows 10.0.19044 x64, 12 logical processors, .NET SDK 10.0.405, Release x64, Edge 159.0.4402.55, software rendering and a 1254 × 707 CSS pixel viewport. No GPU, VRAM, actual display FPS or Electron child process measurements were taken.

The same test harness was built against the old and revised implementations of `WallpaperStyle` and `LoopbackCdpConnection`. The old version came from `d31107cc27365abb5fc1fa19be1dce948dc9cc2d`. Only the old request writer's visibility changed so the harness could call it. A local MSBuild import substituted these files in separate scratch builds. Both variants used the same checkout and independent profiles. Runs used the order old/new, new/old, old/new. The original JSON files stay in local `artifacts/bench/pair-{old,new}-{1,2,3}` folders. Each includes a revision record. The measured product source fingerprint was `0830D59F9117D6FE1D213F08D7F4003E450BD00D92896D925DE9E2F4CE23C5BA`. These paired figures predate the subsequent shell, Settings and verification changes. Use a fresh regression report for the current checkout.

[LongConversation.html](../tests/ChatGPTDesktopManager.Windows.Tests/Fixtures/LongConversation.html) uses 1,200 messages and 24,026 starting elements. Each message includes formatted content, action buttons, code, a table and an SVG. A seeded 1280 × 720 PNG resists compression. Its stylesheet exceeds 4.3 million characters. Each run exercises five states in a fresh browser profile. Per state it requests 32 scroll jumps including both extremes, eight 12-message history inserts and eight switches each for task view, settings, sidebar and conversation. Further checks exercise 32 tint writes, four image changes and 12 virtual list replacements.

Synchronous timings include a forced geometry read in the fixture to measure recalculation and layout. Production code has no scroll listener or per-frame measurement. FPS here means animation callbacks per second. Long tasks come from PerformanceObserver. Missed 60 Hz intervals are estimates from callback gaps. The benchmark checks paint after decoding and again after navigation. It rejects image decode on slider changes, stylesheet mutation during navigation, failure to reach both ends, missing paint and residual styles or rows after cleanup.

## Three paired runs

Each cell is the median of three runs. For repeated operations each run reports its mean first. Wall times in milliseconds include the indicated fixture operations only.

| Measurement | Old | Revised at measurement |
| --- | ---: | ---: |
| Task switch without wallpaper | 46.26 | 42.35 |
| Task switch with wallpaper | 84.05 | 52.25 |
| Extra task switch time, paired within each run | 37.83 | 9.90 |
| Conversation replacement without wallpaper | 34.99 | 37.06 |
| Conversation replacement with wallpaper | 79.28 | 45.36 |
| Extra conversation time, paired within each run | 42.92 | 8.58 |
| History insertion with wallpaper | 4.19 | 3.80 |
| Replace virtual rows | 12.09 | 7.82 |
| Open or close settings | 1.55 | 1.91 |
| Collapse or expand sidebar | 2.34 | 2.66 |
| Apply including verification | 382.70 | 178.90 |
| Explicit recheck | 186.50 | 48.90 |
| Resume and verify | 357.90 | 171.70 |
| Change image and verify | 592.85 | 114.15 |
| Tint change including its probe | 30.95 | 3.80 |
| Scroll frame p95 with wallpaper | 17.80 | 18.00 |
| Maximum switch gap with wallpaper | 175.60 | 117.70 |
| Longest switch task with wallpaper | 175 | 117 |

For traceability, applied task switch means were 83.06, 84.09, 84.05 ms and 52.25, 53.30, 51.34 ms. Tint means were 30.95, 31.62, 30.95 ms and 4.41, 3.80, 3.73 ms. The worst observed switch gap was 186.6 ms before and 118.1 ms after. The median estimated missed switch intervals fell from 37 to 23. Each applied switch test still reported four long tasks. Settings, sidebar and scroll p95 were slightly slower in this series. The visible long-scroll freeze was not reproduced. Neither implementation missed an estimated 60 Hz interval or recorded a long task in the applied scroll segment.

| Current fixture state | Scroll callbacks/s | Scroll p95 ms | Task switch ms | Conversation ms | Longest switch task ms | Switch missed intervals |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Plain | 59.96 | 17.9 | 42.35 | 37.06 | 92 | 17 |
| Applied | 60.12 | 18.0 | 52.25 | 45.36 | 117 | 23 |
| Paused | 60.11 | 17.6 | 41.73 | 37.72 | 99 | 17 |
| Resumed | 60.00 | 17.7 | 51.63 | 46.50 | 120 | 22 |
| Restored | 60.00 | 17.4 | 41.95 | 62.13 | 96 | 17 |

State order, browser caches, garbage collection and host load matter. Even the unstyled conversation replacements can take tens of milliseconds. The restored conversation timing was especially variable. Use within-run deltas and retain the raw distributions. Do not extrapolate these callbacks to native compositor performance.

## Cost investigation

The old rules matched arbitrary ancestors and a large collection of background classes. New rules key off known shell, sidebar, pane, footer and composer structures. The verifier checks each structural selector separately and walks from footer markers to their direct parents. An extra instrumented recheck measured median aggregate selector time of 239.3 ms before and 29.9 ms after. Instrumentation ran after the timed route tests. The additional calls were cheaper than the old grouped match on this DOM.

The changing tint no longer inherits through the transcript. Registration belongs to the stable image sheet. Re-registering it on every slider update was slower in a separate trial. Slider updates still verify computed alpha and the root image. All six paired runs recorded zero slider image decodes and zero navigation writes. Full verification still checks the current surface and visible paint before and after decoding.

[ManagerWorkloadTests](../tests/ChatGPTDesktopManager.Windows.Tests/ManagerWorkloadTests.cs) imports two images including a 3840 × 2160 fixture, saves them, alternates ten preview decodes and validated loads, builds twelve full CDP requests, parses their contents and opens saved files exclusively. The median combined import went from 42.83 to 40.19 ms and save from 16.36 to 15.16 ms. The median of each run's five preview times per image went from 7.93 to 8.08 ms for 4K and from 32.67 to 33.82 ms for noise. A 756-byte tint request avoids another 4,322,711-byte wallpaper request.

The request writer sends UTF-8 Base64 segments directly to the JSON writer. Fixed-size suffix writes and extra space for escaped CSS prevent a second large buffer. Typical per-request allocation rose from 4,335,040 to 4,352,680 bytes as structural coverage grew. A stress test checks the maximum escaped CSS case. Timing was sensitive to testhost warmup. The pooled median of 36 request times per version across separate testhosts was 3.49 ms before and 4.21 ms after. A separate same-process experiment alternated both builders in each order, with eight warmup pairs and 48 measured pairs per run. Over three runs, 144 measurements per builder gave medians of 1.99 and 1.81 ms, with p95 of 3.09 and 3.08 ms. Treat this as a small encoding change. Most measured savings were inside the browser.

The manager workload ran inside a testhost including the runtime and codecs. Old and new median CPU times were 1,609 and 1,688 ms over median elapsed times of 1,162 and 1,228 ms. Median working set ended at 287,133,696 and 287,592,448 bytes. Private bytes ended at 370,802,688 and 371,273,728. Initial memory differed. These endpoints cannot establish a leak or the installed manager's footprint. The private WinUI fixture records page readiness, preview lifetimes, handle counts and hidden idle CPU separately. It releases the current preview on hide, checks old sources via weak references after idle sampling, and loads a fresh preview on resume. Only this isolated test forces collection.

## Route wrapper verification

Three later pairs on Windows x64 with Edge 159.0.4402.55 compared the same root selectors in the 24,026-element fixture. Both builds preserved inactive frames. Restricting the search to the root and its direct children reduced document queries from 102 to 100 per full verification. The median uninstrumented recheck fell from 47.5 to 43.1 ms. The median of the instrumented query totals fell from 19.4 to 12.7 ms. Those totals exclude local element matches. Each recheck still covered both sides of image decoding. A separate interaction fixture rejected opaque sibling wrappers in both builds.

Median apply time changed from 187.2 to 178.8 ms. Median slider time changed from 4.00 to 4.22 ms, task switching from 53.80 to 55.16 ms and scroll p95 from 17.9 to 17.7 ms. The slider code was unchanged. All six trials met the original timing thresholds. The local comparison in `artifacts/review-1431/route-x23233/measurements.md` records the alternating run order, source snapshots, build hashes and measurements. Product fingerprints start with `B514E4BF144BE620` and `567EE1A54ED3D3A3`. These synthetic results cannot establish live frame rates.

## Slider surface checks

Readiness and slider checks need one visible surface. The previous selector collected all matching elements on every check. The revised probe checks the first match and searches the remaining matches if that element is invisible. Full verification still checks all matching surfaces before and after image decoding.

Three synthetic Edge 159.0.4402.55 profiles on Windows x64 each compared 16 pairs of 32 slider changes on the same long conversation after one warmup pair. Each version went first eight times per profile. The revised check was faster in 47 of 48 pairs. Median paired savings per slider change were 1.085, 0.735 and 0.925 ms. The control fixture also checks an invisible first route, a visible later route and a page without a visible route.

Three additional pairs used a fresh profile per run. Median slider time changed from 4.14 to 3.79 ms, conversation switching from 49.31 to 49.56 ms and full verification from 44.8 to 45.6 ms. All 54 comparisons met the existing thresholds. The local study in `artifacts/review-1431/slider-21270bf/measurements.md` retains the earlier slider and conversation failures. Task switching changed from 55.71 to 63.04 ms, while the unstyled median changed from 45.22 to 50.66 ms. Another 12 pairs on a shared page verified that both versions produced identical image and tint CSS. The median paired task-switch difference was +0.39 ms. These results cannot isolate the cause of the larger difference between profiles.

## Footer matching during navigation

Four of 27 timing checks exceeded the original limits before the footer change. Conversation switching exceeded its limit twice. Restored conversations also slowed in those runs. A separate synthetic test isolated the cost of matching the footer backing and its pseudo-elements. The revised selector checks the complete parent chain before looking for a direct footer marker. It preserves the same wrapper types and active route checks.

On the same 24,026-element page in Edge 159.0.4402.55, the revised selector reduced task switch time in 12 of 12 pairs and conversation time in 10 of 12. Median paired savings were 6.615 and 6.445 ms respectively. Three further pairs used separate builds and fresh profiles. Median task switching changed from 52.05 to 48.76 ms and conversation switching from 47.40 to 43.78 ms. Median settings and sidebar costs increased by 0.29 and 0.40 ms. All 54 comparisons met the unchanged thresholds. The local studies in `artifacts/review-1431/navigation-f49306e/measurements.md` and `artifacts/review-1431/navigation-f49306e/rebuilt.md` retain the original failures, checks and distributions.

## Private WinUI run

The five-minute trial used product SHA-256 `E82ABA78FC9758C45B5FFACFF7CA219612A2E60DF2499BEF3DC10D41E5E6A589` at 125% scaling. Local evidence is in `artifacts/tests/run-20261214-135653-b75bda1a/isolated-*/layout.json`. This run predates test-only changes to screenshot backing, diagnostics event observation, build checks and source reporting. The product source remained the same.

| Measurement | English | Simplified Chinese |
| --- | ---: | ---: |
| Fixture readiness in ms | 594.2 | 605.3 |
| Page readiness range across 16 visits in ms | 53.4–75.6 | 56.6–76.6 |
| Dispatch 32 synthetic slider changes in ms | 1.98 | 2.11 |
| Observed final value in ms including debounce | 316.4 | 310.9 |
| Tint writes / image writes in this burst | 1 / 0 | 1 / 0 |
| Private bytes at hide and after 300 seconds | 146,980,864 to 137,723,904 | 147,943,424 to 134,926,336 |
| Handles at hide and after 300 seconds | 1,337 to 1,357 | 1,344 to 1,266 |
| Hidden CPU time in ms | 109.375 | 62.5 |
| Mean CPU across 12 logical processors | 0.003% | 0.002% |
| Old preview sources alive after test collection | 0 of 60 | 0 of 60 |

Each run used a private non-input desktop, synthetic renderer and a local catalog. Each language visited four pages at both 420 and 1160 DIPs, in light and dark themes. Sampling started 500 ms after hiding the window. The preview test forced collection only after taking all idle samples. The English handle count rose by 20 before collection, then fell to 1,229. The Chinese count fell to 1,231 after collection. Other build and test work ran concurrently. These short samples cannot rule out slow resource growth. The normal tray, real renderer and GPU were outside the test.

## Palette and tint measurements on 2026-12-16

These measurements used Windows 10.0.19044 x64, SDK 10.0.405, PowerShell 7.7.0, Release x64 and Edge 159.0.4402.55 in software rendering mode. The reference build came from `f98a1e05e3f647c680ad5431c7fc72faf3e7c791`. Both versions ran the same 24,026-element conversation in fresh profiles. The fixture file and timing thresholds stayed unchanged.

Separate scratch builds ran the original and the revised wallpaper workloads back to back. The reference version ran first in pairs 1 and 3. The revised version ran first in pair 2. The English private manager fixture sampled hidden idle time concurrently. Each cell below is the median of three runs in milliseconds. Repeated operations use each run’s mean except for the stated p95.

| Wallpaper workload | Original | Revised |
| --- | ---: | ---: |
| Apply and verify | 169.60 | 167.90 |
| Explicit verification | 43.10 | 45.60 |
| Tint update and probe | 3.71 | 2.32 |
| Applied scroll p95 | 17.50 | 17.80 |
| Task switch | 52.74 | 48.76 |
| Conversation replacement | 46.99 | 44.52 |
| History insertion | 4.04 | 3.81 |
| Settings toggle | 1.84 | 1.56 |
| Sidebar toggle | 2.87 | 2.95 |
| Resume and verify | 155.10 | 159.30 |

The tint now reads a style flag on the root. Changing the slider no longer repeats a shell search in the tint stylesheet. This also prevents a remaining tint sheet from covering the native page or a gradient after the image clears. The production probe still checks the visible route, computed alpha and image. Full verification limits the generated composer class search to the composer layout.

The original tint means were 4.46, 3.71, 3.39 ms. The revised means were 2.31, 2.32, 2.48 ms. Tinting took less time in each pair. Explicit verification, scroll p95 and resume had slightly higher medians. All six runs recorded zero slider image decodes, zero navigation writes and zero estimated missed intervals in the applied scroll segment. Local measurements are in `artifacts/theme-ready/timing/pair-{1,2,3}`. These figures describe the fixture only.

A warmed palette-only request initially allocated 171,424 bytes for 31,979 bytes of JSON. Shared UTF-8 rule segments and a preallocated request reduced this to about 74 KB. The allocation test includes temporary buffers and requires less than 85,000 bytes. With an image, a palette and 8,192 escaped newlines in a ZIP, the original 48 KiB allowance fell 281 bytes short. A 52 KiB allowance avoids doubling the four-megabyte buffer. The native preview uses its 278 × 156 DIP frame multiplied by display scale. On a 1920 × 1080 input at 100%, the decoder produces 277 × 156 pixels, down from 320 × 180. The preview retains no second image for palette changes.

### Release build checks

The modified 0.2.5 checkout kept the original baseline from `f98a1e05`. The baseline run `run-20261216-003933-2b398b64` used product SHA-256 `5ED1A444A1208694C019605CBA95D9D40001896664F3797D285D6C402C10894D`. Of 60 declared controls, the old private fixture observed 60, laid out 48 and exercised 16.

Run the following from the repository root. Preserve the original baseline folder or supply an equivalent run from the unchanged revision. The two Headless repeats use the same browser, data set, configuration and thresholds. The comparison checks the wallpaper workload. The additional Tidepool workload uses a separate file.

```powershell
$baseline = './artifacts/theme-baseline/run-20261216-003933-2b398b64'
./scripts/Test.ps1 -Mode All -Platform x64 -PrepareTestBuild -IsolatedVisual -InstalledChatGpt -VisualIdleSeconds 300 -BaselineDirectory $baseline -ReportDirectory ./artifacts/theme-acceptance
1..2 | ForEach-Object {
    ./scripts/Test.ps1 -Mode Headless -Platform x64 -BaselineDirectory $baseline -ReportDirectory ./artifacts/theme-acceptance-repeat
}
```

This Release x64 run used the same Windows, PowerShell, SDK and Edge versions as the comparison. Product SHA-256 was `33EC716A1DEC8EDF4881F5752D7F6883D22D56614517C36A15D308E6519CD5FA`. Test suite SHA-256 was `D517B7B5D97A3E1D5B2124977288271D10BF7DEBD3221FA27B94AFA0D54076BA`. The local report directories are `artifacts/theme-acceptance/run-20261216-060238-a53a242e`, `artifacts/theme-acceptance-repeat/run-20261216-060920-d540dc6a` and `artifacts/theme-acceptance-repeat/run-20261216-061038-196c9873`.

All nine timing comparisons passed in each run. Values below are three-run medians in milliseconds. The second case adds Tidepool to the same wallpaper.

| Operation | Wallpaper | Wallpaper and Tidepool |
| --- | ---: | ---: |
| Apply and verify | 179.00 | 185.40 |
| Explicit verification | 42.80 | 50.00 |
| Tint update and probe | 2.36 | 2.63 |
| Applied scroll p95 | 17.60 | 17.80 |
| Task switch | 51.50 | 52.48 |
| Conversation replacement | 45.96 | 46.52 |
| History insertion | 4.37 | 3.99 |
| Settings toggle | 2.05 | 2.07 |
| Sidebar toggle | 3.11 | 2.99 |
| Resume and verify | 149.40 | 189.50 |

Both workloads recorded zero slider image decodes, navigation writes and estimated missed 60 Hz intervals in the applied scroll segment.

The 40.1 ms difference between the two resume medians warranted another comparison. Four more pairs ran the same Release x64 test assembly in separate processes with fresh browser profiles. Wallpaper ran first in pairs 1 and 4. Tidepool with wallpaper ran first in pairs 2 and 3. The private preview fixtures were hidden during the measurements. Local results are in `artifacts/theme-ready/palette/pair-{1,2,3,4}`.

Within each pair, subtract the wallpaper time from the time with Tidepool. The median difference was +4.95 ms for resume, +13.25 ms for apply, −2.65 ms for verification and 0 ms for scroll p95. Resume differences ranged from −24.3 to +23.9 ms. All eight runs had zero estimated missed intervals during applied scrolling. The small sample supports an additional apply cost. The resume cost varied considerably.

A pre-audit run (`run-20261216-035212-185e2484`) recorded a 79.19 ms task switch mean with Tidepool. Six additional pairs alternated the order of the wallpaper and Tidepool cases in fresh profiles. Local results are in `artifacts/theme-routing/pair-{1,2,3,4,5,7}`. An interrupted pair had no matching wallpaper result and was excluded. Both cases in those six pairs used the same pre-audit product. The fixture SHA-256 was `14ED5FB7711FFD81DBE2194FADC37EE1F4DA562410ECAA8A4621CCE446BCFE7F`.

Task switch means ranged from 47.50 to 84.20 ms with wallpaper and 49.04 to 67.59 ms with Tidepool added. The respective medians were 54.26 and 54.70 ms. The median within-pair difference was −0.72 ms for a switch, +3.89 ms for conversation replacement, +7.80 ms for apply and +2.85 ms for verification. The slowest Tidepool apply took 274.6 ms. All pairs retained zero slider image decodes, navigation writes and missed scroll intervals. These samples show variation and some additional palette cost. Concurrent tests and software rendering limit the comparison.

### Hidden manager sample

The private WinUI host visited the manager pages in light and dark modes at 420, 680 and 1160 DIPs. It observed and laid out 65 controls. It exercised 56, including all 37 declared buttons and links. Each language included 256 actions. The fixture hid the window for 300 seconds before forcing a test collection.

| Measurement | English | Simplified Chinese |
| --- | ---: | ---: |
| Fixture ready in ms | 669.7 | 717.2 |
| Page ready range in ms | 53.2 to 70.6 | 52.9 to 129.5 |
| Dispatch 32 slider changes in ms | 1.84 | 1.83 |
| Final value including debounce in ms | 372.1 | 302.1 |
| Hidden CPU time in ms | 156.25 | 62.5 |
| Mean CPU across 12 logical processors | 0.004% | 0.002% |
| Private bytes at start, end and after collection | 183,189,504 / 174,497,792 / 171,855,872 | 176,115,712 / 165,974,016 / 165,556,224 |
| Handles at start, end and after collection | 1,376 / 1,368 / 1,319 | 1,362 / 1,396 / 1,319 |

Each burst issued one tint write and no image writes. Neither fixture retained any of the 60 superseded previews after test collection. The slowest page was the first 420 DIP Install view in Simplified Chinese. Build, preview and headless work ran concurrently with portions of these trials. The private host uses a simulated renderer and omits the normal tray. These short samples cannot establish sustained memory use with a signed-in renderer.

### Matched preview workload

The full interaction run above takes 38 screenshots per language and opens many dialogs. Its private byte counts varied between runs. To compare the same work, separate scratch builds of the original and revised manager ran only the common preview scenario in a private English window. The product hashes matched the baseline and revised builds above. The normal runner and all its gates stayed intact.

For each scratch build, sample immediately after `CheckWallpaperAsync` in the private visual host. Call the existing `MeasureSuspensionAsync` with a 60-second idle period. Both methods were identical in the two revisions. Keep the desktop and window checks, use a fresh process and finish before navigating or capturing controls. Each trial suspends and recreates the wallpaper preview 60 times, hides the fixture and samples at 0, 30 and 60 seconds. The original ran first in pairs 1 and 3. Pair 2 ran the revised version first. Results in `artifacts/theme-ready/preview/pair-{1,2,3}` give these medians.

| English preview fixture | Original | Revised |
| --- | ---: | ---: |
| Fixture ready in ms | 591.6 | 660.2 |
| CPU time for 60 preview cycles in ms | 1,828.125 | 1,750.000 |
| Private bytes after 60 seconds hidden | 96,342,016 | 100,581,376 |
| Working set in bytes after 60 seconds hidden | 174,456,832 | 177,950,720 |
| Handles after 60 seconds hidden | 1,050 | 1,075 |
| Hidden CPU time in ms | 46.875 | 15.625 |
| Old preview sources alive after test collection | 0 of 60 | 0 of 60 |

The revised preview used 4.24 MB more private memory and took 68.6 ms longer to become ready. The 60 preview cycles used 78.1 ms less CPU time. Hidden CPU time ranged from 15.625 to 78.125 ms. Three trials give limited precision. These are process measurements with the manager UI and test services.

## Repeat and compare

Run `./scripts/Test.ps1` from the repository root. Repeat three times on an otherwise idle host and keep `wallpaper.json`, `manager-workload.json`, `report.json` and `report.md`. For comparable revisions keep the fixtures fixed, and use the same test suite and host configuration. Pass one explicit earlier run to `-BaselineDirectory` for the [regression gate](TESTING.md). The runner checks the browser version, normalized fixture SHA-256, viewport, element count and rendering scope. Never replace a failed baseline without investigating the cause. Review full distributions before treating small differences as a trend.

For a hidden-window sample use `./scripts/Test.ps1 -Mode Headed -IsolatedVisual -VisualIdleSeconds 300`. Read `isolated-*/layout.json` for each language. Page readiness includes waits for UI thread scheduling and the fixture's 50 ms readiness checks. Fixture startup omits normal app registration and shell tray services.

## Seven live states

All seven states remain **unmeasured in the real applications** for this change. Use an approved, isolated Windows test session. Keep the same build, synthetic conversation, monitor, scale, client size, image, theme and power mode. Start with a warmed conversation and save separate cold-launch data. Repeat each state at least three times. Do not use a normal user's account or open personal conversations.

1. Start official ChatGPT without the manager. Establish its own switching, scroll, task-load and idle costs.
2. Run the manager with wallpaper disabled. Repeat without a debugger connection.
3. Enable the debugger with no theme selected. Check loopback ownership. Repeat before applying a theme.
4. Apply the same image. Repeat rapid top and bottom scrolling, history, sidebar, conversation, settings and ChatGPT/Codex switches. Record apply and tint latency.
5. Pause the wallpaper. Repeat with the debugger connection unchanged.
6. Restore the official appearance. Record remaining debugger state, check the absence of injected paint and repeat. Measure full exit and recovery separately.
7. Reapply the theme, close the manager window to the tray and repeat. Sample at least 30 minutes of idle, then reopen and verify preview and controls.

In each state record frame intervals, longest stall, renderer and manager CPU, private bytes, working set, handles, GPU load, video memory, layer count and long tasks when available. An approved Windows performance trace in an isolated environment can distinguish renderer, main process and compositor work. Report unavailable counters explicitly. The background probe samples only bound processes. Its UI Automation timing includes provider latency. Never use that value as a frame measurement. Check the [coverage limits](COVERAGE.md) before reporting a pass.
