# Architecture

## Architecture

```
Claude Code ──stdio/MCP──► TeklaMcp.Server.exe (.NET 10)
                                │ named pipe (same Windows user only, single connection, client pid verified)
                                ▼  one JSON per line
                          TeklaMcp.Bridge.exe (.NET Framework 4.8, x64) ──Tekla Open API──► TeklaStructures.exe
                                                                       └─ Tekla DWG engine (DrawingExport.Dwg.Update + Teigha)
```

- `src/TeklaMcp.Core` (netstandard2.0): protocol, DTOs, filters, output planning/path safety, grid resolver,
  macro approval list and scanner. Independent of Tekla; most of the tests are here.
- `src/TeklaMcp.Bridge` (net48): the only process that uses the Tekla API. Tekla dlls are loaded at runtime **from the
  installed Tekla**, not from NuGet (`TeklaAssemblyResolver`): the Tekla 2026.0.4 NuGet package depends on
  `Trimble.Remoting 4.0.20`, which is not on nuget.org, and the installed dlls always match the running Tekla version.
- `src/TeklaMcp.Server` (net10): the official C# MCP SDK (`ModelContextProtocol` 2.4), tools, bridge management.

Why two processes? The Tekla Open API requires .NET Framework 4.8 in external applications; the MCP SDK works best on
modern .NET. Thanks to the separate process, if Tekla hangs the server keeps responding and the bridge can be restarted
(without touching Tekla). The protocol goes over a named pipe instead of stdout because Tekla's DWG engine (Teigha)
prints progress directly to stdout.

Timeouts are "inactivity" based: every progress message resets the counter (PDF 5 min; DWG 60 min, with the Tekla engine's
own progress also forwarded). If exceeded, cancellation is requested from the bridge; the bridge stops between drawings
and returns the finished ones (`stopped=true`). If no answer comes, the bridge is killed (after 3 min in general, 30 min
for DWG). Killing the bridge does not stop Tekla: a drawing the DWG engine or PDF printer opened in the background may stay
open (`tekla_status` → `open_drawing`, with `open_drawing_origin: left_by_interrupted_export` because the bridge records
the drawing before each one is opened). The bridge is attached to a Windows job object; when the server closes, the bridge
closes too. Only one operation runs at a time; a second call gets `BUSY`.

With `all_batches=true` the server (`OutputRunner`) calls the bridge batch after batch until `next_offset` is null and
merges the results; it stops at the first batch that stops or fails and keeps what earlier batches wrote. `result_detail`
then shortens long file lists to counts per kind and sample paths.

## DWG export: investigation

1. The Tekla Open API has **no** DWG export method (scanned with reflection).
2. A macro via `Operation.RunMacro` was tried: the macro runs in a **separate AppDomain** in the Tekla process; the "Export
   drawings" dialog exports the drawings **selected** in Document Manager, and the selection cannot be set from outside
   (`DocumentManagerController.SetSelectedDrawings` throws a WPF threading error when called remotely).
3. The engine behind the dialog: `DrawingExport.Dwg.Update.FileIO.DwgFileUpdater.ExportDwgToFile(drawing, …)` (Tekla bin,
   .NET 4.8, public static). The bridge calls this engine **directly**, drawing by drawing; layer rules are read from the
   `*.dwgsetting` file (`settings`, default `standard`).
4. The engine opens each drawing in the background and closes it without saving. That is why it does not work while a
   drawing is open in Tekla (`DRAWING_OPEN`); it checks again before each drawing and stops if it sees an open drawing.
   The tool never closes a drawing itself. Exceptions the engine swallows on its worker thread (`DrawingExport.*`) are
   counted per drawing and reported as warnings (best effort).
