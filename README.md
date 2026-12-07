<div align="center">

<img src="docs/assets/logo.svg" alt="Tekla MCP logo" width="120">

# Tekla MCP

**Let your AI agent drive Tekla Structures, without touching your model.**

Ask Claude Code for drawing lists, DWG and PDF exports, model views or the steel in a grid range.<br />
Tekla MCP does it through Tekla's own engines, writes only to the folder you choose, and never saves the model.

[![Tekla Structures 2026](https://img.shields.io/badge/Tekla%20Structures-2026-0063a3?style=flat-square)](https://www.tekla.com/products/tekla-structures)
[![.NET 10](https://img.shields.io/badge/.NET-10%20%2B%20Framework%204.8-512bd4?style=flat-square&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![MCP](https://img.shields.io/badge/MCP-C%23%20SDK%202.4-000000?style=flat-square)](https://modelcontextprotocol.io/)
[![Tests](https://img.shields.io/badge/tests-326%20passing-2ea44f?style=flat-square)](docs/testing.md)
[![Read-only](https://img.shields.io/badge/model-read--only-f4c430?style=flat-square)](docs/safety.md)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue?style=flat-square)](LICENSE)

<sub>**English** · [Türkçe sürüm (Releases)](https://github.com/VMG-Emjan/cad-tekla-mcp/releases/tag/turkce)</sub>

<a href="#get-started"><img alt="Get started" src="https://img.shields.io/badge/Get%20started-4493F8?style=for-the-badge" height="40"></a> <a href="docs/safety.md"><img alt="Safety model" src="https://img.shields.io/badge/Safety%20model-24292f?style=for-the-badge" height="40"></a> <a href="docs/architecture.md"><img alt="How it works" src="https://img.shields.io/badge/How%20it%20works-24292f?style=for-the-badge" height="40"></a> <a href="#code-signing-policy"><img alt="Code signing policy" src="https://img.shields.io/badge/Code%20signing%20policy-24292f?style=for-the-badge" height="40"></a>

<br />

<img src="docs/assets/hero.svg" alt="Claude Code sends a request over MCP to Tekla MCP, which calls the Tekla Open API and Tekla's DWG engine in Tekla Structures 2026. Results: DWG/PDF files in your folder, the steel in a grid range, and a model that is never saved." width="1000" />

<sub>One request from the agent, Tekla's own engines underneath, no screen clicking.</sub>

<img src="docs/assets/readme/tekla-model.jpg" alt="Trimble's Engineering LOD350 sample model open in Tekla Structures 2026, the model Tekla MCP was tested against." width="1000" />

<sub>The real model behind the examples: Trimble's Engineering LOD350 sample project in Tekla Structures 2026.</sub>

</div>

## What Tekla MCP does

Detailing teams spend hours exporting drawing packages and checking what steel sits on which grid line.
Tekla MCP gives an MCP client such as Claude Code eight tools for that work. It talks to the open Tekla
session through the Open API and Tekla's own DWG engine, so the output matches what Tekla's dialogs produce.

It is **read-only by design**: no tool saves the model, modifies model objects or deletes your files.
Every output path is checked to stay inside the folder you give it. [How each rule is enforced →](docs/safety.md)

| Tool | What it does |
|---|---|
| `tekla_status` | Is Tekla running, which model, version, open drawing, busy or not |
| `list_drawings` | Drawing list with kind, mark, titles, sheet size, dates, up-to-date status; filters and paging |
| `export_drawings_dwg` | 2D DWG export through Tekla's own engine, in package folders, in batches |
| `print_drawings_pdf` | Prints selected drawings to PDF |
| `list_views` · `get_view_properties` | Model views, depth, work area and all view properties |
| `query_parts` | Parts in a box or grid range such as `"G/2-6"`: profile, material, class, length |
| `run_macro` | Runs only macros you approved by SHA-256 |

Full parameters, environment variables and error codes: [reference](docs/reference.md).

## Get started

You need Windows, Tekla Structures 2026, the .NET 10 SDK and the .NET Framework 4.8 Developer Pack.

```powershell
git clone https://github.com/VMG-Emjan/cad-tekla-mcp.git
cd cad-tekla-mcp
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1
```

Register the server with Claude Code (a backup of `.claude.json` is taken first), then check it:

```powershell
& ".\dist\TeklaMcp.Server.exe" --register-claude
& ".\dist\TeklaMcp.Server.exe" --selftest
```

Open a model in Tekla, start a new Claude Code session, and the tools appear as `mcp__tekla__*`.
To remove it, run `--unregister-claude`. Updating while Claude Code is open is covered in the
[installation guide](docs/reference.md#installation).

## Showcases

### Export a 1,000-drawing package to DWG

<img src="docs/assets/readme/dwg.svg" alt="The real export of the four GA drawings of the LOD350 sample model into a package folder; the agent reports 4 written, 0 failed." width="800" />

<img src="docs/assets/readme/dwg-folder.jpg" alt="File Explorer showing the four exported DWG files in the 1-General Arrangement Drawings folder." width="800" />

<sub>Real run on Trimble's LOD350 sample model: 4 GA drawings written, 0 failed.</sub>


> *"Export every drawing to DWG in package folders, named by mark."*

```
export_drawings_dwg  output_dir="C:\...\DWG"  all_drawings=true  group_by_kind=true  name_template="{mark}"  dry_run=true
export_drawings_dwg  output_dir="C:\...\DWG"  all_drawings=true  group_by_kind=true  name_template="{mark}"  limit=20  offset=0
```

A dry run plans the folders first, then the agent exports in batches of 20 and resumes with
`skip_existing=true` if interrupted. Every DWG is read back and counted before it is saved; an empty file
never reaches your folder.

### Same output as Tekla's own dialog

<img src="docs/assets/readme/ayni.svg" alt="Four GA drawings compared between Tekla MCP and Tekla's Export drawings dialog: identical entity counts, three byte-equal." width="800" />

<img src="docs/assets/readme/dwg-autocad.jpg" alt="The exported 103 GROUND FLOOR PLAN DWG opened in AutoCAD 2022, showing the full floor plan with grids, walls and marks." width="800" />

<sub>An exported GA (103 Ground Floor Plan) opened in AutoCAD: full content, not an empty sheet.</sub>


Four GA drawings from Trimble's *Engineering LOD350 Sample Project* were exported both with Tekla MCP and
with Tekla's **Export drawings** dialog. Entity counts, extents, layers and all text were identical in all
four; three were identical byte for byte. An assembly drawing (~13,000 entities) and a GA (~464,000 entities)
were also verified. [How the empty-DWG problem was found and fixed →](docs/architecture.md#dwg-export-investigation)

### What steel is on grid G between 1 and 5?

<img src="docs/assets/readme/aks.svg" alt="query_parts on grid G/1-5 returns 505 parts: 74 IPE400, 20 IPE550, 8 HEB400; the agent summarises them." width="800" />

> *"What is on grid line G between 1 and 5?"*

```
query_parts  grid="G/1-5"  include_geometry=false
```

On Trimble's LOD350 sample model this returned 505 parts (74 IPE400, 20 IPE550, 8 HEB400, plates and angles), with no change to the model.

## How it works

```
Claude Code ──stdio/MCP──► TeklaMcp.Server.exe (.NET 10)
                                │ named pipe (same user, single connection)
                                ▼
                          TeklaMcp.Bridge.exe (.NET 4.8 x64) ──Tekla Open API──► TeklaStructures.exe
```

The Tekla Open API needs .NET Framework 4.8, while the MCP SDK runs best on modern .NET, so the work is split
across two processes. If Tekla hangs, the server keeps answering and the bridge can restart without touching
Tekla. [Architecture and design notes →](docs/architecture.md)

## Quality

- **326 tests**: core logic, a fake bridge over a real named pipe, and end-to-end calls with the official MCP client. Line coverage: Core 88.9%, Server 79.3%.
- **Tried on a real ~1,000-drawing steel detailing model** in Tekla 2026 SP6.
- **Independently reviewed** in two rounds (Codex CLI and Claude reviewer agents); findings and fixes are in [testing and review](docs/testing.md).
- **No real project data** in the repository; tests use synthetic records.

## Known limitations

- Drawings whose numbering is not up to date cannot be opened by Tekla, so their export is reported as failed. The tool never runs numbering.
- Reading the full drawing list takes ~20–30 s; it is cached for 2 minutes.
- Only one Tekla instance may be open at a time.

More in the [reference](docs/reference.md#known-limitations). Next steps are tracked in [YAPILACAKLAR.md](YAPILACAKLAR.md).

## Documentation

| Page | Contents |
|---|---|
| [Safety model](docs/safety.md) | Every rule and how the code enforces it, known side effects |
| [Architecture](docs/architecture.md) | Processes, DWG engine investigation, technologies, project layout |
| [Reference](docs/reference.md) | Tools and parameters, install and update, environment variables, error codes, troubleshooting |
| [Testing and review](docs/testing.md) | Test suite, smoke test against real Tekla, independent review |
| [Code signing policy](#code-signing-policy) | Signing, release builds, privacy |
| [License](LICENSE) | MIT |

## Code signing policy

Free code signing provided by [SignPath.io](https://signpath.io), certificate by [SignPath Foundation](https://signpath.org)
(application pending — current releases are unsigned).

- Committers and reviewers: [VMG-Emjan](https://github.com/VMG-Emjan)
- Approvers: [VMG-Emjan](https://github.com/VMG-Emjan)

Download: [github.com/VMG-Emjan/cad-tekla-mcp/releases](https://github.com/VMG-Emjan/cad-tekla-mcp/releases).
This project uses SignPath Foundation for code signing once accepted.

What the release workflow builds: [`.github/workflows/release.yml`](.github/workflows/release.yml) builds and tests
`TeklaMcp.Server.exe` from source on a GitHub-hosted runner and attaches it to the release as a zip.
`TeklaMcp.Bridge.exe` is **not** in the release: it compiles against the proprietary Tekla Open API assemblies of a
local Tekla Structures 2026 installation, which cannot be redistributed or installed on a hosted runner. Build it
yourself with `scripts\publish.ps1`. No Tekla file is copied into `dist\` by either build.

### Privacy policy

This program will not transfer any information to other networked systems unless specifically requested by the user
or the person installing or operating it. The server and the bridge talk to each other over a local named pipe and to
Tekla Structures through its Open API on the same computer; `--register-claude` edits only the local Claude Code
configuration file. Tekla Structures and your MCP client have their own privacy policies.
