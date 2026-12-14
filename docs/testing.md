# Testing and review

## Tests

```powershell
dotnet test TeklaMcp.slnx -c Release
```

326 tests: core logic (filter, wildcard, path safety, naming, planning, grid resolution, encoding repair, DWG settings,
macro approval/scanner, protocol + cancellation, engine state: port plan, port journal, open-drawing record, swallowed
exception tally; PDF content analyser), server (bridge client: timeout, cancellation, BUSY, restart; `all_batches` merging
and `result_detail` shaping; the open-drawing status warning; a fake bridge process over a real named pipe; end-to-end
tool calls with the official MCP client). Line coverage (coverlet, 07.12.2026): Core 88.5%, Server 85.3%. The bridge
services that touch the Tekla API were tested in real Tekla, not with unit tests. CI runs the same suite on every `v*` tag
([`release.yml`](../.github/workflows/release.yml)).

Real Tekla smoke test (Tekla open, with a model open; read-only):

```bash
tests/TeklaMcp.SmokeTest/bin/Release/net10.0/TeklaMcp.SmokeTest.exe "<dist>/TeklaMcp.Server.exe" 'query_parts={"grid":"1-2/A-B","limit":3}'
```

Tried on a real steel detailing model (Tekla 2026 SP6, ~1000 drawings): `tekla_status`; `list_drawings` (GA, assembly,
single; plot name repair); `list_views`; `query_parts` (137 parts in a grid range); `run_macro` rejected an unapproved macro;
a concurrent call got `BUSY`; a DWG dry run of ~1000 drawings was planned into package folders. In v1.0.0 the first DWG
files came out empty; after the fix ([architecture](architecture.md#dwg-export-investigation)) an assembly drawing had
~13,000 entities and a GA ~464,000, and a 20-drawing pilot wrote 16 complete drawings (4 refused by Tekla: numbering not up
to date). 1.0.2: DWG export reached the presentation server through Tekla's `Console` session port with nothing written to
the registry. 1.0.3: `print_drawings_pdf` printed 1 GA, 4 assembly and 1 single drawing with drawing content (also from the
release build); one single drawing failed for the same numbering reason; no drawing was left open.

1.0.4 (`System.Text.Json` 10.0.16), on Trimble's sample project below: `tekla_status`, `list_drawings` and `list_views`
worked; one GA drawing was exported to DWG with the same entity count, extents and file size as the earlier build, and
printed to PDF with drawing content.

On Trimble's public *Engineering LOD350 Sample Project*, four GA drawings exported by Tekla MCP and by Tekla's own
**Export drawings** dialog had identical entity counts, extents, layers and text; three were byte-equal.

## Independent review

The code was independently reviewed in two rounds: Codex CLI (read-only) ×2 and Claude `ecc:csharp-reviewer`, `ecc:security-reviewer`,
`ecc:code-reviewer`. Main issues found and their fixes: blacklist-based macro scanning → SHA-256 approval list;
timeouts killing the bridge during batch jobs → inactivity timeout + cooperative cancellation; writing outside the folder via
junction/symlink → physical path check (before creating and before moving); being able to close the user's drawing on a DWG
error → the tool does not close drawings, it stops; stale cache → output jobs refresh on every call; lost cancellation of a
queued request; reusing the connection after a partial send; wrong `next_offset` after `stopped`; regex backtracking on
wildcards; XML with DTD; plot name encoding. The 1.0.2 changes had their own review (`ecc:csharp-reviewer`): 2 HIGH and
several MEDIUM findings fixed (open-drawing record kept after a failed export, a PDF whose stream cannot be read reported
as unchecked, `SESSIONNAME` restored after exceptions, port journal kept until the restore succeeds, `all_batches` keeps
merged results on cancel and guards against a non-advancing offset). Remaining accepted risks: a malicious local process running with the same
user's rights changing folders during a job (TOCTOU) cannot be fully prevented; `run_macro` cannot check what an approved
macro does (approval is the user's responsibility).

## Data

The repository **contains no real project data**: the tests use synthetic drawing records, a fake bridge process and
temporary folders. Tekla dlls are not in the repository (they are loaded from the installed Tekla); `dist/`, `test-output/`,
DWG/PDF outputs and logs are kept out with `.gitignore`.

[← Back to README](../README.md)
