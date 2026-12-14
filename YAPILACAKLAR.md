# Where we left off and next steps

Last updated: 07.12.2026

## Where we left off

**Problem:** In v1.0.0, `export_drawings_dwg` writes a DWG file but it is empty. The AutoCAD command-line (accoreconsole)
dump showed only 2 VIEWPORTs and empty block definitions (36,550 blocks in the GA, 1,448 in the assembly, all only `ENDBLK`);
there were no lines, text or extents.

**Cause (found by inspecting the IL of the Tekla dlls and with first-chance exception tracing):**

1. The engine (`DwgFileUpdater.ExportDwgToFile` → `DwgDatabaseUpdater.RefreshDwgDatabaseFromTSDatabase`) gets the drawing
   lines from Tekla via gRPC (`DrawingPresentationModelInterface.Connection`, port from the registry). This part is sound:
   for one assembly drawing, 12 views and 712 parts came through.
2. Each part is converted into a block with `DwgDatabaseUpdater.CheckObject`. While `RunningInConsole == false`, this method
   calls `Application.Current.Dispatcher.Invoke(...)`; since there is no WPF `Application` in the bridge, it is null →
   `NullReferenceException`. The calling loop **silently swallows** the exception (`catch { }`) and the block stays empty.
   Measured: 1,459 times in one assembly drawing.
3. `RunningInConsole = true` alone is not enough: the part setting comes from the layer rules
   (`Updater.GetSettings`); if there is no rule, or `IncludeInExport=false`, the part is skipped. Tekla's `standard.dwgsetting`
   file has a single "include everything" rule.

**Lab verification (with a separate test exe, in real Tekla):** `RunningInConsole = true` + the `standard.dwgsetting`
rule + `SnapshotToModelSpace = true` → the same assembly drawing became 747 KB / ~13,000 entities instead of 204 KB / 0 entities
(10,002 LINE, 665 TEXT, 67 HATCH, 82 CIRCLE, 44 ARC, 664 WIPEOUT, 1,459 INSERT in model space; extents 0,0 – 1189,841).

**Done in the repository:**

- Core (round 1):
  - `DwgExportSettings.ExportAllLayerRulesXml`: identical to the Tekla standard rule; used if the settings file has no rule
    (`UsesBuiltInLayerRules = true`). `Defaults()` now has `SnapshotToModelSpace = true` (same as Tekla standard).
  - Tests: settings tests updated/added; two flaky tests fixed (the bridge connection was hitting the 1 s limit;
    test classes that change environment variables no longer run in parallel). 283/283, passed in 4 consecutive runs.
