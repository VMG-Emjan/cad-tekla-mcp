using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TeklaMcp.Server;

/// <summary>
/// "TeklaMcp.Server.exe --register-claude [name]" / "--unregister-claude [name]": adds or removes this server in the
/// user-scope "mcpServers" of %USERPROFILE%\.claude.json (what `claude mcp add --scope user` does), for machines where
/// only the Claude desktop app is installed. Other content is preserved; a backup is written first; the file is
/// replaced atomically.
/// </summary>
public static class ClaudeConfig
{
    public const string RegisterFlag = "--register-claude";
    public const string UnregisterFlag = "--unregister-claude";

    public static bool IsConfigCommand(string[] args) => args.Length > 0 && (args[0] == RegisterFlag || args[0] == UnregisterFlag);

    public static int Run(string[] args, TextWriter output)
    {
        string name = args.Length > 1 ? args[1] : ServerSetup.ServerName;
        string config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude.json");
        string exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "TeklaMcp.Server.exe");
        try
        {
            string message = args[0] == RegisterFlag ? Register(config, name, exe) : Unregister(config, name);
            output.WriteLine(message);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            output.WriteLine("Failed: " + ex.Message);
            return 1;
        }
    }

    public static string Register(string configPath, string name, string serverExe)
    {
        ValidateName(name);
        JsonObject root = Load(configPath);
        JsonObject servers = root["mcpServers"] as JsonObject ?? new JsonObject();
        root["mcpServers"] = servers;
        servers[name] = new JsonObject
        {
            ["type"] = "stdio",
            ["command"] = serverExe,
            ["args"] = new JsonArray(),
            ["env"] = new JsonObject(),
        };
        Save(configPath, root);
        return "Registered MCP server '" + name + "' -> " + serverExe + " in " + configPath + ". Start a new Claude Code session to load it.";
    }

    public static string Unregister(string configPath, string name)
    {
        ValidateName(name);
        JsonObject root = Load(configPath);
        bool removed = root["mcpServers"] is JsonObject servers && servers.Remove(name);
        if (removed)
        {
            Save(configPath, root);
        }

        return removed ? "Removed MCP server '" + name + "' from " + configPath + "." : "MCP server '" + name + "' was not registered.";
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'))
        {
            throw new InvalidOperationException("Server name must use letters, digits, '-' or '_': " + name);
        }
    }

    private static JsonObject Load(string path)
    {
        if (!File.Exists(path))
        {
            return new JsonObject();
        }

        string text = File.ReadAllText(path, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(text))
        {
            return new JsonObject();
        }

        return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true }) as JsonObject
               ?? throw new InvalidOperationException(path + " does not contain a JSON object.");
    }

    private static void Save(string path, JsonObject root)
    {
        if (File.Exists(path))
        {
            File.Copy(path, path + ".bak-tekla-mcp", overwrite: true);
        }

        string json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        string temp = path + ".tmp-tekla-mcp";
        File.WriteAllText(temp, json, new UTF8Encoding(false));
        if (File.Exists(path))
        {
            File.Replace(temp, path, destinationBackupFileName: null);
        }
        else
        {
            File.Move(temp, path);
        }
    }
}
