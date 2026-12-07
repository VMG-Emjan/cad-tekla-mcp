# Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by
[SignPath Foundation](https://signpath.org/).

> Status: application submitted to the SignPath Foundation (December 2026). Until it is approved, release
> files are unsigned.

## What is signed

Only `TeklaMcp.Server.exe` (and the `TeklaMcp.Server.dll` / `TeklaMcp.Core.dll` assemblies built with it), as shipped in
`tekla-mcp-server-<version>-win-x64.zip`, built from this repository by the GitHub Actions workflow
[`.github/workflows/release.yml`](.github/workflows/release.yml). The workflow runs on tags `v*` (latest:
[v1.0.3](https://github.com/VMG-Emjan/cad-tekla-mcp/releases/tag/v1.0.3)) of <https://github.com/VMG-Emjan/cad-tekla-mcp>;
nothing built on a developer's own computer is signed.

Not signed:

- **`TeklaMcp.Bridge.exe`** is not built in CI and not part of any release. It compiles against the proprietary Tekla
  Open API and Tekla DWG-export assemblies (Tekla.Structures\*, DrawingExport.\*, ODA Teigha) of a local Tekla Structures
  2026 installation, which cannot be redistributed or installed on a hosted runner. Users build it themselves with
  `scripts\publish.ps1`; nothing from the Tekla installation is copied into `dist\`.
- Third-party components in the zip (NuGet packages: the `ModelContextProtocol` SDK and `Microsoft.Extensions.*`) are not
  signed with our certificate. The .NET 10 runtime is not included (the server is framework-dependent).

## Team roles

| Role | Members |
|---|---|
| Committers and reviewers | [Emircan (VMG-Emjan)](https://github.com/VMG-Emjan) |
| Approvers (approve each signing request) | [Emircan (VMG-Emjan)](https://github.com/VMG-Emjan) |

Multi-factor authentication is required for all team members on GitHub and SignPath.

## Release process

1. Changes are committed to `main` on GitHub; no force pushes.
2. A maintainer pushes a tag `v<version>` that matches `<Version>` in [`Directory.Build.props`](Directory.Build.props).
3. GitHub Actions checks out that commit, runs the test suite against the fake bridge (no Tekla needed) and publishes
   `TeklaMcp.Server` for win-x64 with that version.
4. After the SignPath application is accepted: the unsigned files are submitted to SignPath (the step is in the
   workflow as a disabled placeholder until then).
5. An approver reviews the signing request and approves it; the zip is published on the
   [Releases](https://github.com/VMG-Emjan/cad-tekla-mcp/releases) page.

## Privacy policy

This program will not transfer any information to other networked systems unless specifically requested by the user
or the person installing or operating it. It contains no code that connects to the internet. Its only connections are
on the same computer:

- **MCP client ↔ server:** standard input/output of the `TeklaMcp.Server.exe` process started by your MCP client
  (for example Claude Code).
- **Server ↔ bridge:** a local named pipe, limited to the same Windows user, one connection, client process id verified.
- **Bridge ↔ Tekla Structures:** the Tekla Open API, and Tekla's own drawing presentation client, which the bridge uses to
  check a port of the running Tekla process before DWG/PDF jobs.
- **Local files:** output only in the `output_dir` you give; logs, the macro approval list and small state files under
  `%LOCALAPPDATA%\TeklaMcp`; `--register-claude` / `--unregister-claude` edit your local `%USERPROFILE%\.claude.json`
  (a backup is taken first).

What your MCP client and its AI model do with tool results is governed by their own privacy policies (for Claude Code:
[Anthropic privacy policy](https://www.anthropic.com/legal/privacy)); Tekla Structures is covered by Trimble's own
privacy policy.

---

**Türkçe özet.** Ücretsiz kod imzalama SignPath.io'dan, sertifika SignPath Foundation'dan. Yalnız bu depodaki `v*`
etiketli commit'ten GitHub Actions'ın derlediği `TeklaMcp.Server` (zip: `tekla-mcp-server-<sürüm>-win-x64.zip`)
imzalanır; Tekla'nın kapalı kaynak kütüphaneleriyle yerelde derlenen `TeklaMcp.Bridge.exe` CI'da derlenmez ve
imzalanmaz. Her imza isteğini onaylayıcı (Emircan) onaylar. Program internete hiçbir şey göndermez: sunucu ile köprü
aynı bilgisayarda adlandırılmış boru (named pipe) üzerinden, köprü Tekla ile Open API üzerinden konuşur;
`--register-claude` yalnız yerel `.claude.json` dosyasını düzenler.
