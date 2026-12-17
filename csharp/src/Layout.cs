global using System.Diagnostics;
global using System.Text.Json;
global using System.Text.RegularExpressions;
global using DeckNative;
global using Pages = System.Collections.Generic.Dictionary<string, System.Collections.Generic.Dictionary<string, Definition>>;
using System.Reflection;
using System.Text.Json.Serialization;

record Command(string T, string Name = "", string Keys = "", string File = "", string Args = "", string Url = "", string Text = "", string Page = "", int ProcId = 0);
record Definition(string Kind = "btn", string Title = "", string Icon = "", string Color = "", Command? Do = null);
record Tile(string Kind, string Title, string Shows, Command? Action = null, string Value = "", string Sub = "", string Color = "", string Icon = "",
    int A = 0, int B = 0, int C = 0, int D = 0, string Series = "", bool Blink = false, string ParentProject = "")
{
    public static readonly Tile Empty = new("blank", "", "");
    public static Tile MicTile(int status) => new("mic", "Microphone", "Green means live. Red means muted.", new("mic"), A: status);
    public static Tile Button(Definition d) => new("btn", d.Title, "A fixed button.", d.Do, Color: d.Color, Icon: d.Icon);
    public string Press => Action?.T switch
    {
        "cmd" => Layout.Commands[Action.Name],
        "keys" => $"Sends {Action.Keys} to the focused window.",
        "page" => $"Switches the deck to {Action.Page}.",
        "text" => $"Pastes the following prompt into the focused window.\n{Action.Text}",
        "url" => $"Opens {Action.Url}",
        "run" => $"Starts {Action.File} {Action.Args}".TrimEnd(),
        "focus" => "Brings the window that hosts this Claude session to the front.",
        "codex" => "Opens this local conversation in the Codex desktop app.",
        "usage" => "Cycles the usage row through Both, Claude, and Codex.",
        "mic" => "Toggles the default microphone system-wide.",
        "present" => "Toggles Windows presentation mode.",
        "join" => "Opens the meeting in Teams.",
        _ => "Displays information only."
    };
}

static class Assets
{
    public static string Read(string file)
    {
        using var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(file)
            ?? throw new FileNotFoundException(file));
        return reader.ReadToEnd();
    }
    public static T Load<T>(string name) => JsonSerializer.Deserialize<T>(Read(name))!;
}

// Publish a new snapshot only after validating and atomically committing the entire layout.
sealed class Layout
{
    public static readonly Dictionary<string, string> Commands = Assets.Load<Dictionary<string, string>>("commands.json");
    public static readonly Dictionary<string, string[]> Colors = new()
    {
        ["meet"] = ["#6366F1", "#7E22CE"],
        ["danger"] = ["#EF4444", "#991B1B"],
        ["ai"] = ["#FB923C", "#C2410C"],
        ["capture"] = ["#14B8A6", "#0E7490"],
        ["desk"] = ["#22C55E", "#15803D"],
        ["mendix"] = ["#0EA5E9", "#1D4ED8"],
        ["nav"] = ["#64748B", "#1E293B"],
        ["dark"] = ["#374151", "#111827"]
    };
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    readonly string path;
    readonly object gate = new();
    volatile Pages pages;
    volatile string current = "live";
    public Pages Snapshot => pages;
    public string Current => current;
    public static string Pos(int i) => $"{i % 8},{i / 8}";
    public static bool Has(Pages p, string name) => name == "live" || p.ContainsKey(name);
    public Layout(string folder)
    {
        path = Path.Combine(folder, "pages.json");
        pages = Assets.Load<Pages>("pages.json");
        if (File.Exists(path))
        {
            try { var saved = JsonSerializer.Deserialize<Pages>(File.ReadAllText(path), Json)!; Validate(saved); pages = saved; }
            catch (Exception ex) { AppLog.Write("Invalid layout, using defaults. " + ex.Message); }
        }
        Validate(pages);
    }
    public void Show(string name)
    {
        lock (gate)
        {
            if (!Has(pages, name)) throw new ArgumentException("Unknown page.");
            current = name;
        }
    }
    public static void Validate(Pages p)
    {
        if (!p.ContainsKey("tools")) throw new ArgumentException("Missing tools page.");
        foreach (var (name, page) in p)
        {
            if (name == "live" || !Regex.IsMatch(name, @"^[a-z0-9-]{1,16}\z")) throw new ArgumentException("Choose a name with 1–16 letters, digits or dashes.");
            foreach (var (pos, d) in page)
            {
                if (!Regex.IsMatch(pos, @"^[0-7],[0-3]\z")) throw new ArgumentException("Invalid key.");
                if (d.Kind == "mic") continue;
                if (d.Title is not { Length: >= 1 and <= 14 } || !Regex.IsMatch(d.Icon, @"^([a-fA-F0-9]{4}|hand|spark)\z") || !Colors.ContainsKey(d.Color))
                    throw new ArgumentException("Check title, icon and colour.");
                var a = d.Do ?? throw new ArgumentException("Choose an action.");
                bool valid = a.T switch
                {
                    "cmd" => Commands.ContainsKey(a.Name),
                    "keys" => Regex.IsMatch(a.Keys, @"^((ctrl|shift|alt|win)\+)*([a-z0-9]|left|right|up|down)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
                    "run" => !string.IsNullOrWhiteSpace(a.File),
                    "text" => !string.IsNullOrEmpty(a.Text),
                    "url" => Uri.TryCreate(a.Url, UriKind.Absolute, out _),
                    "page" => Has(p, a.Page),
                    _ => false
                };
                if (!valid) throw new ArgumentException($"Invalid {a.T} action at {name} {pos}.");
            }
        }
    }
    public void Update(string operation, string name = "", string pos = "", Definition? def = null)
    {
        lock (gate)
        {
            var next = new Pages(pages);
            switch (operation)
            {
                case "reset": next = Assets.Load<Pages>("pages.json"); break;
                case "newpage":
                    name = name.ToLowerInvariant();
                    if (Has(next, name)) throw new ArgumentException("Page already exists.");
                    next[name] = new() { ["0,0"] = new(Title: "Back", Icon: "E72B", Color: "dark", Do: new("page", Page: "tools")) };
                    break;
                case "key":
                    if (!next.TryGetValue(name, out var page) || !Regex.IsMatch(pos, @"^[0-7],[0-3]\z")) throw new ArgumentException("Invalid key.");
                    var changed = next[name] = new(page);
                    if (def == null) changed.Remove(pos); else changed[pos] = def;
                    break;
                default: throw new ArgumentException("Unknown operation.");
            }
            Validate(next);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(next, Json));
            if (File.Exists(path)) File.Replace(temp, path, path + ".bak"); else File.Move(temp, path);
            if (!Has(next, current)) current = "live";
            pages = next;
        }
    }
}
