using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Spaceman;

internal static class Core
{
    static Core()
    {
        NativeLibrary.SetDllImportResolver(typeof(Core).Assembly, (name, assembly, path) =>
            name == "spaceman.dll" ? NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, name)) : 0);
    }
    [DllImport("spaceman.dll", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory)]
    static extern nint spaceman_request([MarshalAs(UnmanagedType.LPUTF8Str)] string input);
    [DllImport("spaceman.dll", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory)]
    static extern void spaceman_release(nint value);
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { MaxDepth = 120 };
    public static string Encode(object value) => JsonSerializer.Serialize(value, Json);
    public static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Json) ?? throw new InvalidDataException("Empty record");
    public static T Call<T>(object input)
    {
        nint p = spaceman_request(Encode(input));
        try
        {
            var text = Marshal.PtrToStringUTF8(p)!;
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var error))
                throw new ArgumentException(error.GetString());
            return Read<T>(text);
        }
        finally { spaceman_release(p); }
    }
    public static Preferences Parse(string source) => Call<Preferences>(new { op = "config", source });
}

record struct Box(int X, int Y, int Width, int Height)
{
    public Box(Rectangle r) : this(r.X, r.Y, r.Width, r.Height) { }
    [JsonIgnore] public Rectangle Rect => new(X, Y, Width, Height);
    [JsonIgnore] public Point Center => new(X + Width / 2, Y + Height / 2);
    public bool Near(Box b) => Math.Abs(X - b.X) <= 2 && Math.Abs(Y - b.Y) <= 2 && Math.Abs(Width - b.Width) <= 2 && Math.Abs(Height - b.Height) <= 2;
    public Box Fit(Box b) => new(Math.Clamp(X, b.X, b.X + Math.Max(0, b.Width - Width)), Math.Clamp(Y, b.Y, b.Y + Math.Max(0, b.Height - Height)), Math.Min(Width, b.Width), Math.Min(Height, b.Height));
}
record DeskSpec(string Name, string Monitor, string[] Launch);
record Preferences(Dictionary<string, string> Keys, DeskSpec[] Desks, string Layout, JsonElement Spacing, bool Hud, string Style, string Position, string Mouse, string Menu, Dictionary<string, bool> Labs, bool PerDisplay, bool FloatNew, string Modifier, bool Defaults, bool Swipe, int Percent, int Fingers, bool PauseBuiltin, string Channel = "stable")
{
    public bool Lab(string name) => Labs.GetValueOrDefault(name);
}
record Rule(string? Kind, string? Home, bool All, bool TitleRoute = false);
record Tile(uint Slot, Box Frame, JsonElement? Memory);
record Layout(JsonElement Tree, Tile[] Tiles, Box Single, bool Changed, JsonElement? Staged);
record Reservation(string Key, long Until, uint Slot);
record Placeholder(string App, Box Frame);
record Display(string Name, Box Area, Box Bounds);
record Desk(string Key, string Name, int Display, string[] Launch);
record Original(uint Handle, int Pid, long Birth, Box Frame, bool Zoom, bool Parked, Box? Normal = null,
    Box? ParkFrame = null, bool? ParkZoom = null);
