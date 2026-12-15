# Wallpaper and manager performance

## Scope

Results below are local synthetic measurements from 2026-12-14. They cannot establish the latency of a real signed-in ChatGPT or Codex session. Windows 10.0.19044 x64, 12 logical processors, .NET SDK 10.0.405, Release x64, Edge 159.0.4402.55, software rendering, 1254 × 707 CSS pixels. No GPU, VRAM, actual display FPS or Electron child process measurements were taken.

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
