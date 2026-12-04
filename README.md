# Tekla MCP

> 🇹🇷 **Türkçe sürüm:** Bu projenin Türkçe belgeli hâli [Releases → Türkçe sürüm](https://github.com/VMG-Emjan/cad-tekla-mcp/releases/tag/turkce) altında. *(A Turkish-language edition is available under Releases.)*

An **MCP server** for Tekla Structures 2026. Claude Code (or another MCP client) reads the drawing list from the open
Tekla session, prints PDFs, exports to DWG, queries model views and the parts in a grid line (aks) range, and runs
macros the user has approved. No screen clicking (computer use) is needed.

**Read-only** by design: no tool saves the model, modifies model objects or deletes files; output is written only to
the given folder.

> **Status:** In v1.0.0, `export_drawings_dwg` produced **empty DWGs** (layers and viewports present, no drawing content).
> The causes were found and fixed (see *DWG export: investigation* 5–8 below). Every file is now checked for content
> before it is saved; a file that comes out empty is not written to the target. **Verified in real Tekla:** an assembly
> drawing (~13,000 entities) and a GA (~464,000 entities) were exported as populated DWGs. **Blind comparison with the
> Tekla UI:** 4 GA drawings from Trimble's "Engineering LOD350 Sample Project" model were exported both with the MCP and
> with Tekla's "Export drawings" dialog (same `standard` setting); the AutoCAD dumps (entity counts, extents, layers, all
> text) were identical in all four, and in three of them the file size was also identical byte for byte. A batch job
> has not been tried yet: [YAPILACAKLAR.md](YAPILACAKLAR.md).

## What it does

