# Safety model

## Safety rules and how they are enforced

| Rule | Enforcement |
|---|---|
| The model is not saved | There is no `Save`/`CommitChanges` call in the bridge. The DWG engine and `PrintDrawing` (PDF) close the drawing with `CloseActiveDrawing()` = `CloseActiveDrawing(false)` (verified via IL), i.e. they do not save. |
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

[← Back to README](../README.md)