- Bridge (round 2, same day):
  - `DwgDatabaseUpdater.RunningInConsole = true` in the `DwgEngine` static constructor.
  - If the rules in the settings file are empty or cannot be read, the built-in "include everything" rule is used and a warning is given.
  - New `Services/DwgContent.cs`: the written DWG is read back with Tekla's Teigha host and the entities outside viewports are counted.
  - `DwgExportService`: if the count is not greater than the layer template's own count, the drawing becomes `failed` and the file
    is not moved to the target (it stays in the temporary folder). A newly written file that cannot be read also becomes `failed`.
    If the check cannot run at all (if Tekla's internals have changed), the files are saved and the result states how many files
    were not checked.
  - Independent review (`ecc:csharp-reviewer`): no critical findings. The findings on lock risk, emptiness hidden by the template
    and unreadable files were fixed.
  - 283/283 tests pass.

- Bridge (round 3, same night) — **cause of the hang:** the Tekla engine calls `Trace.Assert(false, message)` inside `catch`;
  in the bridge the default listener showed this as a modal "Assertion Failed" box on screen and locked the bridge (Tekla
  was also waiting at "Creating marks..."). New `TeklaTrace`: removes all listeners at bridge startup, writes messages to the
  log and opens no box; if the engine reports an error for a drawing, it becomes a warning in the result (or is appended to the
  error message). Tested with `Trace.Assert(false, …)` on .NET 4.8: no box opened, the message reached the log and the result.
  283/283 tests.

- Bridge (round 4, 04.12 morning) — **gRPC port:** the engine gets the lines from Tekla's presentation server; it reads the
  port from the registry, and Tekla does not write this value in every session. New `PresentationPort`: if the connection
  fails, it pings only the ports the running Tekla is listening on, writes the one that answers for the job, and restores the
  old value when the job finishes (user approval: "Evet, yazsın" — "Yes, let it write"). Also, a DWG that could not be
  checked no longer counts as successful (Codex suggestion).
- **Real Tekla verification (04.12):** B.x → 747 KB, 12,975 entities (AutoCAD dump: 9,994 LINE, 665 TEXT, 67 HATCH,
  1,459 INSERT, A0 extents), visually a complete assembly drawing. GA → 22 MB, 464,267 entities, ~3 min; sheet 23,780 × 841.
  In both jobs the port was found (65505) and restored at the end of the job.

**Not done yet:**

- No UI comparison was done on [model] (B.x, GA). But since with the same setting the UI output on LOD350 also came out without
  a title block and at the same sheet position, the missing title block / sheet offset is most likely Tekla's own behaviour
  with this setting.
- **Version 1.0.1 published (04.12 13:26):** `releases\1.0.1` (server + bridge), `--selftest` passed, the Claude Code
  registration was pointed to this folder (`--register-claude`, with a backup of `.claude.json`). The next Claude Code session
  uses 1.0.1. Reason: `dist` was always locked because Claude Code restarts the server from `dist` on every launch. The old
  `dist` is no longer used (deleting it is the user's decision).
- **Pilot (04.12, with the registered MCP tools, [model]):** 10 assembly + 10 single → 16 written, 4 failed (B.x, P.x, P.x,
  P.x — Tekla refused to open them, saying they "must be updated first"; numbering not up to date, the tool does not update).
  Entities: assembly 4,749–12,976, single 96–213; all 16 visually complete drawings. No open drawing / temporary folder
  leftovers remained, the port was found and restored in every job. B.x and B.x have a small object outside the sheet
  (extents exceed the sheet) — whether it comes from the Tekla drawing itself has not been verified.
- **[model] saved (04.12 13:27, user approval: "[model]' ı kaydet sürüm uyarısı almayalım daha" — "save [model] so we stop getting
  the version warning"):** the model is now in the 2026 version. A full backup was taken beforehand: `YEDEK_<model>_<tarih>`
  in the project folder (5,293 files, identical). Tekla also left a `.db1.bak`. It should be verified that the version warning
  no longer appears on the next open.
- The full package (1,020 drawings) has not been done: the target folder and name template come from the user; since numbering
  is not up to date, some assembly / single drawings will fail (4 of 20 in the pilot).

## Next steps

1. ~~Export a GA and an assembly drawing with the compiled server + bridge~~ — **done (04.12)**, both populated. To try again
   (Tekla + model open, no open drawing; from Bash — PowerShell 5.1 drops JSON quotes, paths with forward slashes):

   ```bash
   R="<repo folder, with forward slashes>"
   export TEKLA_MCP_BRIDGE="$R/src/TeklaMcp.Bridge/bin/Release/net48/TeklaMcp.Bridge.exe"
   OUT="$R/test-output/DWG-fix"
   "$R/tests/TeklaMcp.SmokeTest/bin/Release/net10.0/TeklaMcp.SmokeTest.exe" \
     "$R/src/TeklaMcp.Server/bin/Release/net10.0/TeklaMcp.Server.exe" \
     "export_drawings_dwg={\"output_dir\":\"$OUT\",\"kinds\":[\"ga\"],\"group_by_kind\":true,\"name_template\":\"{mark}\",\"limit\":1}"
   ```

   Expected: a file in `written`. The bridge log (`%LOCALAPPDATA%\TeklaMcp\logs`) should contain an "N drawn entities" line.
2. ~~Comparison with the Tekla UI~~ — **done (04.12, blind test):** Trimble "Engineering LOD350 Sample Project"
   (Tekla Warehouse, TS 2025 model), 4 GA drawings; the AutoCAD dumps of the MCP and "Export drawings" (`standard`) outputs
   (entity counts, extents, layers, all text) were identical 4/4; file size identical byte for byte 3/4 (a 32-byte difference
   in 17, same content). The 2 DWGs in the package are not Tekla drawing outputs but reference underlays for the model (site /
   foundation layout, crane) — they were not suitable for comparison.
3. ~~Publish the server~~ — **done:** 1.0.1 is in `releases\1.0.1`, registration switched. In a new Claude Code session, verify
   with `tekla_status` that 1.0.1 is running.
4. Also visually check the `print_drawings_pdf` output (to confirm there is no similar silent failure).
5. ~~Full package DWG export~~ — **started on 07.12 and stopped at the user's request** (the DWGs were no longer needed).
   With 1.0.1 into `test-output\<pilot folder>` (pilot layout): 1 GA + 126 assembly + 7 single had been written; in the first batch
   of 100, 8 drawings failed (numbering). The interruption left a drawing open in Tekla in the background → closed without
   saving; the tool's `Default\GrpcServerPort` value could not be restored → reset to -1 by hand; one staging folder remains
   (not deleted). Lesson: when stopping a background job, stop the Python / server process too, not only the shell, then
   check `tekla_status` → `open_drawing`.
6. ~~Bump the version to 1.0.1~~ — done.
7. Optional: during a DWG job, count exceptions originating from `DrawingExport.*` with `AppDomain.FirstChanceException` and
   report them as a warning in the result (to make other errors swallowed by the engine visible).
8. ~~Port finding~~ — **done and verified in 1.0.2 (07.12):** Tekla writes the port under its own SESSIONNAME
   (`PresentationPlugin\Console`), the bridge read `…\Default`. `PresentationPort` now tries the ports published under every
   sub-key first (switching only this process's SESSIONNAME, no registry write); the registry write is the last resort and is
   journalled (`%LOCALAPPDATA%\TeklaMcp\presentation-port.json`) so the next bridge undoes it if this one is killed. Real
   Tekla: B.x exported via "Console" (61160), 12 983 entities, nothing written to the registry.

## 1.0.2 (07.12) — done in this round

- Open drawing left by an interrupted export: the engine's background drawing is recorded
  (`%LOCALAPPDATA%\TeklaMcp\engine-open-drawing.json`); `tekla_status` (`open_drawing_origin`, `open_drawing_note`, a warning)
  and `DRAWING_OPEN` say so. The tool still never closes a drawing.
- PDF content check (`PdfContent`, like the DWG check): a PDF with nothing drawn is failed; unreadable content streams →
  kept with a warning.
- `all_batches=true` (the server runs every batch and merges) and `result_detail` (auto / full / summary) for PDF and DWG.
- Exceptions swallowed inside Tekla's DWG engine (`DrawingExport.*`, worker thread) are counted and reported per drawing.
- `TraceCollector` moved to Core; 326 tests (Core engine logic, PDF analyser, OutputRunner, status warning).
- Independent review (`ecc:csharp-reviewer`): 2 HIGH + MEDIUM findings fixed (record kept after a failed export, PDF
  "unchecked" when a stream cannot be read, SESSIONNAME restored on exceptions, journal kept until restore succeeds,
  cancel keeps merged results, non-advancing offset guard, per-process temp names).
- Old `dist` deleted; Claude Code registered to `releases\1.0.2`.

## 1.0.3 (07.12) — PDF fixed

- **Cause of "no PDF":** `PrintDrawing` opens the drawing in the background and runs Tekla's
  `DPMPrinterCommand.exe … printActive:true` (found via IL). That program reads the drawing from the drawing presentation
  server (`DpmData.LoadDpmFromActiveDrawing` → `DrawingPresentationModelInterface.Connection`) and, when it cannot reach it,
  returns silently: its log only says "started / ended" after 6 s. It inherits the bridge's environment, so it read
  `PresentationPlugin\Default` like the DWG engine did before 1.0.2. Fix: the port lookup (`PresentationPort.EnsureForJob`)
  now runs before PDF jobs too.
- PDF printing now refuses to start with a drawing open (`DRAWING_OPEN`) and stops if one is opened during the job (before,
  Tekla would have switched away from it); the background drawing is recorded like the DWG engine's; the numbering hint is
  added; a missing file is reported after 30 s instead of 120 s, with the printer log location.
- **Real Tekla (a real project model, not in the repository):** 1 GA, 4 assembly and 1 single drawing printed with drawing
  content (also from the 1.0.3 release build); one single drawing failed (numbering, as with DWG). The port was found via
  'Console' with no registry write; no drawing left open. A very long GA sheet comes out small with `paper_size=auto`.

## 1.0.4 (14.12) — security update

- `System.Text.Json` 10.0.0 → 10.0.16 (CVE-2026-128145, CVE-2026-136570). NuGet audit (NU1903) plus
  `TreatWarningsAsErrors` had also broken restores from a clean clone.
- The bridge ships the new package; the server uses the .NET runtime's copy, so the runtime must be 10.0.16 or later.

## Open

- A missing GrpcServerPort value is restored as -1 (Tekla's client reads it as "not set") instead of being deleted.
- Swallowed-exception counting is best-effort (worker thread only; source taken from `TargetSite`).