class Window
{
    public uint Handle { get; set; }
    public int Pid { get; set; }
    public long Birth { get; set; }
    public uint Slot { get; set; }
    public string App { get; set; } = "";
    public string Desk { get; set; } = "";
    public Guid Desktop { get; set; }
    // A brief automatic float must never be saved as the user's choice.
    [JsonPropertyName("floating")] public bool StoredFloat { get; set; }
    [JsonIgnore] public Omission? Omitted;
    [JsonIgnore]
    public bool Floating
    {
        get => StoredFloat || Omitted?.SteadyAt != null;
        set { StoredFloat = value; Omitted = null; }
    }
    public bool Pinned { get; set; }
    public bool Scratch { get; set; }
    public bool HeldTile { get; set; }
    public bool? TookRoute { get; set; }
    public Box? FloatFrame { get; set; }
    public long Recent { get; set; }
    [JsonIgnore] public nint H => (nint)Handle;
    public bool TrayHidden { get; set; }
    [JsonIgnore] public bool Suspended, Minimized, ParkedMaximized;
    [JsonIgnore] public long RetryRestore, ExternalRestoreUntil, PromptUntil;
    [JsonIgnore] public bool IgnoreParkedFocus, HiddenWhileParked;
    public int HostedPid { get; set; }
    public long HostedBirth { get; set; }
    [JsonIgnore] public bool SharedHost;
    [JsonIgnore] public long HostWaitUntil;
    [JsonIgnore] public Box Frame;
    [JsonIgnore] public Box? ParkingFrame;
    [JsonIgnore] public Box? Target;
    [JsonIgnore] public (nint Handle, Box Target)? Adjustment;
    [JsonIgnore] public int MinW, MinH;
    [JsonIgnore] public long Pending;
    [JsonIgnore] public ParkingHistory Parking = new();
    [JsonIgnore] public bool Exempt => Parking.Exempt;
    [JsonIgnore] public bool HasRule, RouteAll;
    public string? RuleKind { get; set; }
    [JsonIgnore] public bool DefaultFloat;
    [JsonIgnore] public string? Route;
    [JsonIgnore] public JsonElement? TileMemory;
    [JsonIgnore] public long PlacedAt;
    [JsonIgnore] public string Origin = "active";
}
class Deck
{
    public bool Full { get; set; }
    public uint[]? SleepingStack { get; set; }
    public JsonElement? Tree { get; set; }
    [JsonIgnore] public JsonElement? Stage;
    [JsonIgnore] public List<Placeholder> LaunchCards = [];
    public JsonElement? BeforeSuspend { get; set; }
    public uint[] Reserved { get; set; } = [];
    public List<JsonElement> AlternateTrees { get; set; } = [];
    [JsonIgnore] public uint[]? LastMembers;
    public uint Anchor { get; set; }
    public string Mode { get; set; } = "";
}
record Memory(string Desk, bool Floating, bool Pinned);
class State
{
    public List<Window> Windows { get; set; } = [];
    public Guid Desktop { get; set; }
    public List<DesktopLayout> OtherDesktops { get; set; } = [];
    public Dictionary<string, Deck> Decks { get; set; } = [];
    public Dictionary<string, string> Active { get; set; } = [];
    public Dictionary<string, string> PreviousByDisplay { get; set; } = [];
    public Dictionary<string, string> Monitors { get; set; } = [];
    public Dictionary<string, Memory> Recall { get; set; } = [];
    public string Current { get; set; } = "";
    public string Previous { get; set; } = "";
    public uint Next { get; set; } = 1;
    public long Stamp { get; set; }
    public bool Paused { get; set; }
    public bool SetupPending { get; set; }
    public Deck Get(string key)
    {
        if (!Decks.TryGetValue(key, out var d)) Decks[key] = d = new();
        return d;
    }
}