| Tool | What it does | Effect on Tekla |
|---|---|---|
| `tekla_status` | Whether Tekla is running, open model, version, open drawing, macro/plot folders, whether it is busy | None (read) |
| `list_drawings` | Drawing list: id, kind (ga/assembly/single/cast_unit/multi), mark, name, titles, sheet size, dates, up-to-date status, plot file name. Filter + paging | None (read) |
| `print_drawings_pdf` | Prints the selected drawings to PDF (`DrawingHandler.PrintDrawing`) | Tekla may record the drawing's "output date" |
| `export_drawings_dwg` | Exports the selected drawings to 2D DWG (Tekla's own DWG engine) | Opens the drawing in the background and closes it **without saving** |
| `list_views` | Model views: depth (up/down), work area | None (read) |
| `get_view_properties` | All properties of a view (coordinate systems, filter, visibility) | None (read) |
| `query_parts` | Parts in a box or grid range (`"G/2-6"`): profile, name, material, class, phase, position, length, extents | None (read) |
| `run_macro` | Runs a macro the user has **approved** (SHA-256) | Whatever the macro does |

Common parameters of the output tools: `output_dir` (absolute path), drawing selection (`drawing_ids` | `use_tekla_selection` |
filter | `all_drawings=true` — exactly one), `name_template` (`{plot_file_name}` `{mark}` `{name}` `{title1..3}` `{kind}` `{id}`),
`group_by_kind` (package folders: `1-General Arrangement Drawings`, `2-Assembly Drawings`, `3-Single Drawings`, …),
`kind_folders`, `overwrite`, `skip_existing`, `dry_run`, `offset`/`limit` (continue with `next_offset` from the result).

## Safety rules and how they are enforced

| Rule | Enforcement |
|---|---|
| The model is not saved | There is no `Save`/`CommitChanges` call in the bridge. The DWG engine closes the drawing with `CloseActiveDrawing()` = `CloseActiveDrawing(false)` (verified via IL), i.e. it does not save. |
| Model objects are not modified | No `Modify/Insert/Delete`, numbering or drawing update. Drawings that Tekla cannot open (e.g. numbering not up to date) are reported as "failed"; no update is done. |
| No deletion | No user file is deleted. Only the tool's own **empty** temporary folder (`output_dir\.tekla-mcp-staging-*`) is removed when the job finishes; if it is not empty a warning is given and it is left untouched. |
| Writes only to `output_dir` | An absolute local path is required; drive roots, `C:\TeklaStructures`, `Program Files`, `Windows`, `ProgramData\Trimble` are rejected; 8.3 short names, `:` (ADS), UNC (unless on the allow list) are rejected; junctions/symlinks and the real (physical) path are checked with `GetFinalPathNameByHandle`; file names are sanitized; every target path is verified to be inside `output_dir`. Optional allowed roots: `TEKLA_MCP_OUTPUT_ROOTS`. |
| Overwrite only with `overwrite=true` | If a target already exists, the call returns the conflict list **without writing anything** (`OUTPUT_CONFLICT`). `skip_existing=true` skips existing ones (to resume). Tekla first writes to an empty temporary folder, then the file is moved to the target; Tekla never sees an existing file. |
| Macros | `run_macro` only runs a macro whose SHA-256 is on the user's approval list; only the user can add an approval. The verified bytes are written to a private copy, kept locked against writing/deletion until Tekla finishes, and run via an absolute path. The static scanner is informational only. |

Known side effects (Tekla's own behaviour, nothing is written to file):
- Printing a PDF and the DWG engine opening and closing a drawing can mark the drawing as "modified" in Tekla. If Tekla
  asks "save changes?" when closing, answering **No** does not change the model file. On an older-version model, **Yes**
  upgrades the model to 2026 (irreversible).
- Server logs are written under `%LOCALAPPDATA%\TeklaMcp\logs` (`TEKLA_MCP_LOG_DIR=off` disables them). The executed copy
  of an approved macro is under `%LOCALAPPDATA%\TeklaMcp\macro-run\<sha256>\`.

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
for DWG). Killing the bridge does not stop Tekla: a drawing the DWG engine opened in the background may stay open
(`tekla_status` → `open_drawing`). The bridge is attached to a Windows job object; when the server closes, the bridge closes
too. Only one operation runs at a time; a second call gets `BUSY`.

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
   The tool never closes a drawing itself.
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
   Tekla does not always write this value (no value while the server is running → empty DWG). The bridge first tries the
   connection; if that fails it sends a `Ping` only to the ports the running Tekla process is listening on, writes the
   one that answers for this job, and restores the old value when the job finishes (if Tekla changed it in the
   meantime, it is left alone).
8. **Empty output check:** because the engine swallows per-object errors, "file written" does not mean the content was
   written. The bridge reads each DWG back with Tekla's Teigha host and counts the entities outside viewports. If the
   count is not greater than the layer template's own count, the drawing is marked `failed` and the file is not moved to
   the target folder.

## Technologies

- C# — .NET 10 (server), .NET Framework 4.8 x64 (bridge), netstandard2.0 (core)
- MCP C# SDK (`ModelContextProtocol` 2.4), System.Text.Json
- Tekla Open API 2026 (from the installed Tekla), Tekla DrawingExport + ODA Teigha (DWG)
- xUnit, coverlet

## Installation

Required: Windows, Tekla Structures 2026 (`C:\TeklaStructures\2026.0`), .NET 10 SDK, .NET Framework 4.8 Developer Pack.

```powershell
cd <repo folder>
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1
```

This produces `dist\TeklaMcp.Server.exe` and `dist\bridge\TeklaMcp.Bridge.exe`. While Claude Code is open the server
files may be locked; close Claude Code sessions before publishing.

**Updating (while Claude Code is open):** Claude Code restarts the server from the registered path on every launch, so
closing and reopening does not release the lock. Publish the new version to a versioned folder and point the
registration there; the next session uses the new version and the old folder is released:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1 -Output "<repo folder>\releases\1.0.1"
& "<repo folder>\releases\1.0.1\TeklaMcp.Server.exe" --selftest
& "<repo folder>\releases\1.0.1\TeklaMcp.Server.exe" --register-claude
```

Registering with Claude Code (user scope, name `tekla`):

```powershell
& "<repo folder>\dist\TeklaMcp.Server.exe" --register-claude
```

This adds the `mcpServers.tekla` entry in `%USERPROFILE%\.claude.json` (a `.claude.json.bak-tekla-mcp` backup is taken
first). If the `claude` CLI is available, the equivalent is: `claude mcp add --scope user tekla -- "<dist>\TeklaMcp.Server.exe"`.
To remove it, use `--unregister-claude`. In a new Claude Code session the tools appear as `mcp__tekla__*`.

Diagnostics (without an MCP client; starts the bridge, ping + read-only status):

```powershell
& "<repo folder>\dist\TeklaMcp.Server.exe" --selftest
```

If a Claude Code agent is going to use these tools, add `mcp__tekla__tekla_status, mcp__tekla__list_drawings,
mcp__tekla__print_drawings_pdf, mcp__tekla__export_drawings_dwg, mcp__tekla__list_views, mcp__tekla__get_view_properties,
mcp__tekla__query_parts, mcp__tekla__run_macro` to its `tools:` line.

## Usage examples

DWG in package layout (dry run first, then in batches of 20):

```
export_drawings_dwg  output_dir="C:\...\DWG"  all_drawings=true  group_by_kind=true  name_template="{mark}"  dry_run=true
export_drawings_dwg  output_dir="C:\...\DWG"  all_drawings=true  group_by_kind=true  name_template="{mark}"  limit=20  offset=0
… with offset=next_offset until next_offset is empty; if interrupted, resume with skip_existing=true
```

What steel is in a grid range:

```
query_parts  grid="G/2-6"  line_depth_mm=1500  include_geometry=false
```

Macro approval: for an unapproved macro, `run_macro` returns `MACRO_NOT_APPROVED`; the details include an `add_line`. The
user adds this line themselves to the `%LOCALAPPDATA%\TeklaMcp\macro-allowlist.txt` file (or `TEKLA_MCP_MACRO_ALLOWLIST`).
If the macro changes, its hash changes and it needs approval again.

## Environment variables

| Variable | Meaning |
|---|---|
| `TEKLA_MCP_BRIDGE` | Bridge exe path (default `dist\bridge\TeklaMcp.Bridge.exe`) |
| `TEKLA_BIN` | Tekla bin folder (default: the running Tekla's folder, otherwise `C:\TeklaStructures\2026.0\bin`) |
| `TEKLA_MCP_OUTPUT_ROOTS` | `;`-separated allowed output roots. If set, `output_dir` must be inside one of them; UNC only if listed here |
| `TEKLA_MCP_MACRO_ALLOWLIST` | Macro approval list file |
| `TEKLA_MCP_PLOT_NAME_CODEPAGE` | Encoding repair for plot file names (default 1250, `0` disables). Tekla returns Polish names garbled: `Zespó³` → `Zespół`. Applied only if marker characters such as `³ ¹ ¥ £ ¿ ¯ œ Ÿ Œ` are present (`Español` is unchanged) |
| `TEKLA_MCP_LOG_DIR` | Log folder, `off` disables |

## Error codes

`TEKLA_NOT_RUNNING`, `TEKLA_NOT_CONNECTED`, `TEKLA_BUSY` (Tekla not responding/dialog open), `BUSY` (another operation in progress),
`DRAWING_OPEN`, `INVALID_ARGUMENT`, `NOT_FOUND`, `OUTPUT_CONFLICT`, `MACRO_NOT_APPROVED`, `TIMEOUT`, `CANCELLED`,
`BRIDGE_FAILED`, `TEKLA_API_FAILED`, `PROTOCOL_ERROR`, `INTERNAL`. Error result: `{"error":{"code","message","details","hint"}}`.

## Tests

```powershell
dotnet test TeklaMcp.slnx -c Release
```

283 tests: core logic (filter, wildcard, path safety, naming, planning, grid resolution, encoding repair, DWG settings,
macro approval/scanner, protocol + cancellation), server (bridge client: timeout, cancellation, BUSY, restart; a fake
bridge process over a real named pipe; end-to-end tool calls with the official MCP client). Line coverage: Core 88.9%,
Server 79.3%. The bridge services that touch the Tekla API were tested in real Tekla, not with unit tests.

Real Tekla smoke test (Tekla open, with a model open; read-only):

```bash
tests/TeklaMcp.SmokeTest/bin/Release/net10.0/TeklaMcp.SmokeTest.exe "<dist>/TeklaMcp.Server.exe" 'query_parts={"grid":"1-2/A-B","limit":3}'
```

Tried on a real steel detailing model (Tekla 2026 SP6, ~1000 drawings): `tekla_status`; `list_drawings` (GA, assembly,
single; plot name repair); `list_views`; `query_parts` (137 parts in a grid range); `run_macro` rejected an unapproved macro;
a concurrent call got `BUSY`; a DWG dry run of ~1000 drawings was planned into package folders; a GA and an assembly drawing
were written as DWG files (`AC1024`) — but the content came out empty (see *Status* above).

## Independent review

The code was independently reviewed in two rounds: Codex CLI (read-only) ×2 and Claude `ecc:csharp-reviewer`, `ecc:security-reviewer`,
`ecc:code-reviewer`. Main issues found and their fixes: blacklist-based macro scanning → SHA-256 approval list;
timeouts killing the bridge during batch jobs → inactivity timeout + cooperative cancellation; writing outside the folder via
junction/symlink → physical path check (before creating and before moving); being able to close the user's drawing on a DWG
error → the tool does not close drawings, it stops; stale cache → output jobs refresh on every call; lost cancellation of a
queued request; reusing the connection after a partial send; wrong `next_offset` after `stopped`; regex backtracking on
wildcards; XML with DTD; plot name encoding. Remaining accepted risks: a malicious local process running with the same
user's rights changing folders during a job (TOCTOU) cannot be fully prevented; `run_macro` cannot check what an approved
macro does (approval is the user's responsibility).

## Known limitations

- **If numbering is not up to date**, Tekla refuses to open assembly/single drawings; DWG export of these drawings is "failed".
  Numbering modifies the model; the decision is the user's, the tool does not do it.
- Reading the full drawing list takes ~20-30 s (the Tekla API makes one remote call per drawing). The list is cached for
  2 min; the output tools refresh it on every call.
- Tekla's plot file names come from the environment template (e.g. `Zespół B1-`); use `name_template` for package naming.
- `query_parts` returns at most 20,000 parts per region; if the grid is rotated, the search box grows (a warning is given).
- If two Tekla instances are open at the same time, the tools do not work (the Open API cannot choose which one to connect to).
- In one Tekla session the DWG engine got stuck at the "Creating marks..." stage; closing Tekla without saving and reopening it fixed it.

## Troubleshooting

- Run `--selftest`; if the bridge does not start, check the log: `%LOCALAPPDATA%\TeklaMcp\logs\tekla-mcp-YYYYMMDD.log`.
- To try the bridge by hand: `dist\bridge\TeklaMcp.Bridge.exe --stdio` and write `{"id":1,"method":"status"}` to stdin
  (for testing only; in real use a pipe is used because the DWG engine writes to stdout).
- Save `.ps1` files as UTF-8 **with BOM**, because they may contain Turkish paths.

## Project structure

```
src/TeklaMcp.Core           protocol, DTOs, filters, output/path safety, grid, macro approval
src/TeklaMcp.Bridge         Tekla API services (Services/), DWG engine wrapper, Win32 helpers
src/TeklaMcp.Server         MCP tools (Tools/), bridge client (Bridge/), --register-claude, --selftest
tests/TeklaMcp.Tests        unit + integration tests
tests/TeklaMcp.FakeBridge   process that stands in for the bridge in tests
tests/TeklaMcp.SmokeTest    smoke test against real Tekla
scripts/publish.ps1         publish to dist\
YAPILACAKLAR.md             where we left off and next steps
```

## Data

The repository **contains no real project data**: the tests use synthetic drawing records, a fake bridge process and
temporary folders. Tekla dlls are not in the repository (they are loaded from the installed Tekla); `dist/`, `test-output/`,
DWG/PDF outputs and logs are kept out with `.gitignore`.
