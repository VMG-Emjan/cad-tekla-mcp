# Testing and review

## Tests

```powershell
dotnet test TeklaMcp.slnx -c Release
```

326 tests: core logic (filter, wildcard, path safety, naming, planning, grid resolution, encoding repair, DWG settings,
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

## Data

The repository **contains no real project data**: the tests use synthetic drawing records, a fake bridge process and
temporary folders. Tekla dlls are not in the repository (they are loaded from the installed Tekla); `dist/`, `test-output/`,
DWG/PDF outputs and logs are kept out with `.gitignore`.

[← Back to README](../README.md)