class Store
{
    public readonly string Root, Config, Recovery, Session;
    public readonly bool Fresh;
    public string Appearance { get; private set; } = "system";
    bool systemLight;
    public bool LightHud => Appearance == "system" ? systemLight : Appearance == "light";
    public static bool WindowsLight(bool taskbar = false)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (taskbar && key?.GetValue("SystemUsesLightTheme") is int bar) return bar != 0;
            if (key?.GetValue("AppsUseLightTheme") is int apps) return apps != 0;
            if (key?.GetValue("SystemUsesLightTheme") is int system) return system != 0;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
        return SystemColors.Window.GetBrightness() > .5f;
    }
    public void RefreshAppearance(bool? light = null) => systemLight = light ?? WindowsLight();
    public void SetAppearance(string mode)
    {
        if (mode is not ("light" or "dark" or "system")) throw new ArgumentException("Invalid appearance");
        Atomic(Path.Combine(Root, "hud-appearance.txt"), mode);
        Appearance = mode; RefreshAppearance();
    }
    public const string Template = """
version = 1

[settings]
layout = "dwindle"
hud = true
hud_style = "icons"
hud_position = "bottom"
per_display_workspaces = false
float_new_windows = false
mouse_follows_focus = "off"
single_window_max_width = 0
single_window_max_height = 0

[settings.gaps]
inner = 0
outer = 0

[shortcuts]
modifier = "ctrl+alt"
defaults = true

[shortcuts.bindings]
"ctrl+alt+tab" = "none"
"ctrl+alt+shift+tab" = "none"
"ctrl+alt+backspace" = "back-and-forth"
"ctrl+alt+shift+backspace" = "move-workspace next"
# "ctrl+alt+b" = "balance"

[labs]
scratchpad = false
focus_follows_mouse = false
focus_border = false
dim_inactive_displays = false
command_tab = false
# Optional Windows switcher replacement. Ctrl+Alt+Tab stays with Windows.
alt_tab = false
window_overlay = false
activity = false

# [[rules]]
# bundle_id = "notepad.exe"
# action = "route"
# workspace = 3

# [[workspaces]]
# workspace = "W"
# monitor = "main"
# launch = "notepad.exe"
""";
    bool deferred;
    public Store(string? path = null, bool inspect = false, bool settingsOnly = false)
    {
        Root = path ?? Environment.GetEnvironmentVariable("SPACEMAN_APPLICATION_SUPPORT") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Spaceman");
        Config = (path == null ? Environment.GetEnvironmentVariable("SPACEMAN_CONFIG") : null) ?? Path.Combine(Root, "config.toml");
        Recovery = Path.Combine(Root, "parked-windows.json");
        Session = Path.Combine(Root, "workspace-state.json");
        if (inspect) return;
        Fresh = !File.Exists(Config) && !File.Exists(Session) && !File.Exists(Recovery);
        RefreshAppearance();
        try
        {
            string style = Path.Combine(Root, "hud-appearance.txt");
            var mode = File.Exists(style) ? File.ReadAllText(style).Trim() : "system";
            Appearance = mode is "light" or "dark" ? mode : "system";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Appearance = "system"; }
        if (settingsOnly) { deferred = !File.Exists(Config); return; }
        Directory.CreateDirectory(Root);
        if (!File.Exists(Config)) Atomic(Config, Template + Environment.NewLine);
    }
    public void BeginEdit()
    {
        if (!deferred) return;
        // An intervening agent or editor may have created the profile.
        Atomic(Config, Template + Environment.NewLine, replace: false);
        deferred = false;
    }
    public string? ReadConfig()
    {
        try
        {
            if (deferred && !File.Exists(Config)) return Template + Environment.NewLine;
            using var file = new FileStream(Config, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            deferred = false;
            using var reader = new StreamReader(file);
            return reader.ReadToEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
    public static void Atomic(string file, string text, bool replace = true)
    {
        file = Path.GetFullPath(file);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(Encoding.UTF8.GetBytes(text)); stream.Flush(true);
            }
            File.Move(tmp, file, replace);
        }
        finally { File.Delete(tmp); }
    }
    public bool Journal(object data, object? following = null)
    {
        try
        {
            string file = Path.Combine(Root, "journal.jsonl");
            if (File.Exists(file) && new FileInfo(file).Length > 4194304) File.Move(file, file + ".1", true);
            var stamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string Line(object entry) => "{\"t\":" + stamp + "," + Core.Encode(entry)[1..] + "\n";
            File.AppendAllText(file, Line(data) + (following == null ? "" : Line(following)));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
    public List<Original> ReadRecovery()
    {
        if (!File.Exists(Recovery)) return [];
        using var json = JsonDocument.Parse(File.ReadAllText(Recovery));
        List<Original> list = [];
        bool corrupt = false;
        foreach (var item in json.RootElement.EnumerateArray())
        {
            try
            {
                var r = item.Deserialize<Original>(Core.Json);
                if (r is { Handle: > 0, Pid: > 0, Birth: > 0, Frame.Width: > 0, Frame.Height: > 0 } && list.All(x => x.Handle != r.Handle)) list.Add(r);
                else corrupt = true;
            }
            catch (JsonException) { corrupt = true; }
        }
        if (corrupt) File.Copy(Recovery, Recovery + ".corrupt-" + DateTime.UtcNow.Ticks + ".json");
        return list;
    }
}