5. **Empty DWG problem (v1.0.0):** the engine gets the lines from Tekla via gRPC (presentation model; this arrives intact),
   then converts each part into a block with `DwgDatabaseUpdater.CheckObject`. While the `RunningInConsole` flag is false,
   this step uses the WPF `Application.Current.Dispatcher`; in a process outside Tekla this is null, so **every part**
   fails with a silently swallowed `NullReferenceException`. Fix: `DwgDatabaseUpdater.RunningInConsole = true` (a public
   field Tekla provides for console use) **and** at least one `IncludeInExport=true` layer rule (without a rule the engine
   skips everything). In the lab, the content of an assembly drawing went from 0 → ~13,000 entities (10,000 lines, 665
   texts, hatches, block references).
6. **Assert box:** in its `catch` blocks the engine calls `Trace.Assert(false, message)`; in a process outside Tekla this
   opens a modal box on screen and locks the job. On startup the bridge replaces all trace listeners with its own
   listener (`TeklaTrace`): no box opens, the message is written to the log and reported as a warning in the result.
7. **Presentation server port:** the engine gets the lines from Tekla's gRPC "drawing presentation" server; it reads the
   port from the value
   `HKCU\Software\Trimble\Tekla Structures\<version>\Drawings\PresentationPlugin\<SESSIONNAME|Default>\GrpcServerPort`.
   Tekla writes it under its own SESSIONNAME (e.g. `Console`), while the bridge often runs without one and reads
   `Default` (no value there → empty DWG). The bridge first tries the connection; then the ports Tekla published under
   other session names, by switching only its own process's SESSIONNAME (no registry write); as a last resort it sends a
   `Ping` to the ports the running Tekla listens on, writes the one that answers for this job (journalled, so a killed
   bridge's value is undone by the next one) and restores the old value when the job finishes.
8. **Empty output check:** because the engine swallows per-object errors, "file written" does not mean the content was
   written. The bridge reads each DWG back with Tekla's Teigha host and counts the entities outside viewports. If the
   count is not greater than the layer template's own count, the drawing is marked `failed` and the file is not moved to
   the target folder.
9. **PDF (1.0.3):** `DrawingHandler.PrintDrawing(drawing, DPMPrinterAttributes, file)` opens the drawing in the background,
   runs `bin\applications\Tekla\Model\DPMPrinter\DPMPrinterCommand.exe … printActive:true` and closes the drawing without
   saving. That program reads the drawing from the same presentation server; when it cannot reach it, it exits without a
   file and without an error (its log, `%LOCALAPPDATA%\Trimble\Tekla Structures\<version>\Logs\DPMPrinter-<pid>.log`,
   just says "started / ended"). It inherits the bridge's environment, so the step-7 port lookup runs before PDF jobs too.
   Each PDF is checked for drawing operators like the DWG check.

## Technologies

- C# — .NET 10 (server), .NET Framework 4.8 x64 (bridge), netstandard2.0 (core)
- MCP C# SDK (`ModelContextProtocol` 2.4), System.Text.Json
- Tekla Open API 2026 (from the installed Tekla), Tekla DrawingExport + ODA Teigha (DWG)
- xUnit, coverlet

## Project structure

```
src/TeklaMcp.Core           protocol, DTOs, filters, output/path safety, PDF content check, grid, macro approval,
                            engine state (port plan, journal, open-drawing record, trace collector)
src/TeklaMcp.Bridge         Tekla API services (Services/), DWG engine wrapper, presentation port, Win32 helpers
src/TeklaMcp.Server         MCP tools (Tools/, incl. OutputRunner for all_batches), bridge client (Bridge/),
                            --register-claude, --selftest
tests/TeklaMcp.Tests        unit + integration tests
tests/TeklaMcp.FakeBridge   process that stands in for the bridge in tests
tests/TeklaMcp.SmokeTest    smoke test against real Tekla
scripts/publish.ps1         publish to dist\
.github/workflows/release.yml  on v* tags: tests + server zip on Releases (the bridge is not built in CI)
YAPILACAKLAR.md             where we left off and next steps
```

[← Back to README](../README.md)
