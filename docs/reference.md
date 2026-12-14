# Reference

## What it does

| Tool | What it does | Effect on Tekla |
|---|---|---|
| `tekla_status` | Whether Tekla is running, open model, version, open drawing with `open_drawing_origin` (`unknown`, `left_by_interrupted_export`, `export_running`) and `open_drawing_note`, macro/plot folders, whether it is busy | None (read) |
| `list_drawings` | Drawing list: id, kind (ga/assembly/single/cast_unit/multi), mark, name, titles, sheet size, dates, up-to-date status, plot file name. Filter + paging | None (read) |
| `print_drawings_pdf` | Prints the selected drawings to PDF (`DrawingHandler.PrintDrawing`, Tekla's DPMPrinter); each PDF is checked for drawn content | Opens the drawing in the background and closes it **without saving**; Tekla may record the drawing's "output date" |
| `export_drawings_dwg` | Exports the selected drawings to 2D DWG (Tekla's own DWG engine) | Opens the drawing in the background and closes it **without saving** |
| `list_views` | Model views: depth (up/down), work area | None (read) |
| `get_view_properties` | All properties of a view (coordinate systems, filter, visibility) | None (read) |
| `query_parts` | Parts in a box or grid range (`"G/2-6"`): profile, name, material, class, phase, position, length, extents | None (read) |
| `run_macro` | Runs a macro the user has **approved** (SHA-256) | Whatever the macro does |

Common parameters of the output tools: `output_dir` (absolute path), drawing selection (`drawing_ids` | `use_tekla_selection` |
filter | `all_drawings=true` — exactly one), `name_template` (`{plot_file_name}` `{mark}` `{name}` `{title1..3}` `{kind}` `{id}`),
`group_by_kind` (package folders: `1-General Arrangement Drawings`, `2-Assembly Drawings`, `3-Single Drawings`, …),
`kind_folders`, `overwrite`, `skip_existing`, `dry_run`, `offset`/`limit` (continue with `next_offset` from the result),
`all_batches` (the server runs every batch until `next_offset` is null in one call and merges the results; it stops at the
first batch that stops or fails, and the merged result says how many `batches` ran), `result_detail` (`auto`, the default:
full file lists up to 25 files, otherwise `written_count` / `written_by_kind` / `written_sample` and the same for
`skipped`; `full`; `summary`). Failures are always listed (in a summarised result up to 200, then `failed_more`).

PDF only: `paper_size` (`Auto`, `A0`–`A5`), `color` (`Color`, `BlackAndWhite`, `GreyScale`), `orientation` (`Auto`,
`Landscape`, `Portrait`); batch size 1–300 (default 50). DWG only: `dwg_version` (2000–2013, empty = from the settings
file), `settings` (Tekla `*.dwgsetting` name or path, default `standard`); batch size 1–200 (default 20).

The result has `selected`, `processed`, `written`, `skipped`, `failed` (id, mark, error), `not_attempted`, `warnings`,
`next_offset`, and
`stopped` / `stop_reason` when a batch ended early (files in `written` are complete). DWG warnings also report exceptions
that Tekla's DWG engine swallowed for a drawing.

## Installation

Required: Windows, Tekla Structures 2026 (`C:\TeklaStructures\2026.0`), .NET 10 SDK (with runtime 10.0.16 or
later), .NET Framework 4.8 Developer Pack.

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
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1 -Output "<repo folder>\releases\1.0.4"
& "<repo folder>\releases\1.0.4\TeklaMcp.Server.exe" --selftest
& "<repo folder>\releases\1.0.4\TeklaMcp.Server.exe" --register-claude
```

**Prebuilt server:** each `v*` tag publishes `tekla-mcp-server-<version>-win-x64.zip` on the
[Releases](https://github.com/VMG-Emjan/cad-tekla-mcp/releases) page (server only; needs the .NET 10 runtime, 10.0.16 or later). The bridge
is not in it, because it compiles against the Tekla assemblies of your own installation: build it with `publish.ps1` and
put it in `bridge\` next to the server, or point `TEKLA_MCP_BRIDGE` at it.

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

The same job in one call (the server runs the batches and merges them; long file lists come back as counts and samples):

```
export_drawings_dwg  output_dir="C:\...\DWG"  drawing_ids=[…]  group_by_kind=true  name_template="{mark}"  all_batches=true
```

PDF of the assembly drawings in black and white (dry run first):

```
print_drawings_pdf  output_dir="C:\...\PDF"  kinds=["assembly"]  color="BlackAndWhite"  dry_run=true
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
| `TEKLA_MCP_PLOT_NAME_CODEPAGE` | Encoding repair for plot file names (default 1250, `0` disables). Tekla returns Polish characters garbled (`ó³` → `ół`). Applied only if marker characters such as `³ ¹ ¥ £ ¿ ¯ œ Ÿ Œ` are present (`Español` is unchanged) |
| `TEKLA_MCP_LOG_DIR` | Log folder, `off` disables |

## Error codes

`TEKLA_NOT_RUNNING`, `TEKLA_NOT_CONNECTED`, `TEKLA_BUSY` (Tekla not responding/dialog open), `BUSY` (another operation in progress),
`DRAWING_OPEN`, `INVALID_ARGUMENT`, `NOT_FOUND`, `OUTPUT_CONFLICT`, `MACRO_NOT_APPROVED`, `TIMEOUT`, `CANCELLED`,
`BRIDGE_FAILED`, `TEKLA_API_FAILED`, `PROTOCOL_ERROR`, `INTERNAL`. Error result: `{"error":{"code","message","details","hint"}}`.

## Known limitations

- **If numbering is not up to date**, Tekla refuses to open assembly/single drawings; DWG export and PDF printing of these drawings is "failed".
  Numbering modifies the model; the decision is the user's, the tool does not do it.
- Reading the full drawing list takes ~20-30 s (the Tekla API makes one remote call per drawing). The list is cached for
  2 min; the output tools refresh it on every call.
- Tekla's plot file names come from the environment template (often a localised word plus the mark prefix); use `name_template` for package naming.
- `query_parts` returns at most 20,000 parts per region; if the grid is rotated, the search box grows (a warning is given).
- If two Tekla instances are open at the same time, the tools do not work (the Open API cannot choose which one to connect to).
- DWG export and PDF printing refuse to start while a drawing is open in Tekla (`DRAWING_OPEN`) and stop if one is opened
  during the job: both open and close each drawing in the background.
- PDF printing (Tekla's DPMPrinterCommand) and the DWG engine read the drawing from Tekla's presentation server; the tool
  finds its port before the job (see [architecture](architecture.md)). With `paper_size=auto` a very long GA sheet is fitted
  onto the largest paper, so it comes out small.
- In one Tekla session the DWG engine got stuck at the "Creating marks..." stage; closing Tekla without saving and reopening it fixed it.

## Troubleshooting

- Run `--selftest`; if the bridge does not start, check the log: `%LOCALAPPDATA%\TeklaMcp\logs\tekla-mcp-YYYYMMDD.log`.
- `DRAWING_OPEN` although you opened nothing: an interrupted DWG/PDF job left the drawing open in the background.
  `tekla_status` then reports `open_drawing_origin: left_by_interrupted_export`. If no one has edited it, close it in Tekla
  without saving and continue with `skip_existing=true`.
- A PDF fails with "Tekla's PDF printer finished without writing a file": the printer could not reach Tekla's drawing
  presentation server (see the result's warnings). Restarting Tekla usually helps; the printer's own log is
  `%LOCALAPPDATA%\Trimble\Tekla Structures\<version>\Logs\DPMPrinter-<pid>.log`.
- State files in `%LOCALAPPDATA%\TeklaMcp`: `engine-open-drawing.json` (the drawing a running export opened) and
  `presentation-port.json` (a registry value to put back; only used by the last-resort port write). The next bridge
  handles both.
- To try the bridge by hand: `dist\bridge\TeklaMcp.Bridge.exe --stdio` and write `{"id":1,"method":"status"}` to stdin
  (for testing only; in real use a pipe is used because the DWG engine writes to stdout).
- Save `.ps1` files as UTF-8 **with BOM**, because they may contain Turkish paths.

[← Back to README](../README.md)
