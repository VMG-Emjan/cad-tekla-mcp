# Privacy policy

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

**Türkçe özet.** Program internete hiçbir şey göndermez: sunucu ile köprü aynı bilgisayarda adlandırılmış boru
(named pipe) üzerinden, köprü Tekla ile Open API üzerinden konuşur; `--register-claude` yalnız yerel `.claude.json`
dosyasını düzenler.
